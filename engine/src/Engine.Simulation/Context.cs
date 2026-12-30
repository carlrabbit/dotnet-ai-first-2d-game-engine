namespace Engine.Simulation;

public delegate TResult OperationBody<in TArgs, out TResult>(SimContext context, TArgs args);

public delegate void OperationAction<in TArgs>(SimContext context, TArgs args);

public delegate Decision AtomicBody<in TArgs>(SimContext context, TArgs args);

public delegate TResult SetupBody<out TResult>(SimContext context);

/// <summary>Edits a copy of one value; the store then publishes what differs.</summary>
public delegate void UpdateBody<T, in TArgs>(EntityId id, ref T value, TArgs args)
    where T : unmanaged;

/// <summary>
/// The authority of one admitted execution. This and the views it hands out are ref structs: the compiler
/// keeps them on the executing thread's stack, so they cannot be stored, captured by a lambda or task,
/// or used after the operation returned. Composed operations pass the context on and share its authority
/// and atomic scope.
/// </summary>
public readonly ref struct SimContext
{
    private readonly Frame _frame;

    internal SimContext(Frame frame) => _frame = frame;

    internal Frame Frame => _frame;

    public SimulationInstant Now => _frame.Stamp.At;

    public long Correlation => _frame.Stamp.Correlation;

    public string Origin => _frame.Origin;

    public bool InAtomicScope => _frame.InAtomic;

    /// <summary>The scheduled request being handled; default outside a request handler.</summary>
    public RequestHandle Request => _frame.Request;

    /// <summary>Inspects pending requests. Reads inside an atomic scope see its staged changes.</summary>
    public RequestReader<TArgs> Read<TArgs>(RequestQueue<TArgs> queue)
        where TArgs : unmanaged
    {
        _frame.Claimed(queue, false);
        return new(_frame, queue);
    }

    /// <summary>Schedules, cancels and reschedules requests. Changes need a structure claim on the queue.</summary>
    public RequestWriter<TArgs> Write<TArgs>(RequestQueue<TArgs> queue)
        where TArgs : unmanaged => new(_frame, queue, _frame.Claimed(queue, true));

    /// <summary>Upper bound of entity keys, including creations staged by this execution.</summary>
    public int EntityKeyBound => _frame.World.Entities.KeyBound;

    public bool IsAlive(EntityId id) => _frame.World.Entities.IsAlive(id);

    public ComponentReader<T> Read<T>(ComponentStore<T> store)
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, false));

    public ComponentWriter<T> Write<T>(ComponentStore<T> store)
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, true));

    public SequenceReader<T> Read<T>(SequenceStore<T> store)
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, false));

    /// <summary>Changes sequences: content under a write claim, membership and growth under a structure claim.</summary>
    public SequenceWriter<T> Write<T>(SequenceStore<T> store)
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, true));

    public DenseReader<TAddress, T> Read<TAddress, T>(DenseStore<TAddress, T> store)
        where TAddress : unmanaged
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, false));

    public DenseWriter<TAddress, T> Write<TAddress, T>(DenseStore<TAddress, T> store)
        where TAddress : unmanaged
        where T : unmanaged => new(_frame, store, _frame.Claimed(store, true));

    /// <summary>Lookup and adjacency of a relationship store. Needs a claim on the whole store.</summary>
    public RelationshipReader<TSource, TTarget, TValue> Read<TSource, TTarget, TValue>(RelationshipStore<TSource, TTarget, TValue> store)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
        where TValue : unmanaged
    {
        _frame.Claimed(store, false);
        return new(_frame, store);
    }

    /// <summary>Changes a relationship store: values under a write claim, membership under a structure claim.</summary>
    public RelationshipWriter<TSource, TTarget, TValue> Write<TSource, TTarget, TValue>(RelationshipStore<TSource, TTarget, TValue> store)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
        where TValue : unmanaged => new(_frame, store, _frame.Claimed(store, true));

    /// <summary>
    /// Spatial queries over an indexed store. Needs read or write access to the whole store.
    /// </summary>
    public SpatialReader Spatial(ComponentStore<SpatialBody> store) => _frame.Spatial(store);

    /// <summary>Needs exclusive access.</summary>
    public EntityId CreateEntity() => _frame.CreateEntity();

    /// <summary>Removes the entity and all its components in one commit. Needs exclusive access.</summary>
    public bool DestroyEntity(EntityId id) => _frame.DestroyEntity(id);

    /// <summary>
    /// Runs <paramref name="body"/> as one atomic change: reads inside see its writes, and either every
    /// change is published together or none is. A scope inside a scope joins it.
    /// </summary>
    public CommitResult Atomic<TArgs>(TArgs args, AtomicBody<TArgs> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        return _frame.Atomic(args, body);
    }
}

