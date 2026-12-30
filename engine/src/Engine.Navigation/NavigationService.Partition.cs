using Engine.Simulation;
using NetTopologySuite.Geometries;

namespace Engine.Navigation;

/// <summary>
/// Maintenance of the adaptive partition. A node splits when more detail reaches it than
/// <see cref="NavigationOptions.PartitionComplexity"/> and halving it lowers that, so the shape depends on the
/// present geometry alone. A commit dirties, counts and joins; splitting and building happen when a node is
/// next visited.
/// </summary>
public sealed partial class NavigationService
{
    private readonly List<Summary> _resident = [];
    private readonly List<Summary> _unheld = [];
    private long _generation;
    private long _built;
    private long _invalidated;
    private long _splits;
    private long _joins;
    private long _strategicBytes;
    private long _detailsBuilt;
    private long _detailBytes;
    private long _peakDetailBytes;

    /// <summary>For tests: names a derivation to fail, given its leaf and whether it is the detail mesh.</summary>
    internal Func<Box, bool, bool>? Fault { get; set; }

    public NavigationStatistics Statistics
    {
        get
        {
            lock (_gate)
            {
                var sum = new Totals();
                foreach (var geometry in _geometries)
                {
                    foreach (var tree in geometry.Trees)
                    {
                        if (tree is not null)
                        {
                            Count(tree.Root, ref sum);
                        }
                    }
                }

                return new NavigationStatistics(
                    sum.Nodes, sum.Summaries, _built, _invalidated, sum.Failed, _splits, _joins, sum.Components, sum.Walls,
                    _strategicBytes, _detailsBuilt, sum.Meshes, sum.Triangles, sum.Portals, _detailBytes, _peakDetailBytes,
                    _adjacenciesBuilt, sum.Exits, _anchorsResolved);
            }
        }
    }

    /// <summary>The leaves that have a summary now, for verification.</summary>
    internal IEnumerable<Summary> Summaries() =>
        _geometries.SelectMany(g => g.Trees).Where(t => t is not null).SelectMany(t => Under(t!.Root));

    /// <summary>The detail mesh of a summary, derived for verification and left to the next reclaim.</summary>
    internal DetailMesh? Inspect(Summary summary)
    {
        lock (_gate)
        {
            return Detail(summary);
        }
    }

    internal static long Key(int x, int z) => ((long)x << 32) | (uint)z;

    private static IEnumerable<Summary> Under(Node node) =>
        node.Low is { } low ? Under(low).Concat(Under(node.High!)) : node.Summary is { } summary ? [summary] : [];

    private static void Count(Node node, ref Totals sum)
    {
        sum.Nodes++;
        if (node.Low is { } low)
        {
            Count(low, ref sum);
            Count(node.High!, ref sum);
            return;
        }

        if (node.Summary is not { } summary)
        {
            return;
        }

        sum.Summaries++;
        sum.Failed += summary.Unknown ? 1 : 0;
        sum.Components += summary.Components.Length;
        sum.Walls += summary.Walls.Length;
        foreach (var adjacency in summary.Adjacency)
        {
            sum.Exits += adjacency?.Exits.Length ?? 0;
        }
        if (summary.Detail is { } mesh)
        {
            sum.Meshes++;
            sum.Triangles += mesh.Triangles;
            sum.Portals += mesh.Links.Length;
        }
    }

