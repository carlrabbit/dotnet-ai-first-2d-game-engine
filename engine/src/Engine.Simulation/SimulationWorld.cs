using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>
/// One logical authority over entities and stores. All reads and writes happen inside an admitted
/// execution; every caller, on any thread, passes the same admission point.
/// Operation bodies, administrative caller code and observer callbacks are synchronous. Scheduling or
/// administering the same world directly from them is refused. The refusal does not follow work to another
/// thread or task: such work must be orchestrated outside these boundaries, or it can deadlock.
/// </summary>
public sealed class SimulationWorld
{
    private const string SetupOrigin = "setup";

    private static int _worlds;

    /// <summary>
    /// The worlds whose caller code this thread is running, innermost on top. A stack, because a body may use
    /// another world, which must not find its way back. Allocated once per thread.
    /// </summary>
    [ThreadStatic]
    private static Stack<(SimulationWorld World, bool IsCallback)>? _boundaries;

    private readonly AdmissionGate _gate = new();
    private readonly Stack<Frame> _frames = new();
    private readonly List<Store> _stores = [];
    private MutationSubscription[] _subscriptions = [];
    private MutationSubscription[] _outcomeObservers = [];
    private long _commits;
    private int _subscriptionIds;
    private int _committedCount;
    private int _committedKeyBound;

    public SimulationWorld()
    {
        Entities = new EntityTable(Interlocked.Increment(ref _worlds));
    }

    /// <summary>Executions admitted and waiting right now. Diagnostic only.</summary>
    public (int Running, int Waiting) Admission => _gate.Counts;

    /// <summary>
    /// Entities as of the latest commit, readable from any thread. Creations and destructions of a running
    /// scope are not included, also when read from inside it.
    /// </summary>
    public int EntityCount => Volatile.Read(ref _committedCount);

    /// <summary>
    /// Upper bound of committed entity keys, for choosing partitions. Inside an execution,
    /// <see cref="SimContext.EntityKeyBound"/> also covers its own staged creations.
    /// </summary>
    public int EntityKeyBound => Volatile.Read(ref _committedKeyBound);

    internal EntityTable Entities { get; }

    internal Store[] ComponentStores { get; private set; } = [];

    internal MutationSubscription[] LifecycleObservers { get; private set; } = [];

    public ComponentStore<T> RegisterComponent<T>(string name)
        where T : unmanaged => Register(name, id => new ComponentStore<T>(this, id, name));