/// <summary>Enumerates the member entities of a component store within the claimed key ranges.</summary>
public ref struct EntityEnumerator<T>
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly ComponentStore<T> _store;
    private readonly KeyRange[]? _ranges; // Null: the whole store, walked in storage order.
    private readonly int _layout;
    private int _range;
    private int _position;

    internal EntityEnumerator(Frame frame, ComponentStore<T> store, KeyRange[] ranges)
    {
        _frame = frame;
        _store = store;
        _ranges = ranges.Length == 1 && ranges[0] == KeyRange.All ? null : ranges;
        _layout = store.LayoutVersion;
        _range = 0;
        _position = _ranges is null || ranges.Length == 0 ? -1 : ranges[0].Start - 1;
        Current = default;
    }

    public EntityId Current { get; private set; }

    public bool MoveNext()
    {
        if (_layout != _store.LayoutVersion)
        {
            throw _frame.Fail("enumeration.modified", $"Members of '{_store.Name}' changed during enumeration.");
        }

        if (_ranges is null)
        {
            if (++_position >= _store.ValueCount)
            {
                return false;
            }

            Current = _store.OwnerAt(_position);
            return true;
        }

        while (_range < _ranges.Length)
        {
            var end = Math.Min(_ranges[_range].End, _store.KeyLimit);
            while (++_position < end)
            {
                var slot = _store.SlotOf(_position);
                if (slot >= 0)
                {
                    Current = _store.OwnerAt(slot);
                    return true;
                }
            }

            if (++_range < _ranges.Length)
            {
                _position = _ranges[_range].Start - 1;
            }
        }

        return false;
    }
}

public readonly ref struct ComponentReader<T>
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly ComponentStore<T> _store;
    private readonly StoreAccess _access;

    internal ComponentReader(Frame frame, ComponentStore<T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    /// <summary>False for a stale id or an absent component.</summary>
    public bool TryGet(EntityId id, out T value) => Components.TryGet(_frame, _store, _access, id, out value);

    public bool Has(EntityId id) => Components.TryGet(_frame, _store, _access, id, out _);

    public T Get(EntityId id) => Components.Get(_frame, _store, _access, id);

    public EntityEnumerator<T> GetEnumerator() => new(_frame, _store, _access.Readable);
}

public readonly ref struct ComponentWriter<T>
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly ComponentStore<T> _store;
    private readonly StoreAccess _access;

    internal ComponentWriter(Frame frame, ComponentStore<T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    public bool TryGet(EntityId id, out T value) => Components.TryGet(_frame, _store, _access, id, out value);

    public bool Has(EntityId id) => Components.TryGet(_frame, _store, _access, id, out _);

    public T Get(EntityId id) => Components.Get(_frame, _store, _access, id);

    /// <summary>Replaces an existing value.</summary>
    public WriteStatus Set(EntityId id, in T value)
    {
        _frame.CheckKey(_store, _access.Written, id.Index, "write");
        var slot = _store.SlotOf(id);
        if (slot < 0)
        {
            throw _frame.Missing(_store, id);
        }

        return _store.Write(_frame, slot, id.Index, in value);
    }

    /// <summary>Needs a structure claim.</summary>
    public WriteStatus Add(EntityId id, in T value) => _frame.Add(_store, _access, id, in value);

    /// <summary>Needs a structure claim.</summary>
    public WriteStatus Remove(EntityId id) => _frame.Remove(_store, _access, id);

    /// <summary>
    /// The bulk path for periodic systems: visits every member in the claimed write ranges and publishes
    /// what the body changed, without a command or allocation per entity. Returns the number changed.
    /// A store invariant violation stops the pass with an exception.
    /// </summary>
    public int Update<TArgs>(TArgs args, UpdateBody<T, TArgs> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var changed = 0;
        var chunk = !_frame.InAtomic && !_store.IsIndexed && _store.Observers.Length != 0 ? _frame.ChunkFor(_store) : null;
        try
        {
            var members = new EntityEnumerator<T>(_frame, _store, _access.Written);
            while (members.MoveNext())
            {
                var id = members.Current;
                var slot = _store.SlotOf(id.Index);
                var value = _store.ValueRef(slot);
                body(id, ref value, args);
                var status = chunk is null
                    ? _store.Write(_frame, slot, id.Index, in value)
                    : _store.WriteDeferred(_frame, chunk, slot, id.Index, in value);
                if (status == WriteStatus.Rejected)
                {
                    throw _frame.Fail("invariant.violated", $"Update of {_store.Name} {id} was refused.");
                }

                if (status != WriteStatus.NoChange)
                {
                    changed++;
                }
            }
        }
        finally
        {
            // Writes made before a failure are immediate commits and stay.
            if (chunk is not null)
            {
                _store.Flush(_frame, chunk);
            }
        }

        return changed;
    }

    public EntityEnumerator<T> GetEnumerator() => new(_frame, _store, _access.Written);
}