    private static int Saturate(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    /// <summary>The partition of a context, started if needed; null where the profile has no domain.</summary>
    private ContextTree? Tree(SimContext context, Geometry2D geometry, int ordinal)
    {
        if (geometry.Trees[ordinal] is { } known)
        {
            return known;
        }

        if (geometry.Domains[ordinal] is not { IsEmpty: false } domain)
        {
            return null;
        }

        var edges = new List<Segment>();
        for (var i = 0; i < domain.NumGeometries; i++)
        {
            if (domain.GetGeometryN(i) is Polygon polygon)
            {
                Edges(polygon.ExteriorRing.CoordinateSequence, edges);
                foreach (var hole in polygon.InteriorRings)
                {
                    Edges(hole.CoordinateSequence, edges);
                }
            }
        }

        var envelope = domain.EnvelopeInternal;
        var box = new Box(
            (long)Math.Floor(envelope.MinX), (long)Math.Floor(envelope.MinY), (long)Math.Ceiling(envelope.MaxX), (long)Math.Ceiling(envelope.MaxY));
        var halo = MeshBuilder.Halo(geometry.Radius);
        var terrain = Content.Context(Content.Contexts[ordinal]);
        var bodies = Find(context, geometry, ordinal, in box, halo);
        var segments = edges.ToArray();
        var root = new Node
        {
            Box = box,
            Edges = [.. Enumerable.Range(0, segments.Length)],
            Restrictions = Within(box, halo, Content.RestrictionRegions(terrain)),
            Materials = Within(box, halo, Content.MaterialRegions(terrain)),
            Bodies = bodies.Length,
            Candidates = bodies,
        };
        return geometry.Trees[ordinal] = new ContextTree(domain, segments, root);

        static void Edges(CoordinateSequence ring, List<Segment> into)
        {
            for (var i = 1; i < ring.Count; i++)
            {
                into.Add(new Segment(ring.GetX(i - 1), ring.GetY(i - 1), ring.GetX(i), ring.GetY(i)));
            }
        }

        static int[] Within(Box box, int halo, ReadOnlySpan<TerrainRect> rects)
        {
            var found = new List<int>();
            for (var i = 0; i < rects.Length; i++)
            {
                if (Reaches(in box, halo, in rects[i]))
                {
                    found.Add(i);
                }
            }

            return [.. found];
        }
    }

    private static bool Reaches(in Box box, int halo, in TerrainRect rect) =>
        rect.MaxX > box.MinX - halo && rect.MinX < box.MaxX + halo && rect.MaxZ > box.MinZ - halo && rect.MinZ < box.MaxZ + halo;

    /// <summary>The structural bodies that obstruct this geometry within the halo of a box, in entity order.</summary>
    private EntityId[] Find(SimContext context, Geometry2D geometry, int ordinal, in Box box, int halo)
    {
        var members = context.Read(Members);
        var bodies = context.Read(_bodies);
        context.Spatial(_bodies).Query(
            new SpatialArea(Saturate(box.MinX - halo), Saturate(box.MinZ - halo), Saturate(box.MaxX + halo), Saturate(box.MaxZ + halo)),
            _near, geometry.Categories);
        var found = new List<EntityId>(_near.Count);
        foreach (var id in _near.Items)
        {
            if (members.TryGet(id, out var member) && member.Role == NavigationRole.Structural && (member.Contexts & (1UL << ordinal)) != 0)
            {
                var body = bodies.Get(id);
                if (_catalog.Find(body.Definition, body.State)!.Geometry[geometry.Role].Mask is { Count: > 0 })
                {
                    found.Add(id);
                }
            }
        }

        // Query order is unspecified; derivation must not depend on it.
        found.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        return [.. found];
    }

    /// <summary>
    /// Makes a node what the present geometry says it is: split, or a leaf with a summary. Joining is done by
    /// the change that calls for it, so no leaf awaiting one is ever searched.
    /// </summary>
    private void Settle(SimContext context, Geometry2D geometry, ContextTree tree, int ordinal, Node node)
    {
        while (true)
        {
            if (node.Low is not null)
            {
                return;
            }

            if (node.Summary is not null)
            {
                return;
            }

            if (node.Complexity > _complexity && Split(context, geometry, tree, ordinal, node))
            {
                continue;
            }

            node.Summary = Build(context, geometry, tree, ordinal, node);
            node.Candidates = null;
            _built++;
            _strategicBytes += node.Summary.Bytes;
            return;
        }
    }

    /// <summary>
    /// Halves the longer side, unless both halves would have to hold all of it. A half that keeps everything is
    /// still progress when the other sheds some: its box closes in on what crowds it.
    /// </summary>
    private bool Split(SimContext context, Geometry2D geometry, ContextTree tree, int ordinal, Node node)
    {
        var box = node.Box;
        var halo = MeshBuilder.Halo(geometry.Radius);

        // Below this each half sees nearly what the whole does.
        if (Math.Max(box.Width, box.Depth) <= 2L * halo)
        {
            return false;
        }

        var alongX = box.Width >= box.Depth;
        var middle = alongX ? box.MinX + (box.Width / 2) : box.MinZ + (box.Depth / 2);
        var bodies = node.Candidates ??= Find(context, geometry, ordinal, in box, halo);
        var terrain = Content.Context(Content.Contexts[ordinal]);
        var low = Child(context, tree, node, alongX ? box with { MaxX = middle } : box with { MaxZ = middle }, halo, terrain, bodies);
        var high = Child(context, tree, node, alongX ? box with { MinX = middle } : box with { MinZ = middle }, halo, terrain, bodies);
        if (Math.Min(low.Complexity, high.Complexity) >= node.Complexity)
        {
            return false;
        }

        (node.Low, node.High, node.Candidates) = (low, high, null);
        _splits++;
        return true;
    }

    private Node Child(
        SimContext context, ContextTree tree, Node parent, Box box, int halo, TerrainContextId terrain, EntityId[] bodies)
    {
        var edges = new List<int>();
        foreach (var index in parent.Edges)
        {
            ref readonly var e = ref tree.Edges[index];
            double from = 0, to = 1;
            if (Geometry2.Clip(
                e.Ax, e.Az, e.Bx - e.Ax, e.Bz - e.Az, box.MinX - halo, box.MinZ - halo, box.MaxX + halo, box.MaxZ + halo, ref from, ref to))
            {
                edges.Add(index);
            }
        }

        var restrictions = Filter(parent.Restrictions, Content.RestrictionRegions(terrain), box, halo);
        var materials = Filter(parent.Materials, Content.MaterialRegions(terrain), box, halo);
        var values = context.Read(_bodies);
        var within = new List<EntityId>();
        foreach (var id in bodies)
        {
            var body = values.Get(id);
            if (SpatialGeometry.Bounds(_catalog, in body, out var bounds, out _) is null &&
                box.Reaches(halo, bounds.MinX, bounds.MinZ, bounds.MaxX, bounds.MaxZ))
            {
                within.Add(id);
            }
        }

        return new Node
        {
            Box = box,
            Edges = [.. edges],
            Restrictions = restrictions,
            Materials = materials,
            Bodies = within.Count,
            Candidates = [.. within],
        };

        static int[] Filter(int[] from, ReadOnlySpan<TerrainRect> rects, Box box, int halo)
        {
            var found = new List<int>();
            foreach (var i in from)
            {
                if (Reaches(in box, halo, in rects[i]))
                {
                    found.Add(i);
                }
            }

            return [.. found];
        }
    }

    private Summary Build(SimContext context, Geometry2D geometry, ContextTree tree, int ordinal, Node node)
    {
        var box = node.Box;
        var halo = MeshBuilder.Halo(geometry.Radius);
        var generation = ++_generation;
        if (Fault?.Invoke(box, false) == true)
        {
            return MeshBuilder.Failed(box, ordinal, generation, node.Materials, "injected");
        }

        var candidates = node.Candidates ?? Find(context, geometry, ordinal, in box, halo);
        if (node.Edges.Length == 0 && node.Restrictions.Length == 0 && candidates.Length == 0)
        {
            var inside = tree.Contains(box.MinX + (box.Width / 2.0), box.MinZ + (box.Depth / 2.0));
            return MeshBuilder.Uniform(box, ordinal, generation, node.Materials, halo, inside);
        }

        var terrain = Content.Context(Content.Contexts[ordinal]);
        var obstacles = new List<Geometry>();
        var restrictions = Content.RestrictionRegions(terrain);
        long minX = box.MinX - halo, maxX = box.MaxX + halo, minZ = box.MinZ - halo, maxZ = box.MaxZ + halo;
        foreach (var index in node.Restrictions)
        {
            ref readonly var r = ref restrictions[index];
            obstacles.Add(MeshBuilder.Rectangle(
                Math.Max(minX, r.MinX) - box.MinX, Math.Max(minZ, r.MinZ) - box.MinZ,
                Math.Min(maxX, r.MaxX) - box.MinX, Math.Min(maxZ, r.MaxZ) - box.MinZ));
        }

        var bodies = context.Read(_bodies);
        foreach (var id in candidates)
        {
            var body = bodies.Get(id);
            var state = _catalog.Find(body.Definition, body.State)!;
            var mask = state.Geometry[geometry.Role].Mask!;
            if (!_contours.TryGetValue(mask, out var contour))
            {
                _contours.Add(mask, contour = MeshBuilder.Contour(mask));
            }

            var (sin, cos) = SpatialGeometry.Turn((double)body.Yaw.Degrees - state.BakedYaw);
            obstacles.Add(MeshBuilder.Place(contour, sin, cos, (double)body.Position.X - box.MinX, (double)body.Position.Z - box.MinZ));
        }

        return MeshBuilder.Summarize(box, ordinal, generation, node.Materials, geometry.Radius, tree.Domain, obstacles);
    }

    /// <summary>The detail mesh of a summary, built now if nothing holds one; null when it cannot be.</summary>
    private DetailMesh? Detail(Summary summary)
    {
        summary.LastUsed = ++_generation;
        if (summary.Detail is { } mesh)
        {
            return mesh;
        }

        try
        {
            if (Fault?.Invoke(summary.Box, true) == true)
            {
                throw new InvalidOperationException("injected");
            }

            mesh = MeshBuilder.Detail(summary, Content.MaterialRegions(Content.Context(Content.Contexts[summary.Context])));
        }
        catch (Exception exception) when (MeshBuilder.IsGeometry(exception))
        {
            summary.DetailFailure = exception.Message;
            return null;
        }

        summary.Detail = mesh;
        _detailsBuilt++;
        _detailBytes += mesh.Bytes;
        _peakDetailBytes = Math.Max(_peakDetailBytes, _detailBytes);
        if (!summary.Resident)
        {
            summary.Resident = true;
            _resident.Add(summary);
        }

        return mesh;
    }

    private void Reclaim(long retain)
    {
        var kept = 0;
        _unheld.Clear();
        long held = 0;
        for (var i = 0; i < _resident.Count; i++)
        {
            var summary = _resident[i];
            if (summary.Detail is null)
            {
                summary.Resident = false;
                continue;
            }

            if (summary.Demand > 0)
            {
                held += summary.Detail.Bytes;
            }
            else
            {
                _unheld.Add(summary);
            }

            _resident[kept++] = summary;
        }

        _resident.RemoveRange(kept, _resident.Count - kept);

        // What nothing holds goes, but for what the host chose to keep, the latest used first. What is held
        // stays whatever it costs.
        if (retain > 0)
        {
            _unheld.Sort(static (a, b) => b.LastUsed.CompareTo(a.LastUsed));
        }

        var room = retain;
        var dropped = false;
        foreach (var summary in _unheld)
        {
            var bytes = summary.Detail!.Bytes;
            if (bytes <= room)
            {
                room -= bytes;
                continue;
            }

            _detailBytes -= bytes;
            summary.Detail = null;
            summary.Resident = false;
            dropped = true;
        }

        _unheld.Clear();
        if (dropped)
        {
            _resident.RemoveAll(static s => !s.Resident);
        }
    }

    /// <summary>Lets go of a node's derived state. Allocates nothing: it also runs while publishing.</summary>
    private void Retire(Node node)
    {
        if (node.Low is { } low)
        {
            Retire(low);
            Retire(node.High!);
        }

        Discard(node);
    }

    private void Discard(Node node)
    {
        if (node.Summary is not { } summary)
        {
            return;
        }

        Unlink(summary);
        while (summary.Readers.Count > 0)
        {
            Unlink(summary.Readers[^1]);
        }

        foreach (var scope in summary.Scopes)
        {
            scope.Forget(summary);
        }

        summary.Scopes.Clear();
        _strategicBytes -= summary.Bytes;
        if (summary.Detail is { } mesh)
        {
            // The mesh is only read under this lock, so no reader holds it across a change.
            _detailBytes -= mesh.Bytes;
            summary.Detail = null;
        }

        summary.Retired = true;
        node.Summary = null;
        _invalidated++;
    }

    private void Forget(Node node)
    {
        if (node.Low is { } low)
        {
            Forget(low);
            Forget(node.High!);
        }
        else if (node.Summary is { } summary)
        {
            if (summary.Failure is not null)
            {
                Discard(node);
            }
            else
            {
                summary.DetailFailure = null;
            }
        }
    }

    /// <summary>
    /// Records a changed structural footprint in the partitions it concerns, under the publishing claim.
    /// </summary>
    private void Invalidate(ulong contexts, CompiledState state, in SpatialBounds bounds, int delta)
    {
        foreach (var geometry in _geometries)
        {
            if ((geometry.Categories != uint.MaxValue && (geometry.Categories & state.Categories) == 0) ||
                state.Geometry[geometry.Role].Mask is not { Count: > 0 })
            {
                continue;
            }

            geometry.Epoch++;
            var halo = MeshBuilder.Halo(geometry.Radius);
            for (var c = 0; c < geometry.Trees.Length; c++)
            {
                if ((contexts & (1UL << c)) != 0 && geometry.Trees[c] is { } tree)
                {
                    Dirty(tree.Root, halo, in bounds, delta);
                }
            }
        }
    }

    private void Dirty(Node node, int halo, in SpatialBounds bounds, int delta)
    {
        if (!node.Box.Reaches(halo, bounds.MinX, bounds.MinZ, bounds.MaxX, bounds.MaxZ))
        {
            return;
        }

        node.Bodies += delta;
        node.Candidates = null;
        Discard(node);
        if (node.Low is { } low)
        {
            Dirty(low, halo, in bounds, delta);
            Dirty(node.High!, halo, in bounds, delta);
            if (!(node.Complexity > _complexity && Math.Min(node.Low!.Complexity, node.High!.Complexity) < node.Complexity))
            {
                Retire(node.Low);
                Retire(node.High!);
                node.Low = node.High = null;
                _joins++;
            }
        }
    }

    /// <summary>The leaf a dependency names, if it is still the same one.</summary>
    private Summary? Held(Geometry2D geometry, in RouteDependency dependency)
    {
        if (geometry.Trees[dependency.Context] is not { } tree)
        {
            return null;
        }

        var box = new Box(dependency.MinX, dependency.MinZ, dependency.MaxX, dependency.MaxZ);
        var node = tree.Root;
        while (node.Low is { } low)
        {
            if (low.Box.Covers(in box))
            {
                node = low;
            }
            else if (node.High!.Box.Covers(in box))
            {
                node = node.High!;
            }
            else
            {
                return null;
            }
        }

        return node.Summary is { } summary && summary.Generation == dependency.Generation ? summary : null;
    }

    /// <summary>
    /// The leaves meeting a rectangle, settled on the way; with <paramref name="touching"/> also those sharing
    /// only a boundary with it.
    /// </summary>
    private void Gather(
        SimContext context, Geometry2D geometry, ContextTree tree, int ordinal, Node node,
        double minX, double minZ, double maxX, double maxZ, bool touching, List<Summary> into)
    {
        var box = node.Box;
        if (touching
            ? box.MaxX < minX || box.MinX > maxX || box.MaxZ < minZ || box.MinZ > maxZ
            : box.MaxX <= minX || box.MinX >= maxX || box.MaxZ <= minZ || box.MinZ >= maxZ)
        {
            return;
        }

        Settle(context, geometry, tree, ordinal, node);
        if (node.Low is { } low)
        {
            Gather(context, geometry, tree, ordinal, low, minX, minZ, maxX, maxZ, touching, into);
            Gather(context, geometry, tree, ordinal, node.High!, minX, minZ, maxX, maxZ, touching, into);
            return;
        }

        into.Add(node.Summary!);
    }

    private bool Clear(
        SimContext context, Geometry2D geometry, int ordinal, double x0, double z0, double x1, double z1, int radius)
    {
        if (Tree(context, geometry, ordinal) is not { } tree)
        {
            return false;
        }

        var box = tree.Root.Box;
        if (Math.Min(x0, x1) < box.MinX || Math.Max(x0, x1) > box.MaxX || Math.Min(z0, z1) < box.MinZ || Math.Max(z0, z1) > box.MaxZ)
        {
            return false;
        }

        return Clear(context, geometry, tree, ordinal, tree.Root, x0, z0, x1, z1, radius);
    }

    private bool Clear(
        SimContext context, Geometry2D geometry, ContextTree tree, int ordinal, Node node,
        double x0, double z0, double x1, double z1, int radius)
    {
        // Only the part inside a leaf is tested against it; its walls reach far enough around.
        var box = node.Box;
        double dx = x1 - x0, dz = z1 - z0, from = 0, to = 1;
        if (!Geometry2.Clip(x0, z0, dx, dz, box.MinX, box.MinZ, box.MaxX, box.MaxZ, ref from, ref to))
        {
            return true;
        }

        Settle(context, geometry, tree, ordinal, node);
        if (node.Low is { } low)
        {
            return Clear(context, geometry, tree, ordinal, low, x0, z0, x1, z1, radius) &&
                Clear(context, geometry, tree, ordinal, node.High!, x0, z0, x1, z1, radius);
        }

        double ax = x0 - box.MinX, az = z0 - box.MinZ;
        return node.Summary is { Failure: null } summary &&
            summary.IsClear(ax + (dx * from), az + (dz * from), ax + (dx * to), az + (dz * to), radius);
    }

    private struct Totals
    {
        public int Nodes;
        public int Summaries;
        public int Failed;
        public long Components;
        public long Walls;
        public long Exits;
        public int Meshes;
        public long Triangles;
        public long Portals;
    }
}