    /// <summary>
    /// The store of physical bodies, with its derived spatial index. Every write path, including generic
    /// component access, keeps the index consistent at commit and refuses bodies that cannot be placed.
    /// </summary>
    public ComponentStore<SpatialBody> RegisterSpatial(string name, PhysicalCatalog catalog, int cellSizeCentimetres = 400)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellSizeCentimetres);
        return Register(name, id => new ComponentStore<SpatialBody>(this, id, name) { Index = new SpatialIndex(catalog, cellSizeCentimetres) });
    }

    public DenseStore<TAddress, T> RegisterStore<TAddress, T>(string name, AddressLayout<TAddress> layout, T initial = default)
        where TAddress : unmanaged
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Register(name, id => new DenseStore<TAddress, T>(this, id, name, layout, in initial));
    }

    /// <summary>
    /// Validated state construction, distinct from gameplay: exclusive, atomic, observable with origin
    /// <c>setup</c>. A store invariant violation rejects the whole arrangement and throws.
    /// </summary>
    public TResult Setup<TResult>(SetupBody<TResult> body, ExecutionStamp stamp = default)
    {
        ArgumentNullException.ThrowIfNull(body);
        var result = default(TResult);
        var operation = Operation.Define<SetupBody<TResult>, CommitResult>(SetupOrigin, AccessSet.Exclusive, (context, build) =>
            context.Atomic(build, (inner, construct) =>
            {
                result = construct(inner);
                return Decision.Commit;
            }));
        var commit = Execute(operation, body, stamp);
        return commit.Status == CommitStatus.Rejected
            ? throw new SimulationException("setup.rejected", commit.Reason!)
            : result!;
    }

    /// <summary>Runs one operation on the calling thread once it is compatible with everything admitted.</summary>
    public TResult Execute<TArgs, TResult>(Operation<TArgs, TResult> operation, TArgs args, ExecutionStamp stamp = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ThrowIfInside();
        CheckWorld(operation.Access);
        return RunAdmitted(Admit(operation.Access, operation.Name, stamp), operation, args);
    }

    /// <summary>Runs a batch and returns when every node has completed or been skipped.</summary>
    public BatchResult Run(ExecutionBatch batch, ExecutionStamp stamp = default, ExecutionMode mode = ExecutionMode.Parallel)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ThrowIfInside();
        return batch.Run(this, stamp, mode);
    }

    /// <summary>
    /// Starts exact retention at a boundary between operations. The optional callback receives the same
    /// records after each publishing execution released its claims; see <see cref="MutationSubscription"/>.
    /// </summary>
    public MutationSubscription Subscribe(MutationFilter filter, Action<ReadOnlyMemory<MutationRecord>>? onRecords = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var copy = filter.Detach();
        if ((copy.Stores?.Any(s => s.World != this) ?? false) || (copy.Fields?.Any(f => f.Store.World != this) ?? false))
        {
            throw new SimulationException("world.mismatch", "A filter names a store of another world.");
        }

        MutationSubscription? subscription = null;
        Quiescent(() =>
        {
            subscription = new MutationSubscription(this, ++_subscriptionIds, copy, onRecords);
            _subscriptions = [.. _subscriptions, subscription];
            Wire();
        });
        return subscription!;
    }

    internal void Unsubscribe(MutationSubscription subscription)
    {
        if (subscription.IsDisposed)
        {
            return;
        }

        // Observers may end a subscription; callbacks run after release, so this cannot deadlock.
        Quiescent(
            () =>
            {
                subscription.Close();
                _subscriptions = [.. _subscriptions.Where(s => s != subscription)];
                Wire();
            },
            allowedInCallback: true);
    }

    internal void InCallback(Action<ReadOnlyMemory<MutationRecord>> callback, MutationRecord[] records)
    {
        using var boundary = Enter(isCallback: true);
        callback(records);
    }

    /// <summary>
    /// Runs an administrative change while nothing else is admitted. The change can run caller code
    /// (invariants, address layouts), which is refused the world like any other body instead of waiting
    /// for the claim its own thread holds.
    /// </summary>
    internal void Quiescent(Action change, bool allowedInCallback = false)
    {
        if (!(allowedInCallback && InnermostBoundary() is true))
        {
            ThrowIfInside();
        }

        var frame = Admit(AccessSet.Exclusive, "admin", default);
        try
        {
            using var boundary = Enter(isCallback: false);
            change();
        }
        finally
        {
            _gate.Release(frame);
            Return(frame);
        }
    }

    internal void CheckWorld(AccessSet access)
    {
        if (access.World is { } world && world != this)
        {
            throw new SimulationException("world.mismatch", "The operation declares access to another world.");
        }
    }

    internal Frame Admit(AccessSet access, string origin, ExecutionStamp stamp)
    {
        var frame = Rent();
        frame.Begin(access, origin, stamp);
        if (!_gate.Request(frame))
        {
            frame.WaitForGrant();
        }

        return frame;
    }

    /// <summary>Requests admission for a batch node; its work item is queued when granted.</summary>
    internal void Enqueue(BatchNode node, ExecutionStamp stamp)
    {
        var frame = Rent();
        frame.Begin(node.Access, node.Name, stamp);
        frame.Work = node;

        // Published before the request: the work item may start as soon as admission is granted.
        node.Frame = frame;
        if (_gate.Request(frame))
        {
            frame.Granted();
        }
    }

    internal TResult RunAdmitted<TArgs, TResult>(Frame frame, Operation<TArgs, TResult> operation, TArgs args)
    {
        try
        {
            using var boundary = Enter(isCallback: false);
            return operation.Invoke(new SimContext(frame), args);
        }
        finally
        {
            // Claims are released before any observer code runs.
            _gate.Release(frame);
            foreach (var subscription in frame.Notify)
            {
                subscription.Dispatch();
            }

            Return(frame);
        }
    }

    /// <summary>
    /// The commit boundary of observed changes: retention capacity of every matching subscription is
    /// reserved first (the only step that can fail), then the commit gets its id and is appended.
    /// A bulk pass delivers many immediate writes at once; each written key is still a commit of its own.
    /// </summary>
    internal long Deliver(Frame frame, bool commitPerKey = false)
    {
        var matched = frame.Matched;
        matched.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        var records = CollectionsMarshal.AsSpan(frame.Pending);
        var locked = 0;
        try
        {
            frame.Notify.EnsureCapacity(frame.Notify.Count + matched.Count);
            foreach (var subscription in matched)
            {
                Monitor.Enter(subscription.Gate);
                locked++;
                // An upper bound: unused capacity is simply filled by later commits.
                subscription.Reserve(records.Length);
            }

            var commits = 1;
            for (var i = 1; commitPerKey && i < records.Length; i++)
            {
                commits += records[i].Key != records[i - 1].Key ? 1 : 0;
            }

            var commit = Interlocked.Add(ref _commits, commits) - commits + 1;
            var previous = records.Length > 0 ? records[0].Key : 0;
            foreach (ref var record in records)
            {
                if (commitPerKey && record.Key != previous)
                {
                    commit++;
                    previous = record.Key;
                }

                record = record.Committed(commit);
            }

            foreach (var subscription in matched)
            {
                foreach (ref readonly var record in records)
                {
                    if (!subscription.Filter.Matches(in record))
                    {
                        continue;
                    }

                    subscription.Append(in record);
                    if (subscription.HasCallback && !frame.Notify.Contains(subscription))
                    {
                        frame.Notify.Add(subscription);
                    }
                }
            }

            return commit;
        }
        finally
        {
            for (var i = 0; i < locked; i++)
            {
                Monitor.Exit(matched[i].Gate);
            }
        }
    }

    internal void PublishOutcome(Frame frame, MutationKind kind, string? reason)
    {
        if (_outcomeObservers.Length == 0)
        {
            return;
        }

        var record = new MutationRecord(frame, kind, null, 0, default, 0, reason);
        foreach (var subscription in _outcomeObservers)
        {
            if (!subscription.Filter.Matches(in record))
            {
                continue;
            }

            lock (subscription.Gate)
            {
                subscription.Reserve(1);
                subscription.Append(in record);
            }

            if (subscription.HasCallback && !frame.Notify.Contains(subscription))
            {
                frame.Notify.Add(subscription);
            }
        }
    }

    /// <summary>The commit boundary of entity metadata. Exclusive access only.</summary>
    internal void PublishEntities()
    {
        // Bound first: a reader that sees the new count sees a bound that covers it.
        Volatile.Write(ref _committedKeyBound, Entities.KeyBound);
        Volatile.Write(ref _committedCount, Entities.Count);
    }

    private TStore Register<TStore>(string name, Func<int, TStore> create)
        where TStore : Store
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        TStore? store = null;
        Quiescent(() =>
        {
            if (_stores.Any(s => s.Name == name))
            {
                throw new SimulationException("store.duplicate", $"A store named '{name}' exists.");
            }

            store = create(_stores.Count);
            _stores.Add(store);
            if (store.HasMembership)
            {
                ComponentStores = [.. ComponentStores, store];
            }

            Wire();
        });
        return store!;
    }

    /// <summary>Rebuilds the observer arrays. Exclusive access only, so writers see them change between executions.</summary>
    private void Wire()
    {
        foreach (var store in _stores)
        {
            store.Observers = [.. _subscriptions.Where(s => s.Filter.Observes(store))];
            store.ObservedFields = [.. store.Leaves.Select(field => store.Observers.Any(s => s.Filter.SelectedFields?.Contains(field) ?? true))];
        }

        LifecycleObservers = [.. _subscriptions.Where(s => s.Filter.WantsLifecycle)];
        _outcomeObservers = [.. _subscriptions.Where(s => s.Filter.Outcomes)];
    }

    private void ThrowIfInside()
    {
        if (InnermostBoundary() is not null)
        {
            throw new SimulationException("operation.reentrant", "Operations and observers cannot schedule or administer the world. Compose with Invoke, or follow up after the boundary.");
        }
    }

    /// <summary>Whether this thread's innermost boundary of this world is a callback; null outside this world.</summary>
    private bool? InnermostBoundary()
    {
        if (_boundaries is { } boundaries)
        {
            foreach (var (world, isCallback) in boundaries)
            {
                if (world == this)
                {
                    return isCallback;
                }
            }
        }

        return null;
    }

    private Boundary Enter(bool isCallback)
    {
        var boundaries = _boundaries ??= new();
        boundaries.Push((this, isCallback));
        return new Boundary(boundaries);
    }

    private Frame Rent()
    {
        lock (_frames)
        {
            return _frames.TryPop(out var frame) ? frame : new Frame(this);
        }
    }

    private void Return(Frame frame)
    {
        frame.Reset();
        lock (_frames)
        {
            _frames.Push(frame);
        }
    }

    /// <summary>Leaves the boundary on the thread that entered it, also when caller code throws.</summary>
    private readonly ref struct Boundary(Stack<(SimulationWorld, bool)> boundaries)
    {
        public void Dispose() => boundaries.Pop();
    }
}
