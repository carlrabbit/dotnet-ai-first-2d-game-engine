using System.Runtime.CompilerServices;

namespace Engine.Simulation;

/// <summary>
/// Derived, never persisted: the committed bodies of one spatial store in a sparse uniform X/Z grid. It
/// changes only when a commit publishes, after <see cref="Reserve"/> made that impossible to fail; atomic
/// scopes see their own changes by overlaying the journal's touched keys (see <see cref="SpatialReader"/>).
/// </summary>
internal sealed class SpatialIndex : IStoreIndex<SpatialBody>
{
    /// <summary>A body covering more cells than this is kept in a list every query visits.</summary>
    public const int MaxCellsPerBody = 256;

    private const byte Absent = 0;
    private const byte InGrid = 1;
    private const byte Oversized = 2;

    private readonly Dictionary<ulong, int> _cells = []; // cell -> first node
    private Entry[] _entries = []; // by entity key
    private Node[] _nodes = [];
    private int[] _oversize = [];
    private int _oversizeCount;
    private int _nodeEnd; // nodes ever handed out
    private int _freeNode = -1;
    private int _liveNodes;
    private int _members;

    private long _plannedNodes;
    private int _plannedOversize;
    private int _plannedKeyBound;

    public SpatialIndex(PhysicalCatalog catalog, int cellSize)
    {
        Catalog = catalog;
        CellSize = cellSize;
    }

    public PhysicalCatalog Catalog { get; }

    public int CellSize { get; }

    public SpatialStatistics Statistics => new(
        _members,
        _oversizeCount,
        _liveNodes,
        _cells.Count,
        _nodes.Length,
        ((long)_nodes.Length * Unsafe.SizeOf<Node>()) + ((long)_entries.Length * Unsafe.SizeOf<Entry>()) +
        (_oversize.Length * sizeof(int)) + ((long)_cells.EnsureCapacity(0) * 24));

    public int CellOf(long centimetres) =>
        (int)Math.Clamp((centimetres >= 0 ? centimetres : centimetres - CellSize + 1) / CellSize, int.MinValue, int.MaxValue);

    public static ulong CellKey(int x, int z) =>
        // An odd multiplier is a bijection and spreads neighbouring cells over the hash table.
        unchecked((((ulong)(uint)x << 32) | (uint)z) * 0x9E3779B97F4A7C15UL);

    public bool TryGetCell(int x, int z, out int node) => _cells.TryGetValue(CellKey(x, z), out node);

    public ref readonly Node NodeAt(int node) => ref _nodes[node];

    public ref readonly Entry EntryAt(int key) => ref _entries[key];

    public ReadOnlySpan<int> Oversize => _oversize.AsSpan(0, _oversizeCount);

    public void BeginPlan()
    {
        _plannedNodes = 0;
        _plannedOversize = 0;
        _plannedKeyBound = 0;
    }

    public string? Plan(int key, bool present, in SpatialBody value)
    {
        if (!present)
        {
            return null;
        }

        if (SpatialGeometry.Bounds(Catalog, in value, out var bounds, out _) is { } reason)
        {
            return reason;
        }

        _plannedKeyBound = Math.Max(_plannedKeyBound, key + 1);
        var placed = Place(in bounds);
        if ((uint)key < (uint)_entries.Length && SameCells(in _entries[key], in placed))
        {
            return null;
        }

        if (placed.Kind == Oversized)
        {
            _plannedOversize++;
        }
        else
        {
            _plannedNodes += CellCount(in placed);
        }

        return null;
    }

    /// <summary>All allocation of a publication happens here, for the aggregate of its changes. Content is unchanged.</summary>
    public void Reserve()
    {
        if (_plannedKeyBound > _entries.Length)
        {
            Array.Resize(ref _entries, Grown(_entries.Length, _plannedKeyBound));
        }

        // Nodes freed by the same commit are not counted: an upper bound keeps publication order irrelevant.
        var live = _liveNodes + _plannedNodes;
        if (live > Array.MaxLength)
        {
            throw new SimulationException("spatial.capacity", "The spatial index cannot hold that many cell memberships.");
        }

        if (live > _nodes.Length)
        {
            Array.Resize(ref _nodes, Grown(_nodes.Length, (int)live));
        }

        var cells = (int)Math.Min(_cells.Count + _plannedNodes, Array.MaxLength);
        if (_cells.EnsureCapacity(0) < cells)
        {
            _cells.EnsureCapacity(Grown(_cells.EnsureCapacity(0), cells));
        }

        if (_oversizeCount + _plannedOversize > _oversize.Length)
        {
            Array.Resize(ref _oversize, Grown(_oversize.Length, _oversizeCount + _plannedOversize));
        }
    }

