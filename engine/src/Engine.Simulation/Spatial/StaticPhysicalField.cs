using System.Runtime.CompilerServices;

namespace Engine.Simulation;

/// <summary>Caller-owned placement indices of a static query; grows when needed and never truncates.</summary>
public sealed class StaticCandidates(int capacity = 16)
{
    private int[] _items = new int[Math.Max(1, capacity)];

    public int Count { get; private set; }

    public int Capacity => _items.Length;

    public ReadOnlySpan<int> Items => _items.AsSpan(0, Count);

    public void Clear() => Count = 0;

    internal void Add(int item)
    {
        if (Count == _items.Length)
        {
            Array.Resize(ref _items, checked(Count * 2));
        }

        _items[Count++] = item;
    }
}

/// <summary>
/// Immutable physical contributions that are content, not entities: placed references to shared definitions,
/// with a bounding box tree per role over the placements whose geometry for that role is not empty. Placements
/// are independent contributions; no union is formed between them. Built once, safe to query from any
/// thread with caller-owned scratch. It knows nothing of visuals or navigation.
/// </summary>
public sealed class StaticPhysicalField
{
    private const int LeafSize = 4;

    private readonly SpatialBody[] _bodies;
    private readonly SpatialBounds[] _bounds;
    private readonly Tree[] _trees; // by role

    public StaticPhysicalField(PhysicalCatalog catalog, IEnumerable<SpatialBody> placements)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(placements);
        Catalog = catalog;
        _bodies = [.. placements];
        _bounds = new SpatialBounds[_bodies.Length];
        for (var i = 0; i < _bodies.Length; i++)
        {
            if (SpatialGeometry.Bounds(catalog, in _bodies[i], out _bounds[i], out _) is { } reason)
            {
                throw new SimulationException("spatial.invalid", $"static placement {i}: {reason}.");
            }
        }

