using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>Ends state that refers to an entity being destroyed; see <see cref="SimulationWorld.BeforeEntityRemoval"/>.</summary>
public delegate void EntityRemoval(SimContext context, EntityId id);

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

    // Which clock authority the world has: decided once, by whichever comes first.
    private const int Undecided = 0;
    private const int Standalone = 1;
    private const int Coordinated = 2;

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
    private int _authority;

    // A committed setup stamped away from the origin is history a coordinator's clock would contradict.
    // Written and read under exclusive admission only.
    private bool _stampedHistory;

    public SimulationWorld()
    {
        Id = Interlocked.Increment(ref _worlds);
        Entities = new EntityTable(Id);
    }

    internal int Id { get; }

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

    /// <summary>Every registered store, in the order of registration.</summary>
    internal IReadOnlyList<Store> Stores => _stores;

    /// <summary>The persistence session of this world; while there is one, no store can be added.</summary>
    internal object? Persisted { get; set; }

    /// <summary>Writes made until the returned array is restored are observed by no one. For a load.</summary>
    internal MutationSubscription[] Silence()
    {
        MutationSubscription[] silenced = [];
        Quiescent(() =>
        {
            silenced = _subscriptions;
            _subscriptions = [];
            Wire();
        });
        return silenced;
    }

    internal void Resume(MutationSubscription[] silenced) => Quiescent(() =>
    {
        _subscriptions = [.. silenced, .. _subscriptions];
        Wire();
    });

    /// <summary>Stores that entity destruction can change.</summary>
    internal Store[] EntityStores { get; private set; } = [];

    internal CommitParticipant[] Participants { get; private set; } = [];

    internal EntityRemoval[] Removals { get; private set; } = [];

    /// <summary>
    /// Lets the owner of state that refers to entities without being attached to them end it with the entity, for
    /// the life of the world. <paramref name="removal"/> runs inside the destroying scope, before the entity's own
    /// memberships are removed, so what it writes commits or rolls back with the destruction. It runs under the
    /// exclusive access that destruction needs, may read and write any store, and must not create or destroy
    /// entities. It is asked about every destroyed entity and should cost little for one it holds nothing about.
    /// </summary>
    public void BeforeEntityRemoval(EntityRemoval removal)
    {
        ArgumentNullException.ThrowIfNull(removal);
        Quiescent(() => Removals = [.. Removals, removal]);
    }

    internal MutationSubscription[] LifecycleObservers { get; private set; } = [];

    public ComponentStore<T> RegisterComponent<T>(string name)
        where T : unmanaged => Register(name, id => new ComponentStore<T>(this, id, name));

    /// <summary>A store of one variable length sequence of values per entity.</summary>
    public SequenceStore<T> RegisterSequence<T>(string name)
        where T : unmanaged => Register(name, id => new SequenceStore<T>(this, id, name));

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

    /// <summary>Attaches derived state to the commit boundary of its input stores, for the life of the world.</summary>
    internal void Participate(CommitParticipant participant) => Quiescent(() =>
    {
        foreach (var input in participant.Inputs)
        {
            if (input.World != this || !input.HasMembership)
            {
                throw new SimulationException("world.mismatch", $"'{input.Name}' is not a component store of this world.");
            }
        }

        foreach (var input in participant.Inputs)
        {
            input.Participants = [.. input.Participants, participant];
        }

        Participants = [.. Participants, participant];
    });

    /// <summary>
    /// A store of sparse directed associations, at most one value per pair. An <see cref="EntityId"/> endpoint
    /// is <see cref="EndpointPolicy.Live"/> or <see cref="EndpointPolicy.Historical"/>, any other one
    /// <see cref="EndpointPolicy.Domain"/>.
    /// </summary>
    public RelationshipStore<TSource, TTarget, TValue> RegisterRelationship<TSource, TTarget, TValue>(
        string name, EndpointPolicy source, EndpointPolicy target)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
        where TValue : unmanaged =>
        Register(name, id => new RelationshipStore<TSource, TTarget, TValue>(this, id, name, source, target));

    /// <summary>
    /// Makes a coordinator the only clock authority of this world, for good. Configure it before gameplay:
    /// afterwards <see cref="Execute"/>, <see cref="Setup"/> and <see cref="Run"/> of the world are refused
    /// (<c>time.coordinated</c>) and the coordinator's counterparts run at its current instant. Refused
    /// (<c>time.started</c>) after gameplay, or after a setup committed at an instant other than zero.
    /// </summary>
    public SimulationCoordinator Coordinate()
    {
        Quiescent(() =>
        {
            if (_stampedHistory)
            {
                throw new SimulationException("time.started", "Setup already committed state at a caller supplied instant.");
            }

            var previous = Interlocked.CompareExchange(ref _authority, Coordinated, Undecided);
            if (previous != Undecided)
            {
                throw previous == Coordinated
                    ? new SimulationException("time.coordinated", "The world already has a coordinator.")
                    : new SimulationException("time.started", "Gameplay already ran with caller supplied stamps.");
            }
        });
        return new SimulationCoordinator(this);
    }

    /// <summary>
    /// Validated state construction, distinct from gameplay: exclusive, atomic, observable with origin
    /// <c>setup</c>. A store invariant violation rejects the whole arrangement and throws.
    /// </summary>
    public TResult Setup<TResult>(SetupBody<TResult> body, ExecutionStamp stamp = default) => Setup(body, stamp, coordinated: false);

    internal TResult Setup<TResult>(SetupBody<TResult> body, ExecutionStamp stamp, bool coordinated)
    {
        ArgumentNullException.ThrowIfNull(body);
        var result = default(TResult);
        var operation = Operation.Define<SetupBody<TResult>, CommitResult>(SetupOrigin, AccessSet.Exclusive, (context, build) =>
        {
            var outcome = context.Atomic(build, (inner, construct) =>
            {
                result = construct(inner);
                return Decision.Commit;
            });

            // Still admitted, so Coordinate cannot slip in between the commit and this record of it.
            _stampedHistory |= outcome.IsCommitted && context.Now != SimulationInstant.Zero;
            return outcome;
        });
        ThrowIfInside();
        var frame = Admit(operation.Access, operation.Name, stamp);

        // Checked under exclusive admission, which Coordinate also takes.
        if (!coordinated && Volatile.Read(ref _authority) == Coordinated)
        {
            _gate.Release(frame);
            Return(frame);
            throw CoordinatedOnly();
        }

        var commit = RunAdmitted(frame, operation, body);
        return commit.Status == CommitStatus.Rejected
            ? throw new SimulationException("setup.rejected", commit.Reason!)
            : result!;
    }

    /// <summary>Runs one operation on the calling thread once it is compatible with everything admitted.</summary>
    public TResult Execute<TArgs, TResult>(Operation<TArgs, TResult> operation, TArgs args, ExecutionStamp stamp = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ThrowIfInside();
        ClaimStandalone();
        return ExecuteAt(operation, args, stamp);
    }

    internal TResult ExecuteAt<TArgs, TResult>(Operation<TArgs, TResult> operation, TArgs args, ExecutionStamp stamp)
    {
        CheckWorld(operation.Access);
        return RunAdmitted(Admit(operation.Access, operation.Name, stamp), operation, args);
    }

    /// <summary>Runs a batch and returns when every node has completed or been skipped.</summary>
    public BatchResult Run(ExecutionBatch batch, ExecutionStamp stamp = default, ExecutionMode mode = ExecutionMode.Parallel)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ThrowIfInside();
        ClaimStandalone();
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

    /// <summary>Requests admission for queued work, which is put on the thread pool when granted.</summary>
    internal void Enqueue(IAdmittedWork work, ExecutionStamp stamp)
    {
        var frame = Rent();
        frame.Begin(work.Access, work.Name, stamp);
        frame.Work = work;

        // Published before the request: the work item may start as soon as admission is granted.
        work.Frame = frame;
        if (_gate.Request(frame))
        {
            frame.Granted();
        }
    }

    internal TResult RunAdmitted<TArgs, TResult>(Frame frame, Operation<TArgs, TResult> operation, TArgs args)
    {
        var succeeded = false;
        try
        {
            using var boundary = Enter(isCallback: false);
            var result = operation.Invoke(new SimContext(frame), args);
            succeeded = !Refused(ref result);
            return result;
        }
        finally
        {
            frame.SettleHandoffs(succeeded);
            Complete(frame);
        }
    }

    /// <summary>A request handler: the same boundary, plus the outcome of the request as evidence.</summary>
    internal CommitResult RunRequest<TArgs>(Frame frame, Operation<TArgs, CommitResult> operation, TArgs args, Store queue, RequestHandle request)
    {
        var succeeded = false;
        try
        {
            using var boundary = Enter(isCallback: false);
            frame.Request = request;
            CommitResult result;
            try
            {
                result = operation.Invoke(new SimContext(frame), args);
            }
            catch (Exception exception)
            {
                PublishRequestOutcome(frame, MutationKind.RequestFaulted, queue, request, 0, exception.Message);
                throw;
            }

            var rejected = result.Status == CommitStatus.Rejected;
            PublishRequestOutcome(
                frame,
                rejected ? MutationKind.RequestRejected : MutationKind.RequestCompleted,
                queue,
                request,
                result.CommitId,
                result.Reason);
            succeeded = !rejected;
            return result;
        }
        finally
        {
            frame.SettleHandoffs(succeeded);
            Complete(frame);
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

    private void PublishRequestOutcome(Frame frame, MutationKind kind, Store queue, RequestHandle request, long commitId, string? reason)
    {
        if (queue.Observers.Length == 0)
        {
            return;
        }

        var record = new MutationRecord(frame, kind, queue, request.Slot, default, 0, reason).Committed(commitId);
        foreach (var subscription in queue.Observers)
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

    internal TStore Register<TStore>(string name, Func<int, TStore> create)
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

            if (Persisted is not null)
            {
                throw new SimulationException("store.attached", $"'{name}' cannot be added while the world is persisted.");
            }

            store = create(_stores.Count);
            _stores.Add(store);
            if (store.FollowsEntities)
            {
                EntityStores = [.. EntityStores, store];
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

    internal void ThrowIfInside()
    {
        if (InnermostBoundary() is not null)
        {
            throw new SimulationException("operation.reentrant", "Operations and observers cannot schedule or administer the world. Compose with Invoke, or follow up after the boundary.");
        }
    }

    private static bool Refused<TResult>(ref TResult result) =>
        typeof(TResult) == typeof(CommitResult) && Unsafe.As<TResult, CommitResult>(ref result).Status == CommitStatus.Rejected;

    private static SimulationException CoordinatedOnly() =>
        new("time.coordinated", "A coordinator owns the clock of this world; execute through it.");

    private void ClaimStandalone()
    {
        if (Interlocked.CompareExchange(ref _authority, Standalone, Undecided) == Coordinated)
        {
            throw CoordinatedOnly();
        }
    }

    private void Complete(Frame frame)
    {
        // Claims are released before any observer code runs.
        _gate.Release(frame);
        foreach (var subscription in frame.Notify)
        {
            subscription.Dispatch();
        }

        Return(frame);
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
        // A load's undo record is as large as the state; its frame is not kept.
        if (frame.Discard)
        {
            frame.Dispose();
            return;
        }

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
