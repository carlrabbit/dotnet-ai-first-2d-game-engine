namespace Engine.Simulation;

/// <summary>Occupancy of a spatial index. Capacities keep their largest size.</summary>
public readonly record struct SpatialStatistics(
    int Members,
    int OversizeMembers,
    int Memberships,
    int OccupiedCells,
    int MembershipCapacity,
    long ReservedBytes);

/// <summary>A closed world area in centimetres; the elevation is unbounded unless given.</summary>
public readonly record struct SpatialArea(int MinX, int MinZ, int MaxX, int MaxZ, int MinY = int.MinValue, int MaxY = int.MaxValue);

/// <summary>
/// Caller-owned result storage. A query clears it and grows it when needed, never truncating; once warm it
/// allocates nothing. Not to be shared between concurrent queries. Result order is unspecified.
/// </summary>
public sealed class SpatialResults(int capacity = 16)
{
    private EntityId[] _items = new EntityId[Math.Max(1, capacity)];

    public int Count { get; private set; }

    /// <summary>Bodies the last query examined in its broad phase.</summary>
    public int Examined { get; internal set; }

    public int Capacity => _items.Length;

    public ReadOnlySpan<EntityId> Items => _items.AsSpan(0, Count);

    public EntityId this[int index] => Items[index];

    public void Clear() => (Count, Examined) = (0, 0);

    public bool Contains(EntityId id) => Items.Contains(id);

    internal void Add(EntityId id)
    {
        if (Count == _items.Length)
        {
            Array.Resize(ref _items, checked(Count * 2));
        }

        _items[Count++] = id;
    }

    internal void Replace(int index, EntityId id) => _items[index] = id;

    internal void Truncate(int count) => Count = count;
}