        _trees = new Tree[catalog.Roles.Count];
        for (var role = 0; role < _trees.Length; role++)
        {
            var items = new List<int>();
            for (var i = 0; i < _bodies.Length; i++)
            {
                if (catalog.Find(_bodies[i].Definition, _bodies[i].State)!.Geometry[role].Mask is { Count: > 0 })
                {
                    items.Add(i);
                }
            }

            var array = items.ToArray();
            var nodes = new List<Node>();
            if (array.Length > 0)
            {
                Build(nodes, array, 0, array.Length);
            }

            _trees[role] = new Tree(array, [.. nodes]);
        }
    }

    public PhysicalCatalog Catalog { get; }

    /// <summary>Placements, whether or not any role of theirs has geometry.</summary>
    public int Count => _bodies.Length;

    /// <summary>Bytes of the placements, their bounds and the trees; the shared catalog is not included.</summary>
    public long RetainedBytes => ((long)_bodies.Length * (Unsafe.SizeOf<SpatialBody>() + Unsafe.SizeOf<SpatialBounds>())) +
        _trees.Sum(t => (t.Items.LongLength * sizeof(int)) + (t.Nodes.LongLength * Unsafe.SizeOf<Node>()));

    /// <summary>Placements in the tree of a role.</summary>
    public int Contributions(int role) => TreeOf(role).Items.Length;

    public SpatialBody Body(int placement) => _bodies[placement];

    public SpatialBounds Bounds(int placement) => _bounds[placement];

    /// <summary>
    /// Placements with geometry for <paramref name="role"/> whose bounds intersect or touch the area: bounded
    /// candidate access for any consumer of the geometry.
    /// </summary>
    public void Query(in SpatialArea area, int role, StaticCandidates results)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        var tree = TreeOf(role);
        if (tree.Nodes.Length != 0 && area.MinX <= area.MaxX && area.MinY <= area.MaxY && area.MinZ <= area.MaxZ)
        {
            Collect(tree, 0, in area, results);
        }
    }

    /// <summary>Whether the segment passes through <paramref name="role"/> geometry of any placement.</summary>
    public bool IsObstructed(WorldPosition from, WorldPosition to, int role, SegmentScratch scratch) =>
        TryFindObstruction(from, to, role, scratch, out _);

    /// <summary>As <see cref="IsObstructed"/>, naming one obstructing placement, not necessarily the nearest.</summary>
    public bool TryFindObstruction(WorldPosition from, WorldPosition to, int role, SegmentScratch scratch, out int placement)
    {
        ArgumentNullException.ThrowIfNull(scratch);
        var tree = TreeOf(role);
        placement = -1;
        return from != to && tree.Nodes.Length != 0 && Visit(tree, 0, role, in from, in to, scratch, out placement);
    }

    private static bool Intersects(in SpatialBounds bounds, in SpatialArea area) =>
        bounds.MinX <= area.MaxX && bounds.MaxX >= area.MinX &&
        bounds.MinY <= area.MaxY && bounds.MaxY >= area.MinY &&
        bounds.MinZ <= area.MaxZ && bounds.MaxZ >= area.MinZ;

    private Tree TreeOf(int role) => (uint)role < (uint)_trees.Length
        ? _trees[role]
        : throw new SimulationException("spatial.role", $"the field has roles 0 to {_trees.Length - 1}.");

    private bool Visit(
        Tree tree, int at, int role, in WorldPosition from, in WorldPosition to, SegmentScratch scratch, out int placement)
    {
        placement = -1;
        scratch.NodesVisited++;
        ref readonly var node = ref tree.Nodes[at];
        if (!SegmentGeometry.Meets(in from, in to, in node.Bounds))
        {
            return false;
        }

        if (node.Right != 0)
        {
            return Visit(tree, at + 1, role, in from, in to, scratch, out placement) ||
                Visit(tree, node.Right, role, in from, in to, scratch, out placement);
        }

        for (var i = node.Start; i < node.Start + node.Count; i++)
        {
            var item = tree.Items[i];
            scratch.Candidates++;
            if (!SegmentGeometry.Meets(in from, in to, in _bounds[item]))
            {
                continue;
            }

            scratch.ShapeTests++;
            ref readonly var body = ref _bodies[item];
            if (SegmentGeometry.Blocks(in from, in to, in body, Catalog.Find(body.Definition, body.State)!, role))
            {
                placement = item;
                return true;
            }
        }

        return false;
    }

    private void Collect(Tree tree, int at, in SpatialArea area, StaticCandidates results)
    {
        ref readonly var node = ref tree.Nodes[at];
        if (!Intersects(in node.Bounds, in area))
        {
            return;
        }

        if (node.Right != 0)
        {
            Collect(tree, at + 1, in area, results);
            Collect(tree, node.Right, in area, results);
            return;
        }

        for (var i = node.Start; i < node.Start + node.Count; i++)
        {
            var item = tree.Items[i];
            if (Intersects(in _bounds[item], in area))
            {
                results.Add(item);
            }
        }
    }

    /// <summary>A median split on the longer horizontal axis; the left child follows its parent.</summary>
    private void Build(List<Node> nodes, int[] items, int start, int count)
    {
        var total = _bounds[items[start]];
        for (var i = start + 1; i < start + count; i++)
        {
            var b = _bounds[items[i]];
            total = new SpatialBounds(
                Math.Min(total.MinX, b.MinX), Math.Min(total.MinY, b.MinY), Math.Min(total.MinZ, b.MinZ),
                Math.Max(total.MaxX, b.MaxX), Math.Max(total.MaxY, b.MaxY), Math.Max(total.MaxZ, b.MaxZ));
        }

        var at = nodes.Count;
        nodes.Add(new Node(total, start, count, 0));
        if (count <= LeafSize)
        {
            return;
        }

        var alongX = (long)total.MaxX - total.MinX >= (long)total.MaxZ - total.MinZ;
        var bounds = _bounds;
        items.AsSpan(start, count).Sort((a, b) => alongX
            ? ((long)bounds[a].MinX + bounds[a].MaxX).CompareTo((long)bounds[b].MinX + bounds[b].MaxX)
            : ((long)bounds[a].MinZ + bounds[a].MaxZ).CompareTo((long)bounds[b].MinZ + bounds[b].MaxZ));
        var half = count / 2;
        Build(nodes, items, start, half);
        nodes[at] = new Node(total, start, count, nodes.Count);
        Build(nodes, items, start + half, count - half);
    }

    private sealed record Tree(int[] Items, Node[] Nodes);

    private readonly struct Node(SpatialBounds bounds, int start, int count, int right)
    {
        public readonly SpatialBounds Bounds = bounds;
        public readonly int Start = start;
        public readonly int Count = count;
        public readonly int Right = right;
    }
}
