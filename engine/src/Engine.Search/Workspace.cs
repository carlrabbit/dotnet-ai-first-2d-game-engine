namespace Engine.Search;

/// <summary>
/// Variable sized branch state a domain keeps beside the scalar slot. Every member works on slot numbers
/// below the capacity it was created for and must not allocate.
/// </summary>
public interface IBranchStorage
{
    /// <summary>Gives a root slot its empty state.</summary>
    void Initialize(int slot);

    /// <summary>Copies the populated part of one slot over another.</summary>
    void Copy(int from, int to);

    /// <summary>Discards a released slot.</summary>
    void Reset(int slot);
}

/// <summary>
/// One contiguous preallocated array with a fixed slice per slot. A branch copies only its populated prefix.
/// </summary>
public sealed class BranchSlices<T> : IBranchStorage
    where T : unmanaged
{
    private readonly T[] _items;
    private readonly int[] _counts;

    public BranchSlices(int slots, int perSlot)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(perSlot, 1);
        PerSlot = perSlot;
        _items = new T[checked(slots * perSlot)];
        _counts = new int[slots];
    }

    public int PerSlot { get; }

    public int Count(int slot) => _counts[slot];

    public ReadOnlySpan<T> Items(int slot) => _items.AsSpan(slot * PerSlot, _counts[slot]);

    public ref T At(int slot, int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_counts[slot], nameof(index));
        return ref _items[(slot * PerSlot) + index];
    }

    public bool TryAdd(int slot, in T item)
    {
        if (_counts[slot] == PerSlot)
        {
            return false;
        }

        _items[(slot * PerSlot) + _counts[slot]++] = item;
        return true;
    }

    public void Initialize(int slot) => _counts[slot] = 0;

    public void Copy(int from, int to)
    {
        Items(from).CopyTo(_items.AsSpan(to * PerSlot, PerSlot));
        _counts[to] = _counts[from];
    }

    public void Reset(int slot) => _counts[slot] = 0;
}

/// <summary>Names a live branch of one evaluation of one workspace.</summary>
public readonly record struct BranchHandle(int Workspace, long Evaluation, int Slot, int Generation)
{
    public bool IsNone => Workspace == 0;
}

/// <summary>Read access to a branch for the duration of a call.</summary>
public readonly ref struct BranchView<TScalar>
    where TScalar : unmanaged
{
    private readonly ref readonly TScalar _scalar;

    internal BranchView(ref readonly TScalar scalar, int slot)
    {
        _scalar = ref scalar;
        Slot = slot;
    }

    /// <summary>The slot that domain owned <see cref="IBranchStorage"/> is addressed by.</summary>
    public int Slot { get; }

    public ref readonly TScalar Scalar => ref _scalar;
}

/// <summary>Write access to a branch for the duration of a call.</summary>
public readonly ref struct BranchWriter<TScalar>
    where TScalar : unmanaged
{
    private readonly ref TScalar _scalar;

    internal BranchWriter(ref TScalar scalar, int slot)
    {
        _scalar = ref scalar;
        Slot = slot;
    }

    public int Slot { get; }

    public ref TScalar Scalar => ref _scalar;
}