    /// <summary>Publishes one changed key. Cannot fail: capacity is reserved and the value was planned.</summary>
    public void Apply(int key, bool present, in SpatialBody value)
    {
        if (!present)
        {
            if ((uint)key < (uint)_entries.Length && _entries[key].Kind != Absent)
            {
                Unlink(key);
                _entries[key] = default;
                _members--;
            }

            return;
        }

        SpatialGeometry.Bounds(Catalog, in value, out var bounds, out var state);
        var placed = Place(in bounds);
        placed.Categories = state.Categories;
        ref var entry = ref _entries[key];
        if (SameCells(in entry, in placed))
        {
            entry.Bounds = placed.Bounds;
            entry.Categories = placed.Categories;
            return;
        }

        if (entry.Kind == Absent)
        {
            _members++;
        }
        else
        {
            Unlink(key);
        }

        entry = placed;
        Link(key);
    }

    private static int Grown(int current, int needed) =>
        (int)Math.Max(needed, Math.Min(Array.MaxLength, Math.Max(16L, current * 2L)));

    private static long CellCount(in Entry e) => ((long)e.CellMaxX - e.CellMinX + 1) * ((long)e.CellMaxZ - e.CellMinZ + 1);

    private static bool SameCells(in Entry a, in Entry b) =>
        a.Kind == b.Kind && (a.Kind == Oversized ||
            (a.Kind == InGrid && a.CellMinX == b.CellMinX && a.CellMinZ == b.CellMinZ && a.CellMaxX == b.CellMaxX && a.CellMaxZ == b.CellMaxZ));

    private Entry Place(in SpatialBounds bounds)
    {
        var placed = new Entry
        {
            Bounds = bounds,
            CellMinX = CellOf(bounds.MinX),
            CellMinZ = CellOf(bounds.MinZ),
            CellMaxX = CellOf(bounds.MaxX),
            CellMaxZ = CellOf(bounds.MaxZ),
            Head = -1,
        };
        var wide = (long)placed.CellMaxX - placed.CellMinX + 1;
        var deep = (long)placed.CellMaxZ - placed.CellMinZ + 1;
        placed.Kind = wide > MaxCellsPerBody || deep > MaxCellsPerBody || wide * deep > MaxCellsPerBody ? Oversized : InGrid;
        return placed;
    }

    private void Link(int key)
    {
        ref var entry = ref _entries[key];
        if (entry.Kind == Oversized)
        {
            entry.Head = _oversizeCount;
            _oversize[_oversizeCount++] = key;
            return;
        }

        for (var x = (long)entry.CellMinX; x <= entry.CellMaxX; x++)
        {
            for (var z = (long)entry.CellMinZ; z <= entry.CellMaxZ; z++)
            {
                var node = _freeNode;
                if (node >= 0)
                {
                    _freeNode = _nodes[node].Next;
                }
                else
                {
                    node = _nodeEnd++;
                }

                var cell = CellKey((int)x, (int)z);
                var first = _cells.TryGetValue(cell, out var head) ? head : -1;
                _nodes[node] = new Node { Cell = cell, Key = key, Next = first, Previous = -1, Sibling = entry.Head };
                if (first >= 0)
                {
                    _nodes[first].Previous = node;
                }

                _cells[cell] = node;
                entry.Head = node;
                _liveNodes++;
            }
        }
    }

    private void Unlink(int key)
    {
        ref var entry = ref _entries[key];
        if (entry.Kind == Oversized)
        {
            var last = _oversize[--_oversizeCount];
            _oversize[entry.Head] = last;
            _entries[last].Head = entry.Head;
            return;
        }

        var node = entry.Head;
        while (node >= 0)
        {
            ref var current = ref _nodes[node];
            var sibling = current.Sibling;
            if (current.Previous >= 0)
            {
                _nodes[current.Previous].Next = current.Next;
                if (current.Next >= 0)
                {
                    _nodes[current.Next].Previous = current.Previous;
                }
            }
            else if (current.Next >= 0)
            {
                _nodes[current.Next].Previous = -1;
                _cells[current.Cell] = current.Next;
            }
            else
            {
                _cells.Remove(current.Cell); // Empty cells are not retained.
            }

            current.Next = _freeNode;
            _freeNode = node;
            _liveNodes--;
            node = sibling;
        }
    }

    public struct Entry
    {
        public SpatialBounds Bounds;
        public int CellMinX;
        public int CellMinZ;
        public int CellMaxX;
        public int CellMaxZ;
        public uint Categories;
        public int Head; // first node, or the position in the oversize list
        public byte Kind;

        public readonly bool Present => Kind != Absent;
    }

    public struct Node
    {
        public ulong Cell;
        public int Key;
        public int Next; // in the cell, or in the free list
        public int Previous;
        public int Sibling; // next cell of the same body
    }
}

/// <summary>
/// A derived structure kept consistent with a store at its commit boundary: planned and reserved while the
/// commit can still be refused, applied when it publishes.
/// </summary>
internal interface IStoreIndex<T>
    where T : unmanaged
{
    void BeginPlan();

    string? Plan(int key, bool present, in T value);

    void Reserve();

    void Apply(int key, bool present, in T value);
}