/// <summary>
/// Spatial queries over one store under a claim covering the whole store. Inside an atomic scope they see
/// the scope's own creations, moves and removals; other executions only ever see committed bodies.
/// </summary>
public readonly ref partial struct SpatialReader
{
    /// <summary>Category mask that matches every body, including one without categories.</summary>
    public const uint AllCategories = uint.MaxValue;

    private readonly Frame _frame;
    private readonly ComponentStore<SpatialBody> _store;
    private readonly SpatialIndex _index;

    internal SpatialReader(Frame frame, ComponentStore<SpatialBody> store, SpatialIndex index)
    {
        _frame = frame;
        _store = store;
        _index = index;
    }

    public PhysicalCatalog Catalog => _index.Catalog;

    public int CellSize => _index.CellSize;

    /// <summary>The committed index, without staged changes.</summary>
    public SpatialStatistics Statistics => _index.Statistics;

    /// <summary>The conservative world bounds of a body.</summary>
    public bool TryGetBounds(EntityId id, out SpatialBounds bounds)
    {
        bounds = default;
        var slot = _store.SlotOf(id);
        if (slot < 0)
        {
            return false;
        }

        Evaluate(in _store.ValueRef(slot), out bounds);
        return true;
    }

    /// <summary>Bodies whose bounds intersect or touch the area: a range query and a broad phase.</summary>
    public void Query(in SpatialArea area, SpatialResults results, uint categories = AllCategories)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        var search = new Search(area.MinX, area.MinY, area.MinZ, area.MaxX, area.MaxY, area.MaxZ, categories, default, -1);
        Gather(in search, results);
    }

    /// <summary>Bodies whose bounds come within a horizontal distance of a point, at any elevation.</summary>
    public void QueryRadius(WorldPosition center, int radius, SpatialResults results, uint categories = AllCategories)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        results.Clear();
        var search = new Search(
            Saturate((long)center.X - radius), int.MinValue, Saturate((long)center.Z - radius),
            Saturate((long)center.X + radius), int.MaxValue, Saturate((long)center.Z + radius),
            categories, center, radius);
        Gather(in search, results);
    }

    /// <summary>
    /// Bodies whose <paramref name="otherRole"/> geometry shares positive volume with the candidate's
    /// <paramref name="role"/> geometry. The candidate need not exist. Whether an overlap forbids anything is
    /// the game's decision; checking and then writing inside one atomic scope places atomically.
    /// </summary>
    public void FindOverlaps(in SpatialBody candidate, int role, int otherRole, SpatialResults results, EntityId ignore = default, uint categories = AllCategories)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if ((uint)role >= (uint)Catalog.Roles.Count || (uint)otherRole >= (uint)Catalog.Roles.Count)
        {
            throw _frame.Fail("spatial.role", $"'{_store.Name}' has roles 0 to {Catalog.Roles.Count - 1}.");
        }

        var state = Evaluate(in candidate, out var bounds);
        var search = new Search(bounds.MinX, bounds.MinY, bounds.MinZ, bounds.MaxX, bounds.MaxY, bounds.MaxZ, categories, default, -1);
        Gather(in search, results);
        var kept = 0;
        var found = results.Count;
        for (var i = 0; i < found; i++)
        {
            var id = results.Items[i];
            if (id == ignore)
            {
                continue;
            }

            ref var other = ref _store.ValueRef(_store.SlotOf(id.Index));
            var otherState = Catalog.Find(other.Definition, other.State)!;
            if (SpatialGeometry.Overlaps(in candidate, state, role, in other, otherState, otherRole))
            {
                results.Replace(kept++, id);
            }
        }

        results.Truncate(kept);
    }

    private static int Saturate(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private CompiledState Evaluate(in SpatialBody body, out SpatialBounds bounds) =>
        SpatialGeometry.Bounds(Catalog, in body, out bounds, out var state) is { } reason
            ? throw _frame.Fail("spatial.invalid", $"'{_store.Name}': {reason}.")
            : state;

    private void Gather(in Search search, SpatialResults results)
    {
        if (search.MinX > search.MaxX || search.MinY > search.MaxY || search.MinZ > search.MaxZ)
        {
            return;
        }

        var journal = _frame.ActiveJournal(_store);
        int minX = _index.CellOf(search.MinX), maxX = _index.CellOf(search.MaxX);
        int minZ = _index.CellOf(search.MinZ), maxZ = _index.CellOf(search.MaxZ);
        var wide = (long)maxX - minX + 1;
        var deep = (long)maxZ - minZ + 1;
        var limit = Math.Max(64, _store.ValueCount);

        // A query covering more cells than there are bodies is cheaper as a walk over the bodies.
        if (wide > limit || deep > limit || wide * deep > limit)
        {
            Scan(in search, journal is not null, results);
            return;
        }

        for (var x = (long)minX; x <= maxX; x++)
        {
            for (var z = (long)minZ; z <= maxZ; z++)
            {
                if (!_index.TryGetCell((int)x, (int)z, out var node))
                {
                    continue;
                }

                for (; node >= 0; node = _index.NodeAt(node).Next)
                {
                    var key = _index.NodeAt(node).Key;
                    ref readonly var entry = ref _index.EntryAt(key);

                    // A body in several cells is reported by the first one the query shares with it.
                    if (x != Math.Max(entry.CellMinX, minX) || z != Math.Max(entry.CellMinZ, minZ) ||
                        (journal is not null && _store.TouchedRef(key) != 0))
                    {
                        continue;
                    }

                    Consider(in search, key, entry.Bounds, entry.Categories, results);
                }
            }
        }

        foreach (var key in _index.Oversize)
        {
            if (journal is null || _store.TouchedRef(key) == 0)
            {
                ref readonly var entry = ref _index.EntryAt(key);
                Consider(in search, key, entry.Bounds, entry.Categories, results);
            }
        }

        // Touched keys as they are now; the committed entries above were skipped.
        for (var i = 0; journal is not null && i < journal.Count; i++)
        {
            var key = journal.KeyAt(i);
            var slot = _store.SlotOf(key);
            if (slot >= 0)
            {
                var state = Evaluate(in _store.ValueRef(slot), out var bounds);
                Consider(in search, key, bounds, state.Categories, results);
            }
        }
    }

    private void Scan(in Search search, bool staged, SpatialResults results)
    {
        for (var slot = 0; slot < _store.ValueCount; slot++)
        {
            var key = _store.OwnerAt(slot).Index;
            if (staged && _store.TouchedRef(key) != 0)
            {
                var state = Evaluate(in _store.ValueRef(slot), out var bounds);
                Consider(in search, key, bounds, state.Categories, results);
            }
            else
            {
                ref readonly var entry = ref _index.EntryAt(key);
                Consider(in search, key, entry.Bounds, entry.Categories, results);
            }
        }
    }

    private void Consider(in Search search, int key, in SpatialBounds bounds, uint categories, SpatialResults results)
    {
        results.Examined++;
        if ((search.Categories != AllCategories && (categories & search.Categories) == 0) ||
            bounds.MinX > search.MaxX || bounds.MaxX < search.MinX ||
            bounds.MinY > search.MaxY || bounds.MaxY < search.MinY ||
            bounds.MinZ > search.MaxZ || bounds.MaxZ < search.MinZ)
        {
            return;
        }

        if (search.Radius >= 0)
        {
            var dx = Math.Max(0, Math.Max((long)bounds.MinX - search.Center.X, (long)search.Center.X - bounds.MaxX));
            var dz = Math.Max(0, Math.Max((long)bounds.MinZ - search.Center.Z, (long)search.Center.Z - bounds.MaxZ));
            long radius = search.Radius;
            if (dx > radius || dz > radius || (dx * dx) + (dz * dz) > radius * radius)
            {
                return;
            }
        }

        results.Add(_store.OwnerAt(_store.SlotOf(key)));
    }

    private readonly record struct Search(
        int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ, uint Categories, WorldPosition Center, int Radius);
}