/// <summary>
/// Preallocated branch slots. <see cref="Begin"/> starts an evaluation and invalidates every handle of earlier
/// ones; a released slot invalidates its handle. Exhaustion refuses; nothing is allocated after construction.
/// </summary>
public sealed class BranchWorkspace<TScalar>
    where TScalar : unmanaged
{
    private static int _identities;
    private readonly TScalar[] _scalars;
    private readonly int[] _generations;
    private readonly bool[] _live;
    private readonly int[] _free;
    private readonly IBranchStorage? _storage;
    private readonly int _identity = Interlocked.Increment(ref _identities);
    private long _evaluation;
    private int _freeCount;

    public BranchWorkspace(int capacity, IBranchStorage? storage = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _scalars = new TScalar[capacity];
        _generations = new int[capacity];
        _live = new bool[capacity];
        _free = new int[capacity];
        _storage = storage;
        Refill();
    }

    public int Capacity => _scalars.Length;

    public int Live => _scalars.Length - _freeCount;

    public int HighWater { get; private set; }

    public void Begin()
    {
        Clear();
        _evaluation++;
        HighWater = 0;
    }

    /// <summary>Releases every live branch.</summary>
    public void Clear()
    {
        for (var slot = 0; slot < _live.Length; slot++)
        {
            if (_live[slot])
            {
                Discard(slot);
            }
        }

        Refill();
    }

    public bool TryRoot(out BranchHandle handle)
    {
        if (!TryTake(out var slot))
        {
            handle = default;
            return false;
        }

        _scalars[slot] = default;
        _storage?.Initialize(slot);
        handle = HandleOf(slot);
        return true;
    }

    public bool TryFork(BranchHandle parent, out BranchHandle child)
    {
        var from = Slot(parent);
        if (!TryTake(out var slot))
        {
            child = default;
            return false;
        }

        _scalars[slot] = _scalars[from];
        _storage?.Copy(from, slot);
        child = HandleOf(slot);
        return true;
    }

    public void Release(BranchHandle handle)
    {
        var slot = Slot(handle);
        Discard(slot);
        _free[_freeCount++] = slot;
    }

    public bool IsLive(BranchHandle handle) =>
        handle.Workspace == _identity && handle.Evaluation == _evaluation &&
        (uint)handle.Slot < (uint)_live.Length && _live[handle.Slot] && _generations[handle.Slot] == handle.Generation;

    public BranchView<TScalar> Read(BranchHandle handle)
    {
        var slot = Slot(handle);
        return new BranchView<TScalar>(in _scalars[slot], slot);
    }

    public BranchWriter<TScalar> Write(BranchHandle handle)
    {
        var slot = Slot(handle);
        return new BranchWriter<TScalar>(ref _scalars[slot], slot);
    }

    private int Slot(BranchHandle handle) => IsLive(handle)
        ? handle.Slot
        : throw new InvalidOperationException("The branch handle is stale or belongs to another workspace.");

    private BranchHandle HandleOf(int slot) => new(_identity, _evaluation, slot, _generations[slot]);

    private bool TryTake(out int slot)
    {
        if (_freeCount == 0)
        {
            slot = -1;
            return false;
        }

        slot = _free[--_freeCount];
        _live[slot] = true;
        HighWater = Math.Max(HighWater, Live);
        return true;
    }

    private void Discard(int slot)
    {
        _live[slot] = false;
        _generations[slot]++;
        _storage?.Reset(slot);
    }

    private void Refill()
    {
        _freeCount = _free.Length;
        for (var i = 0; i < _free.Length; i++)
        {
            _free[i] = _free.Length - 1 - i;
        }
    }
}

/// <summary>A bounded set of reusable evaluators. An exhausted pool refuses instead of creating another.</summary>
public sealed class WorkspacePool<T>
    where T : class
{
    private readonly T[] _items;
    private readonly bool[] _leased;
    private readonly long[] _generations;
    private readonly Lock _gate = new();

    public WorkspacePool(int count, Func<int, T> create)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentNullException.ThrowIfNull(create);
        _items = new T[count];
        _leased = new bool[count];
        _generations = new long[count];
        for (var i = 0; i < count; i++)
        {
            _items[i] = create(i);
        }
    }

    public int Capacity => _items.Length;

    public int Leased { get; private set; }

    public bool TryLease(out Lease lease)
    {
        lock (_gate)
        {
            for (var i = 0; i < _items.Length; i++)
            {
                if (!_leased[i])
                {
                    _leased[i] = true;
                    Leased++;
                    lease = new Lease(this, i, ++_generations[i]);
                    return true;
                }
            }
        }

        lease = default;
        return false;
    }

    /// <summary>Returns a lease once; disposing a copy of it again does nothing.</summary>
    public readonly struct Lease : IDisposable
    {
        private readonly WorkspacePool<T>? _pool;
        private readonly int _index;
        private readonly long _generation;

        internal Lease(WorkspacePool<T> pool, int index, long generation)
        {
            _pool = pool;
            _index = index;
            _generation = generation;
        }

        public T Value => _pool is not null && _pool._generations[_index] == _generation && _pool._leased[_index]
            ? _pool._items[_index]
            : throw new InvalidOperationException("The lease was returned.");

        public void Dispose()
        {
            if (_pool is null)
            {
                return;
            }

            lock (_pool._gate)
            {
                if (_pool._leased[_index] && _pool._generations[_index] == _generation)
                {
                    _pool._leased[_index] = false;
                    _pool.Leased--;
                }
            }
        }
    }
}
