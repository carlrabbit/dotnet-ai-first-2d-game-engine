using System.Numerics;
using Engine.Simulation;
using NetTopologySuite.Geometries;

namespace Engine.Navigation;

/// <summary>
/// The world local navigation of one terrain content: per context and geometry an adaptive partition whose
/// leaves summarize their connected free space, built when first needed, shared by profiles of equal geometry
/// and replaced when committed structural bodies change. Detail meshes exist while something holds them. It
/// holds no authoritative state. Its stores' writers and readers are serialized by admission; its own lock only
/// serializes concurrent readers of the derived state.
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
    private readonly int _complexity;
    private readonly long _retention;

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
        _complexity = options.PartitionComplexity;
        _retention = options.RetainedDetailBytes;
        ReadAccess = AccessSet.Of(Access.Read(bodies), Access.Read(members));
        _areas = [.. options.Areas];
        for (var i = 0; i < content.Connections.Count; i++)
        {
            _connectionIds.Add(content.Connections[i].Id, i);
        }

        _profiles = [.. profiles.Select(Compile)];
    }

    public TerrainContent Content { get; }

    private readonly DestinationArea[] _areas;

    internal Lock Gate => _gate;

    internal ComponentStore<SpatialBody> Bodies => _bodies;

    internal PhysicalCatalog Catalog => _catalog;

    internal NavigationProfile Definition(int profile) => _profiles[profile].Source;

    internal bool Permits(int profile, int connection) => Array.IndexOf(_profiles[profile].Connections, connection) >= 0;

    /// <summary>The authoritative context associations; register bodies here.</summary>
    public ComponentStore<NavigationBody> Members { get; }

    /// <summary>What a query declares. An operation writing bodies or associations needs it too.</summary>
    public AccessSet ReadAccess { get; }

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
        ArgumentOutOfRangeException.ThrowIfLessThan(options.PartitionComplexity, 8);
        ArgumentOutOfRangeException.ThrowIfNegative(options.RetainedDetailBytes);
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

    /// <summary>
    /// Declares the context associations, the names of contexts, connections and areas, and the manifest as the
    /// map of the save. The bodies are the game's to declare.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        var content = Content;
        save.Saved(Members);
        save.EngineNames("terrain.contexts", content.Contexts, first: 1, none: 0);
        save.EngineNames("terrain.connections", [.. content.Connections.Select(c => c.Id)], none: -1);
        save.EngineNames("navigation.areas", [.. _areas.Select(a => a.Name)]);
        save.Map("terrain", content.ManifestSha256);
        save.Translate<TerrainContextId>((context, names) =>
            context.Value == 0 ? context : ContextOf(names.Map("terrain.contexts", context.Value)));
        save.Translate<NavigationBody>((body, names) =>
        {
            var mask = 0UL;
            for (var rest = body.Contexts; rest != 0; rest &= rest - 1)
            {
                mask |= 1UL << (names.Map("terrain.contexts", BitOperations.TrailingZeroCount(rest) + 1) - 1);
            }

            return body with { Contexts = mask };
        });
        save.Translate<NavDestination>((destination, names) => destination.Shape == DestinationShape.Area
            ? destination with { Value = names.Map("navigation.areas", destination.Value) }
            : destination);

        // A number that has no name rejects the load, so what is returned for it is never used.
        TerrainContextId ContextOf(int number) =>
            (uint)(number - 1) < (uint)content.Contexts.Count ? content.Context(content.Contexts[number - 1]) : default;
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
    /// A scope that keeps the detail meshes of the searches given it, for related searches; see
    /// <see cref="NavigationDemand"/>.
    /// </summary>
    public NavigationDemand CreateDemand() => new(this);

    /// <summary>
    /// Derives a full route between two points from committed state into the caller's query: a strategic
    /// corridor and then every leg of it in detail. Refused (<c>navigation.staged</c>) inside a scope with
    /// uncommitted structural changes.
    /// </summary>
    public RouteStatus Find(
        SimContext context, int profile, NavPoint start, NavDestination goal, NavigationQuery query, NavigationDemand? demand = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        demand?.CheckUsable(this);
        Admit(context);
        lock (_gate)
        {
            try
            {
                var status = Resolve(context, in goal, out var resolved);
                return status == RouteStatus.Success ? Route(context, _profiles[profile], start, in resolved, query, demand) : status;
            }
            finally
            {
                query.ReleaseDerived();
                Reclaim();
            }
        }
    }

    /// <summary>
    /// Builds the partition and summaries over an area of a context ahead of use, so that later searches there
    /// only walk them. Nothing needs this: they are otherwise built when first reached.
    /// </summary>
    public void Prepare(SimContext context, int profile, TerrainContextId terrain, in SpatialArea area)
    {
        Admit(context);
        lock (_gate)
        {
            var geometry = _profiles[profile].Geometry;
            var ordinal = Ordinal(terrain);
            if (Tree(context, geometry, ordinal) is { } tree)
            {
                var into = new List<Summary>();
                Gather(context, geometry, tree, ordinal, tree.Root, area.MinX, area.MinZ, area.MaxX, area.MaxZ, touching: true, into);
            }
        }
    }

    /// <summary>
    /// Finds which leaves a journey crosses, without any detail mesh: the answer to reachability, and what
    /// <see cref="Refine"/> then details one leg at a time.
    /// </summary>
    public RouteStatus Plan(
        SimContext context, int profile, NavPoint start, NavDestination goal, NavigationQuery query, NavigationCorridor corridor)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(corridor);
        Admit(context);
        lock (_gate)
        {
            try
            {
                var status = Resolve(context, in goal, out var resolved);
                if (status == RouteStatus.Success && !Owns(start.Context))
                {
                    status = RouteStatus.InvalidStart;
                }

                return status == RouteStatus.Success
                    ? Plan(context, _profiles[profile], start, in resolved, query, corridor, out _)
                    : status;
            }
            finally
            {
                query.ReleaseDerived();
                Reclaim();
            }
        }
    }

    /// <summary>
    /// Writes the waypoints of one leg of a corridor, after its start, to the query. False when the leg's leaf
    /// has changed or cannot be detailed: plan again.
    /// </summary>
    public bool Refine(
        SimContext context, int profile, NavigationCorridor corridor, int leg, NavigationQuery query, NavigationDemand? demand = null)
    {
        ArgumentNullException.ThrowIfNull(corridor);
        ArgumentNullException.ThrowIfNull(query);
        demand?.CheckUsable(this);
        Admit(context);
        lock (_gate)
        {
            try
            {
                query.Points.Clear();
                var part = corridor.Legs[leg];
                var chosen = _profiles[profile];
                if (Held(chosen.Geometry, part.Leaf) is not { } leaf || !RefineLeg(chosen, leaf, in part, query, out var meshed))
                {
                    return false;
                }

                if (meshed)
                {
                    demand?.Note(leaf);
                }

                return true;
            }
            finally
            {
                query.ReleaseDerived();
                Reclaim();
            }
        }
    }

    /// <summary>
    /// Whether every leaf the route crosses is still the one it was found in. Dropping detail meshes changes
    /// nothing; a committed structural change that reaches such a leaf, or replaces it, does.
    /// </summary>
    public bool IsCurrent(SimContext context, int profile, ReadOnlySpan<RouteDependency> dependencies)
    {
        Admit(context);
        lock (_gate)
        {
            var geometry = _profiles[profile].Geometry;
            foreach (ref readonly var dependency in dependencies)
            {
                if (Held(geometry, in dependency) is null)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// <see cref="IsCurrent"/> for the rest of a held corridor, which costs nothing while its geometry has not
    /// changed.
    /// </summary>
    internal bool Revalidate(SimContext context, int profile, NavigationCorridor corridor, int from)
    {
        Admit(context);
        lock (_gate)
        {
            var geometry = _profiles[profile].Geometry;
            if (corridor.Epoch == geometry.Epoch)
            {
                return true;
            }

            var legs = corridor.Legs;
            for (var i = from; i < legs.Length; i++)
            {
                if (Held(geometry, legs[i].Leaf) is null)
                {
                    return false;
                }
            }

            corridor.Epoch = geometry.Epoch;
            return true;
        }
    }

    /// <summary>
    /// Details a leg for a holder that keeps the mesh demanded until it calls <see cref="Release"/>. The caller
    /// reclaims at the end of its batch.
    /// </summary>
    internal bool RefineHeld(
        SimContext context, int profile, NavigationCorridor corridor, int leg, NavigationQuery query, out Summary? held)
    {
        held = null;
        Admit(context);
        lock (_gate)
        {
            try
            {
                query.Points.Clear();
                var part = corridor.Legs[leg];
                var chosen = _profiles[profile];
                if (Held(chosen.Geometry, part.Leaf) is not { } leaf || !RefineLeg(chosen, leaf, in part, query, out var meshed))
                {
                    return false;
                }

                if (meshed)
                {
                    leaf.Demand++;
                    held = leaf;
                }

                return true;
            }
            finally
            {
                query.ReleaseDerived();
            }
        }
    }

    internal void Release(Summary held)
    {
        lock (_gate)
        {
            held.Demand--;
        }
    }

    /// <summary>Drops detail meshes nothing holds, keeping what the host asked to retain.</summary>
    internal void Reclaim()
    {
        lock (_gate)
        {
            Reclaim(_retention);
        }
    }

    /// <summary>
    /// Whether a straight movement keeps the profile's clearance from the boundary of free space, against the
    /// unshrunk geometry. Transient actors are not part of it.
    /// </summary>
    public bool IsClear(SimContext context, int profile, TerrainContextId terrain, double x0, double z0, double x1, double z1)
    {
        Admit(context);
        lock (_gate)
        {
            var chosen = _profiles[profile];
            return Clear(context, chosen.Geometry, Ordinal(terrain), x0, z0, x1, z1, chosen.Source.Radius);
        }
    }

    /// <summary>
    /// Drops every detail mesh nothing holds, also retained ones, and forgets failed derivations, which are
    /// then tried again on demand. Summaries stay, so held routes stay current.
    /// </summary>
    public void Trim()
    {
        lock (_gate)
        {
            Reclaim(0);
            foreach (var geometry in _geometries)
            {
                foreach (var tree in geometry.Trees)
                {
                    if (tree is not null)
                    {
                        Forget(tree.Root);
                    }
                }
            }

            _resident.TrimExcess();
            _unheld.TrimExcess();
            _around.TrimExcess();
            _exits.TrimExcess();
        }
    }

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
                domains[group.Key] = MeshBuilder.Union([.. group.SelectMany(d => d.Polygons).Select(MeshBuilder.Polygon)]);
            }

            geometry = new Geometry2D(names, source.Radius, role, source.ObstructionCategories, domains);
            _geometries.Add(geometry);
        }

        return new Profile(source, geometry, costs, source.DefaultCost, minimum, connections, Index(connections));
    }

    /// <summary>
    /// Turns the net structural change of a commit, from the values before and after it, into dirtied leaves
    /// and exact body counts, without building anything. Actors never do, so their movement changes nothing.
    /// </summary>
    private sealed class Invalidation(NavigationService navigation) : CommitParticipant(navigation._inputs)
    {
        private readonly List<(ulong Contexts, CompiledState State, SpatialBounds Bounds, int Delta)> _pending = [];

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
                foreach (var (contexts, state, bounds, delta) in _pending)
                {
                    navigation.Invalidate(contexts, state, in bounds, delta);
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
                Add(oldMember.Contexts, in oldBody, -1);
            }

            if (after)
            {
                Add(member.Contexts, in body, 1);
            }
        }

        private void Add(ulong contexts, in SpatialBody body, int delta)
        {
            // The index already refused a body that cannot be placed.
            if (SpatialGeometry.Bounds(navigation._catalog, in body, out var bounds, out var state) is null)
            {
                _pending.Add((contexts, state, bounds, delta));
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

        /// <summary>The partition per context, started on first use.</summary>
        public ContextTree?[] Trees { get; } = new ContextTree?[domains.Length];

        /// <summary>Structural footprints that have changed so far.</summary>
        public long Epoch { get; set; }

        /// <summary>Endpoints resolved so far, at most one per authored one.</summary>
        public Dictionary<int, Anchor> Anchors { get; } = [];
    }

    private sealed record Profile(
        NavigationProfile Source, Geometry2D Geometry, double[] Costs, double DefaultCost, double MinimumCost, int[] Connections,
        DepartureIndex?[] Departures)
    {
        public double Cost(int material) => material < 0 ? DefaultCost : Costs[material];
    }
}
