using Engine.Simulation;
using NetTopologySuite.Geometries;

namespace Engine.Navigation;

/// <summary>
/// The world local navigation of one terrain content: derived, actor independent meshes built lazily by
/// region, shared by profiles of equal geometry, and replaced when committed structural bodies change. It
/// holds no authoritative state. Its stores' writers and readers are serialized by admission; its own lock
/// only serializes concurrent readers of the cache.
/// </summary>
public sealed partial class NavigationService
{
    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly PhysicalCatalog _catalog;
    private readonly Profile[] _profiles;
    private readonly List<Geometry2D> _geometries = [];
    private readonly Dictionary<GroundMask, Geometry> _contours = [];
    private readonly Dictionary<string, int> _connectionIds = new(StringComparer.Ordinal);
    private readonly SpatialResults _near = new(64);
    private readonly Store[] _inputs;
    private readonly Lock _gate = new();
    private long _revision;
    private long _built;
    private long _invalidated;

    private NavigationService(
        TerrainContent content,
        ComponentStore<SpatialBody> bodies,
        PhysicalCatalog catalog,
        ComponentStore<NavigationBody> members,
        NavigationProfile[] profiles,
        NavigationOptions options)
    {
        Content = content;
        _bodies = bodies;
        _catalog = catalog;
        Members = members;
        _inputs = [bodies, members];
        RegionSize = options.RegionSize;
        PortalSpacing = options.PortalSpacing > 0 ? options.PortalSpacing : Math.Clamp(options.RegionSize / 4, 1, 800);
        ReadAccess = AccessSet.Of(Access.Read(bodies), Access.Read(members));
        for (var i = 0; i < content.Connections.Count; i++)
        {
            _connectionIds.Add(content.Connections[i].Id, i);
        }

        _profiles = [.. profiles.Select(Compile)];
    }

    public TerrainContent Content { get; }

    internal ComponentStore<SpatialBody> Bodies => _bodies;

    internal PhysicalCatalog Catalog => _catalog;

    internal NavigationProfile Definition(int profile) => _profiles[profile].Source;

    internal bool Permits(int profile, int connection) => Array.IndexOf(_profiles[profile].Connections, connection) >= 0;

    /// <summary>The authoritative context associations; register bodies here.</summary>
    public ComponentStore<NavigationBody> Members { get; }

    public int RegionSize { get; }

    public int PortalSpacing { get; }

    /// <summary>What a query declares. An operation writing bodies or associations needs it too.</summary>
    public AccessSet ReadAccess { get; }

    public NavigationStatistics Statistics
    {
        get
        {
            lock (_gate)
            {
                int regions = 0, failed = 0;
                long triangles = 0, portals = 0, walls = 0, bytes = 0;
                foreach (var geometry in _geometries)
                {
                    foreach (var cache in geometry.Regions)
                    {
                        foreach (var region in cache.Values)
                        {
                            regions++;
                            failed += region.Failure is null ? 0 : 1;
                            triangles += region.Triangles;
                            portals += region.Links.Length;
                            walls += region.Walls.Length;
                            bytes += region.Bytes;
                        }
                    }
                }

                return new NavigationStatistics(regions, _built, _invalidated, failed, triangles, portals, walls, bytes);
            }
        }
    }

    /// <summary>
    /// Composes navigation at world construction. <paramref name="bodies"/> is a spatial store of the world;
    /// from here on every write of it or of <see cref="Members"/> must claim the other for reading.
    /// </summary>
    public static NavigationService Compose(
        SimulationWorld world,
        TerrainContent content,
        ComponentStore<SpatialBody> bodies,
        IEnumerable<NavigationProfile> profiles,
        NavigationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(bodies);
        ArgumentNullException.ThrowIfNull(profiles);
        options ??= new NavigationOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.RegionSize, 100);
        if (bodies.Index is not SpatialIndex index)
        {
            throw new SimulationException("spatial.unindexed", $"'{bodies.Name}' was not registered as a spatial store.");
        }

        var contexts = content.Contexts.Count;
        if (contexts > 64)
        {
            throw Invalid("navigation supports at most 64 contexts");
        }