internal static class Components
{
    public static bool TryGet<T>(Frame frame, ComponentStore<T> store, StoreAccess access, EntityId id, out T value)
        where T : unmanaged
    {
        frame.CheckKey(store, access.Readable, id.Index, "read");
        var slot = store.SlotOf(id);
        value = slot < 0 ? default : store.ValueRef(slot);
        return slot >= 0;
    }

    public static T Get<T>(Frame frame, ComponentStore<T> store, StoreAccess access, EntityId id)
        where T : unmanaged =>
        TryGet(frame, store, access, id, out var value) ? value : throw frame.Missing(store, id);
}

public readonly ref struct DenseReader<TAddress, T>
    where TAddress : unmanaged
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly DenseStore<TAddress, T> _store;
    private readonly StoreAccess _access;

    internal DenseReader(Frame frame, DenseStore<TAddress, T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    public T Get(TAddress address)
    {
        var index = _frame.Resolve(_store, address);
        _frame.CheckKey(_store, _access.Readable, index, "read");
        return _store.ValueRef(index);
    }
}

public readonly ref struct DenseWriter<TAddress, T>
    where TAddress : unmanaged
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly DenseStore<TAddress, T> _store;
    private readonly StoreAccess _access;

    internal DenseWriter(Frame frame, DenseStore<TAddress, T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    public T Get(TAddress address)
    {
        var index = _frame.Resolve(_store, address);
        _frame.CheckKey(_store, _access.Readable, index, "read");
        return _store.ValueRef(index);
    }

    public WriteStatus Set(TAddress address, in T value)
    {
        var index = _frame.Resolve(_store, address);
        _frame.CheckKey(_store, _access.Written, index, "write");
        return _store.Write(_frame, index, index, in value);
    }

    /// <summary>Visits every cell of the claimed write ranges; see <see cref="ComponentWriter{T}.Update"/>.</summary>
    public int Update<TArgs>(TArgs args, CellUpdate<TAddress, T, TArgs> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var changed = 0;
        var chunk = !_frame.InAtomic && _store.Observers.Length != 0 ? _frame.ChunkFor(_store) : null;
        var resolving = false;
        try
        {
            foreach (var range in _access.Written)
            {
                var end = Math.Min(range.End, _store.ValueCount);
                for (var index = range.Start; index < end; index++)
                {
                    var value = _store.ValueRef(index);
                    resolving = true;
                    var address = _store.Layout.AddressOf(index);
                    resolving = false;
                    body(address, ref value, args);
                    var status = chunk is null
                        ? _store.Write(_frame, index, index, in value)
                        : _store.WriteDeferred(_frame, chunk, index, index, in value);
                    if (status == WriteStatus.Rejected)
                    {
                        throw _frame.Fail("invariant.violated", $"Update of {_store.Name}[{index}] was refused.");
                    }

                    if (status != WriteStatus.NoChange)
                    {
                        changed++;
                    }
                }
            }
        }
        finally
        {
            // A layout that cannot name one of its own cells is a failed access, not a body failure.
            if (resolving)
            {
                _frame.Poison();
            }

            if (chunk is not null)
            {
                _store.Flush(_frame, chunk);
            }
        }

        return changed;
    }
}

public delegate void CellUpdate<in TAddress, T, in TArgs>(TAddress address, ref T value, TArgs args)
    where TAddress : unmanaged
    where T : unmanaged;