        var list = profiles.ToArray();
        if (list.Length == 0 || list.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != list.Length)
        {
            throw Invalid("profiles need distinct names");
        }

        var members = world.RegisterComponent<NavigationBody>("navigation.bodies");
        var all = contexts == 64 ? ulong.MaxValue : (1UL << contexts) - 1;
        members.Require("navigation.body", (in NavigationBody b) =>
            b.Contexts != 0 && (b.Contexts & ~all) == 0 &&
            (b.Role == NavigationRole.Structural || (b.Role == NavigationRole.Actor && (b.Contexts & (b.Contexts - 1)) == 0)));
        var service = new NavigationService(content, bodies, index.Catalog, members, list, options);
        world.Participate(new Invalidation(service));
        return service;
    }

    /// <summary>The association of a structural body with one or more contexts.</summary>
    public NavigationBody Structural(params ReadOnlySpan<TerrainContextId> contexts)
    {
        var mask = 0UL;
        foreach (var context in contexts)
        {
            mask |= Bit(context);
        }

        return new NavigationBody(mask, NavigationRole.Structural);
    }

    /// <summary>The association of an actor with its one context.</summary>
    public NavigationBody Actor(TerrainContextId context) => new(Bit(context), NavigationRole.Actor);

    public int ProfileIndex(string name)
    {
        for (var i = 0; i < _profiles.Length; i++)
        {
            if (_profiles[i].Source.Name == name)
            {
                return i;
            }
        }

        throw Invalid($"no profile '{name}'");
    }

    /// <summary>
    /// Derives a route between two points from committed state into the caller's query. Refused
    /// (<c>navigation.staged</c>) inside a scope with uncommitted structural changes.
    /// </summary>
    public RouteStatus Find(SimContext context, int profile, NavPoint start, NavPoint goal, NavigationQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Admit(context);
        lock (_gate)
        {
            return Search(context, _profiles[profile], start, goal, query);
        }
    }

    /// <summary>Whether every region the query's route crosses is still the one it was found in.</summary>
    public bool IsCurrent(SimContext context, int profile, ReadOnlySpan<RouteDependency> dependencies)
    {
        Admit(context);
        lock (_gate)
        {
            var geometry = _profiles[profile].Geometry;
            foreach (ref readonly var d in dependencies)
            {
                if (!geometry.Regions[d.Context].TryGetValue(Key(d.X, d.Z), out var region) || region.Revision != d.Revision)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Whether a straight movement keeps the profile's clearance from the boundary of free space, against the
    /// unshrunk geometry rather than the mesh. Transient actors are not part of it.
    /// </summary>
    public bool IsClear(SimContext context, int profile, TerrainContextId terrain, double x0, double z0, double x1, double z1)
    {
        Admit(context);
        lock (_gate)
        {
            return Clear(context, _profiles[profile], Ordinal(terrain), x0, z0, x1, z1);
        }
    }

    /// <summary>Drops every derived region, also failed ones, which are then tried again on demand.</summary>
    public void Trim()
    {
        lock (_gate)
        {
            foreach (var geometry in _geometries)
            {
                foreach (var cache in geometry.Regions)
                {
                    cache.Clear();
                    cache.TrimExcess();
                }
            }
        }
    }

    /// <summary>The derived regions, for verification.</summary>
    internal IEnumerable<Region> Regions() => _geometries.SelectMany(g => g.Regions).SelectMany(c => c.Values);

    internal static long Key(int x, int z) => ((long)x << 32) | (uint)z;

    private static SimulationException Invalid(string message) => new("navigation.invalid", message);

    private ulong Bit(TerrainContextId context) => 1UL << Ordinal(context);

    /// <summary>The context's position; refuses one of another content.</summary>
    private int Ordinal(TerrainContextId context)
    {
        _ = Content.ContextName(context);
        return context.Value - 1;
    }

    private void Admit(SimContext context)
    {
        // Claims first: the cache is only safe to read while admission excludes writers of its inputs.
        _ = context.Read(Members);
        _ = context.Spatial(_bodies);
        if (context.Frame.HasStaged(_inputs))
        {
            throw context.Frame.Fail("navigation.staged", "Navigation answers from committed state only.");
        }
    }

    private Profile Compile(NavigationProfile source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Radius, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Radius, 1_000_000);
        var role = _catalog.Role(source.ObstructionRole);
        static bool Positive(double v) => double.IsFinite(v) && v > 0;
        if (!Positive(source.DefaultCost) || !source.MaterialCosts.Values.All(Positive) ||
            !(double.IsFinite(source.ConnectionCost) && source.ConnectionCost >= 0))
        {
            throw Invalid($"profile '{source.Name}': costs are positive and finite");
        }

        var costs = new double[Content.Materials.Count];
        var minimum = source.DefaultCost;
        for (var m = 0; m < costs.Length; m++)
        {
            costs[m] = source.MaterialCosts.TryGetValue(Content.Materials[m], out var cost) ? cost : source.DefaultCost;
            minimum = Math.Min(minimum, costs[m]);
        }

        var names = source.Domains.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (Content.Version >= TerrainContent.NavigationSchemaVersion &&
            names.FirstOrDefault(n => !Content.NavigationDomains.Any(d => d.Id == n)) is { } unknown)
        {
            throw Invalid($"profile '{source.Name}' names unknown domain '{unknown}'");
        }

        var connections = source.Connections.Distinct(StringComparer.Ordinal).Select(id =>
            _connectionIds.TryGetValue(id, out var index) ? index : throw Invalid($"profile '{source.Name}' names unknown connection '{id}'")).ToArray();

        var geometry = _geometries.FirstOrDefault(g =>
            g.Radius == source.Radius && g.Role == role && g.Categories == source.ObstructionCategories && g.Names.SequenceEqual(names));
        if (geometry is null)
        {
            var domains = new Geometry?[Content.Contexts.Count];
            foreach (var group in Content.NavigationDomains.Where(d => names.Contains(d.Id)).GroupBy(d => d.Context.Value - 1))
            {
                domains[group.Key] = RegionBuilder.Union([.. group.SelectMany(d => d.Polygons).Select(RegionBuilder.Polygon)]);
            }

            geometry = new Geometry2D(names, source.Radius, role, source.ObstructionCategories, domains);
            _geometries.Add(geometry);
        }

        return new Profile(source, geometry, costs, source.DefaultCost, minimum, connections);
    }

    private int RegionOf(double world) => (int)Math.Floor(world / RegionSize);

    /// <summary>The derived region, built now if needed; null where the domain does not reach.</summary>
    private Region? RegionAt(SimContext context, Geometry2D geometry, int ordinal, int x, int z)
    {
        var cache = geometry.Regions[ordinal];
        if (cache.TryGetValue(Key(x, z), out var region))
        {
            return region;
        }

        if (geometry.Domains[ordinal] is not { } domain)
        {
            return null;
        }

        long originX = (long)x * RegionSize, originZ = (long)z * RegionSize;
        var halo = RegionBuilder.Halo(geometry.Radius);
        var envelope = domain.EnvelopeInternal;
        if (originX + RegionSize < envelope.MinX || originX > envelope.MaxX || originZ + RegionSize < envelope.MinY || originZ > envelope.MaxY)
        {
            return null;
        }

        region = Derive(context, geometry, domain, ordinal, originX, originZ, halo);
        cache.Add(Key(x, z), region);
        _built++;
        return region;
    }

    private Region Derive(SimContext context, Geometry2D geometry, Geometry domain, int ordinal, long originX, long originZ, int halo)
    {
        var terrain = Content.Context(Content.Contexts[ordinal]);
        long minX = originX - halo, maxX = originX + RegionSize + halo, minZ = originZ - halo, maxZ = originZ + RegionSize + halo;
        var obstacles = new List<Geometry>();
        foreach (ref readonly var r in Content.RestrictionRegions(terrain))
        {
            if (r.MaxX > minX && r.MinX < maxX && r.MaxZ > minZ && r.MinZ < maxZ)
            {
                obstacles.Add(RegionBuilder.Rectangle(
                    Math.Max(minX, r.MinX) - originX, Math.Max(minZ, r.MinZ) - originZ,
                    Math.Min(maxX, r.MaxX) - originX, Math.Min(maxZ, r.MaxZ) - originZ));
            }
        }

        var members = context.Read(Members);
        var bodies = context.Read(_bodies);
        context.Spatial(_bodies).Query(
            new SpatialArea(Saturate(minX), Saturate(minZ), Saturate(maxX), Saturate(maxZ)), _near, geometry.Categories);

        // Query order is unspecified; derivation must not depend on it.
        var found = _near.Items.ToArray();
        Array.Sort(found, static (a, b) => a.Index.CompareTo(b.Index));
        foreach (var id in found)
        {
            if (!members.TryGet(id, out var member) || member.Role != NavigationRole.Structural || (member.Contexts & (1UL << ordinal)) == 0)
            {
                continue;
            }

            var body = bodies.Get(id);
            var state = _catalog.Find(body.Definition, body.State)!;
            if (state.Geometry[geometry.Role].Mask is not { Count: > 0 } mask)
            {
                continue;
            }

            if (!_contours.TryGetValue(mask, out var contour))
            {
                _contours.Add(mask, contour = RegionBuilder.Contour(mask));
            }

            var (sin, cos) = SpatialGeometry.Turn((double)body.Yaw.Degrees - state.BakedYaw);
            obstacles.Add(RegionBuilder.Place(contour, sin, cos, (double)body.Position.X - originX, (double)body.Position.Z - originZ));
        }

        return RegionBuilder.Build(
            originX, originZ, RegionSize, ordinal, ++_revision, geometry.Radius, domain, obstacles, Content.MaterialRegions(terrain));
    }

    private static int Saturate(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private bool Clear(SimContext context, Profile profile, int ordinal, double x0, double z0, double x1, double z1)
    {
        var radius = profile.Source.Radius;
        double size = RegionSize;
        for (var rz = RegionOf(Math.Min(z0, z1)); rz <= RegionOf(Math.Max(z0, z1)); rz++)
        {
            for (var rx = RegionOf(Math.Min(x0, x1)); rx <= RegionOf(Math.Max(x0, x1)); rx++)
            {
                // Only the part inside a region is tested against it; its walls reach far enough around.
                double ox = rx * size, oz = rz * size;
                double ax = x0 - ox, az = z0 - oz, dx = x1 - x0, dz = z1 - z0, from = 0, to = 1;
                if (!Clip(-dx, ax, ref from, ref to) || !Clip(dx, size - ax, ref from, ref to) ||
                    !Clip(-dz, az, ref from, ref to) || !Clip(dz, size - az, ref from, ref to))
                {
                    continue;
                }

                if (RegionAt(context, profile.Geometry, ordinal, rx, rz) is not { Failure: null } region ||
                    !region.IsClear(ax + (dx * from), az + (dz * from), ax + (dx * to), az + (dz * to), radius))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool Clip(double direction, double distance, ref double from, ref double to)
    {
        if (direction == 0)
        {
            return distance >= 0;
        }

        var t = distance / direction;
        if (direction < 0)
        {
            from = Math.Max(from, t);
        }
        else
        {
            to = Math.Min(to, t);
        }

        return from <= to;
    }

    /// <summary>Drops the regions a changed structural footprint can influence, under the publishing claim.</summary>
    private void Invalidate(ulong contexts, uint categories, in SpatialBounds bounds)
    {
        foreach (var geometry in _geometries)
        {
            if (geometry.Categories != uint.MaxValue && (geometry.Categories & categories) == 0)
            {
                continue;
            }

            var halo = RegionBuilder.Halo(geometry.Radius);
            int x0 = RegionOf((double)bounds.MinX - halo), x1 = RegionOf((double)bounds.MaxX + halo);
            int z0 = RegionOf((double)bounds.MinZ - halo), z1 = RegionOf((double)bounds.MaxZ + halo);
            for (var c = 0; c < geometry.Regions.Length; c++)
            {
                var cache = geometry.Regions[c];
                if ((contexts & (1UL << c)) == 0 || cache.Count == 0)
                {
                    continue;
                }

                if (((long)x1 - x0 + 1) * ((long)z1 - z0 + 1) <= cache.Count)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        for (var z = z0; z <= z1; z++)
                        {
                            _invalidated += cache.Remove(Key(x, z)) ? 1 : 0;
                        }
                    }
                }
                else
                {
                    foreach (var key in cache.Keys)
                    {
                        int x = (int)(key >> 32), z = (int)key;
                        if (x >= x0 && x <= x1 && z >= z0 && z <= z1)
                        {
                            cache.Remove(key);
                            _invalidated++;
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Turns the net structural change of a commit, from the values before and after it, into invalidated
    /// bounds. Actors never do, so their movement leaves the mesh alone.
    /// </summary>
    private sealed class Invalidation(NavigationService navigation) : CommitParticipant(navigation._inputs)
    {
        private readonly List<(ulong Contexts, uint Categories, SpatialBounds Bounds)> _pending = [];

        public override void Collect(Frame frame)
        {
            _pending.Clear();
            for (var i = 0; i < Inputs.Length; i++)
            {
                if (frame.Touched(Inputs[i]) is not { } journal)
                {
                    continue;
                }

                for (var k = 0; k < journal.Count; k++)
                {
                    var key = journal.KeyAt(k);
                    // A body journaled in both stores is examined once, from the first.
                    if (i == 0 || frame.Touched(Inputs[0]) is not Journal<SpatialBody> first || !first.TryBefore(key, out _, out _, out _))
                    {
                        Collect(frame, key);
                    }
                }
            }
        }

        public override void Publish()
        {
            if (_pending.Count == 0)
            {
                return;
            }

            lock (navigation._gate)
            {
                foreach (var (contexts, categories, bounds) in _pending)
                {
                    navigation.Invalidate(contexts, categories, in bounds);
                }
            }

            _pending.Clear();
        }

        private void Collect(Frame frame, int key)
        {
            var hadBody = frame.TryBefore(navigation._bodies, key, out var oldOwner, out var oldBody);
            var hadMember = frame.TryBefore(navigation.Members, key, out _, out var oldMember);
            var slot = navigation._bodies.SlotOf(key);
            var owner = slot < 0 ? default : navigation._bodies.OwnerAt(slot);
            var body = slot < 0 ? default : navigation._bodies.ValueRef(slot);
            var memberSlot = navigation.Members.SlotOf(key);
            var member = memberSlot < 0 ? default : navigation.Members.ValueRef(memberSlot);

            var before = hadBody && hadMember && oldMember.Role == NavigationRole.Structural;
            var after = slot >= 0 && memberSlot >= 0 && member.Role == NavigationRole.Structural;
            if (before && after && oldOwner == owner && oldBody == body && oldMember == member)
            {
                return;
            }

            if (before)
            {
                Add(oldMember.Contexts, in oldBody);
            }

            if (after)
            {
                Add(member.Contexts, in body);
            }
        }

        private void Add(ulong contexts, in SpatialBody body)
        {
            // The index already refused a body that cannot be placed.
            if (SpatialGeometry.Bounds(navigation._catalog, in body, out var bounds, out var state) is null)
            {
                _pending.Add((contexts, state.Categories, bounds));
            }
        }
    }

    private sealed class Geometry2D(string[] names, int radius, int role, uint categories, Geometry?[] domains)
    {
        public string[] Names { get; } = names;

        public int Radius { get; } = radius;

        public int Role { get; } = role;

        public uint Categories { get; } = categories;

        /// <summary>The domain union per context, in world centimetres.</summary>
        public Geometry?[] Domains { get; } = domains;

        public Dictionary<long, Region>[] Regions { get; } = [.. domains.Select(_ => new Dictionary<long, Region>())];
    }

    private sealed record Profile(
        NavigationProfile Source, Geometry2D Geometry, double[] Costs, double DefaultCost, double MinimumCost, int[] Connections)
    {
        public double Cost(int material) => material < 0 ? DefaultCost : Costs[material];
    }
}
