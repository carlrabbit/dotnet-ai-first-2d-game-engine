using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>
/// Transient storage an execution holds until it ends: output others may see only if it succeeds, or output
/// it took and must give back. Told once per hand-off, on the executing thread, while the execution's claims
/// are still held, and must not throw.
/// </summary>
internal interface IExecutionHandoff
{
    void Settle(long ticket, bool succeeded);
}

/// <summary>Per execution state, pooled by the world so that sustained execution reuses its buffers.</summary>
internal sealed class Frame(SimulationWorld world) : IAdmissionTicket, IDisposable
{
    private readonly ManualResetEventSlim _granted = new(false);
    private readonly List<Journal> _touched = [];
    private readonly List<(bool Created, EntityId Id)> _lifecycle = [];
    private readonly HashSet<EntityId> _createdHere = [];
    private readonly List<CommitParticipant> _collected = [];
    private readonly List<(IExecutionHandoff Target, long Ticket)> _handoffs = [];
    private EntityId _lastCreated;
    private Journal?[] _journals = [];
    private string? _nestedRejection;
    private bool _poisoned;

    public SimulationWorld World { get; } = world;

    /// <summary>Set to drop this frame with its journals instead of pooling it.</summary>
    public bool Discard { get; set; }

    public AccessSet Access { get; private set; } = AccessSet.None;

    public ExecutionStamp Stamp { get; private set; }

    public string Origin { get; private set; } = string.Empty;

    public bool InAtomic { get; private set; }

    /// <summary>The request this execution was dispatched for; default otherwise.</summary>
    public RequestHandle Request { get; set; }

    /// <summary>Carries the handle of a schedule that formed its own commit out of the scope.</summary>
    public RequestHandle LastScheduled { get; set; }

    /// <summary>Set for batch execution: admission queues this instead of signalling a waiting thread.</summary>
    public IThreadPoolWorkItem? Work { get; set; }

    public List<MutationRecord> Pending { get; } = [];

    public List<MutationSubscription> Matched { get; } = [];

    public List<MutationSubscription> Notify { get; } = [];

    public void Begin(AccessSet access, string origin, ExecutionStamp stamp)
    {
        Access = access;
        Origin = origin;
        Stamp = stamp;
    }

    /// <summary>Settles the storage when this execution has ended; see <see cref="IExecutionHandoff"/>.</summary>
    public void HandOff(IExecutionHandoff target, long ticket) => _handoffs.Add((target, ticket));

    public void SettleHandoffs(bool succeeded)
    {
        foreach (var (target, ticket) in _handoffs)
        {
            target.Settle(ticket, succeeded);
        }

        _handoffs.Clear();
    }

    public void Granted()
    {
        if (Work is { } work)
        {
            ThreadPool.UnsafeQueueUserWorkItem(work, preferLocal: false);
        }
        else
        {
            _granted.Set();
        }
    }

    public void WaitForGrant()
    {
        _granted.Wait();
        _granted.Reset();
    }

    public void Dispose() => _granted.Dispose();

    /// <summary>A scope that saw a failed access must not be committable, even if the body catches the exception.</summary>
    public void Poison() => _poisoned |= InAtomic;

    public SimulationException Fail(string code, string message)
    {
        Poison();
        return new SimulationException(code, message);
    }

    /// <summary>
    /// Resolves a dense address. The layout is replaceable code: whatever it throws, and any index outside
    /// its own cells, is a failed access.
    /// </summary>
    public int Resolve<TAddress, T>(DenseStore<TAddress, T> store, TAddress address)
        where TAddress : unmanaged
        where T : unmanaged
    {
        var resolved = false;
        try
        {
            var index = store.Layout.IndexOf(address);
            if ((uint)index >= (uint)store.ValueCount)
            {
                throw new SimulationException("address.invalid", $"{address} resolved to cell {index}, outside '{store.Name}'.");
            }

            resolved = true;
            return index;
        }
        finally
        {
            if (!resolved)
            {
                Poison();
            }
        }
    }

    public SimulationException Missing(Store store, EntityId id) =>
        World.Entities.IsAlive(id)
            ? Fail("component.missing", $"{id} has no '{store.Name}'.")
            : Fail("entity.stale", $"{id} is not alive.");

    public StoreAccess Claimed(Store store, bool write)
    {
        if (store is null)
        {
            Poison();
            throw new ArgumentNullException(nameof(store));
        }

        if (!ReferenceEquals(store.World, World))
        {
            throw Fail("world.mismatch", $"Store '{store.Name}' belongs to another world.");
        }

        if (Access.IsExclusive)
        {
            return store.Unrestricted;
        }

        var access = Access.Find(store);
        if (access is null || (write ? access.Written : access.Readable).Length == 0)
        {
            throw Fail("access.undeclared", $"'{Origin}' did not declare {(write ? "write" : "read")} access to '{store.Name}'.");
        }

        if (write && store.IsIndexed && !CoversAll(access.Written))
        {
            throw Fail("access.undeclared", $"'{Origin}' writes indexed store '{store.Name}' and must claim all of it.");
        }

        if (write)
        {
            foreach (var participant in store.Participants)
            {
                foreach (var input in participant.Inputs)
                {
                    if (Access.Find(input) is not { } other || !CoversAll(other.Readable))
                    {
                        throw Fail("access.undeclared", $"'{Origin}' writes '{store.Name}' and must claim all of '{input.Name}' as well.");
                    }
                }
            }
        }

        return access;
    }

    public SpatialReader Spatial(ComponentStore<SpatialBody> store)
    {
        var access = Claimed(store, false);
        if (store.Index is not SpatialIndex index)
        {
            throw Fail("spatial.unindexed", $"'{store.Name}' was not registered as a spatial store.");
        }

        // A query may inspect any body, so the claim must cover every key.
        if (!CoversAll(access.Readable))
        {
            throw Fail("access.undeclared", $"'{Origin}' queries '{store.Name}' and must claim all of it.");
        }

        return new SpatialReader(this, store, index);
    }

    /// <summary>The journal of a store this scope has touched, if any.</summary>
    public Journal<T>? ActiveJournal<T>(Store<T> store)
        where T : unmanaged =>
        InAtomic && store.Id < _journals.Length && _journals[store.Id] is { Active: true } journal ? (Journal<T>)journal : null;

    /// <summary>Whether this scope holds uncommitted changes of any of these stores.</summary>
    public bool HasStaged(Store[] stores)
    {
        if (InAtomic)
        {
            foreach (var store in stores)
            {
                if (store.Id < _journals.Length && _journals[store.Id] is { Active: true, Count: > 0 })
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The journal of an input store, if this scope touched it.</summary>
    public Journal? Touched(Store store) =>
        store.Id < _journals.Length && _journals[store.Id] is { Active: true } journal ? journal : null;

    /// <summary>The value of a key as of the start of the scope.</summary>
    public bool TryBefore<T>(Store<T> store, int key, out EntityId owner, out T value)
        where T : unmanaged
    {
        if (ActiveJournal(store) is { } journal && journal.TryBefore(key, out var present, out owner, out value))
        {
            return present;
        }

        var slot = store.SlotOf(key);
        (owner, value) = slot < 0 ? default : (store.OwnerAt(slot), store.ValueRef(slot));
        return slot >= 0;
    }

    /// <summary>The journal of a store this scope has touched, of whatever kind.</summary>
    public Journal? ActiveJournalOf(Store store) =>
        InAtomic && store.Id < _journals.Length && _journals[store.Id] is { Active: true } journal ? journal : null;

    public RelationshipJournal<TSource, TTarget, TValue> RelationshipJournalFor<TSource, TTarget, TValue>(
        RelationshipStore<TSource, TTarget, TValue> store)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget>
        where TValue : unmanaged
    {
        if (store.Id >= _journals.Length)
        {
            Array.Resize(ref _journals, store.Id + 8);
        }

        var journal = (RelationshipJournal<TSource, TTarget, TValue>)(_journals[store.Id] ??= store.CreateJournal());
        Activate(journal);
        return journal;
    }

    // Claims are merged, so full coverage is exactly one range.
    private static bool CoversAll(KeyRange[] ranges) => ranges.Length == 1 && ranges[0] == KeyRange.All;

    public void CheckKey(Store store, KeyRange[] ranges, int key, string mode)
    {
        if (!StoreAccess.Contains(ranges, key))
        {
            throw Fail("access.undeclared", $"'{Origin}' did not declare {mode} access to '{store.Name}' key {key}.");
        }
    }

    /// <summary>The buffer of an immediate bulk pass. Not part of any atomic scope.</summary>
    public Journal<T> ChunkFor<T>(Store<T> store)
        where T : unmanaged
    {
        var journal = Pooled(store);
        journal.BeginDeferred();
        Pending.Clear();
        return journal;
    }

    public Journal<T> JournalFor<T>(Store<T> store)
        where T : unmanaged
    {
        var journal = Pooled(store);
        Activate(journal);
        return journal;
    }

    private Journal<T> Pooled<T>(Store<T> store)
        where T : unmanaged
    {
        if (store.Id >= _journals.Length)
        {
            Array.Resize(ref _journals, store.Id + 8);
        }

        return (Journal<T>)(_journals[store.Id] ??= store.CreateJournal());
    }

    public SequenceJournal<T> SequenceJournalFor<T>(SequenceStore<T> store)
        where T : unmanaged
    {
        if (store.Id >= _journals.Length)
        {
            Array.Resize(ref _journals, store.Id + 8);
        }

        var journal = (SequenceJournal<T>)(_journals[store.Id] ??= store.CreateJournal());
        Activate(journal);
        return journal;
    }

    public RequestJournal<TArgs> RequestJournalFor<TArgs>(RequestQueue<TArgs> queue)
        where TArgs : unmanaged
    {
        if (queue.Id >= _journals.Length)
        {
            Array.Resize(ref _journals, queue.Id + 8);
        }

        var journal = (RequestJournal<TArgs>)(_journals[queue.Id] ??= queue.CreateJournal());
        Activate(journal);
        return journal;
    }

    public EntityId CreateEntity()
    {
        RequireExclusive("create an entity");
        if (!InAtomic)
        {
            Atomic(this, static (_, frame) =>
            {
                frame._lastCreated = frame.CreateEntity();
                return Decision.Commit;
            });
            return _lastCreated;
        }

        _lifecycle.EnsureCapacity(_lifecycle.Count + 1);
        var id = World.Entities.Create();
        _lifecycle.Add((true, id));
        _createdHere.Add(id);
        return id;
    }

    private bool _removing;

    /// <summary>
    /// An id that never names a live entity and differs from every other, for a saved reference to something
    /// that no longer exists. No removal hook runs. Inside the atomic scope of a load.
    /// </summary>
    public EntityId CreateRetired()
    {
        var id = CreateEntity();
        _lifecycle.EnsureCapacity(_lifecycle.Count + 1);
        World.Entities.Destroy(id.Index);
        _lifecycle.Add((false, id));
        return id;
    }

    public bool DestroyEntity(EntityId id)
    {
        RequireExclusive("destroy an entity");
        if (!World.Entities.IsAlive(id))
        {
            return false;
        }

        if (!InAtomic)
        {
            Atomic((this, id), static (_, s) =>
            {
                s.Item1.DestroyEntity(s.id);
                return Decision.Commit;
            });
            return true;
        }

        if (_removing)
        {
            throw Fail("entity.reentrant", $"'{Origin}' destroys an entity while another is being removed.");
        }

        _removing = true;
        try
        {
            foreach (var removal in World.Removals)
            {
                removal(new SimContext(this), id);
            }
        }
        catch
        {
            // A half ended association must not commit, whatever the caller does with the exception.
            _poisoned = true;
            throw;
        }
        finally
        {
            _removing = false;
        }

        foreach (var store in World.EntityStores)
        {
            store.RemoveFor(this, id);
        }

        _lifecycle.EnsureCapacity(_lifecycle.Count + 1);
        World.Entities.Destroy(id.Index);
        _lifecycle.Add((false, id));
        return true;
    }

    public WriteStatus Add<T>(ComponentStore<T> store, StoreAccess access, EntityId id, in T value)
        where T : unmanaged
    {
        CheckStructure(store, access);
        if (!World.Entities.IsAlive(id))
        {
            throw Fail("entity.stale", $"{id} is not alive.");
        }

        if (store.SlotOf(id.Index) >= 0)
        {
            throw Fail("component.exists", $"{id} already has '{store.Name}'.");
        }

        if (!InAtomic)
        {
            return Immediate(Atomic((this, store, access, id, value), static (_, s) =>
            {
                s.Item1.Add(s.store, s.access, s.id, in s.value);
                return Decision.Commit;
            }));
        }

        store.Reserve(id.Index);
        JournalFor<T>(store).Touch(id.Index);
        store.InsertRaw(id.Index, id, in value);
        return WriteStatus.Staged;
    }

    public WriteStatus Remove<T>(ComponentStore<T> store, StoreAccess access, EntityId id)
        where T : unmanaged
    {
        CheckStructure(store, access);
        if (store.SlotOf(id) < 0)
        {
            return World.Entities.IsAlive(id) ? WriteStatus.NoChange : throw Fail("entity.stale", $"{id} is not alive.");
        }

        if (!InAtomic)
        {
            return Immediate(Atomic((this, store, access, id), static (_, s) =>
            {
                s.Item1.Remove(s.store, s.access, s.id);
                return Decision.Commit;
            }));
        }

        JournalFor<T>(store).Touch(id.Index);
        store.RemoveRaw(id.Index);
        return WriteStatus.Staged;
    }

    public CommitResult Atomic<TArgs>(TArgs args, AtomicBody<TArgs> body)
    {
        if (InAtomic)
        {
            var nested = false;
            try
            {
                var inner = body(new SimContext(this), args);
                nested = true;
                if (inner.RejectionReason is { } refused)
                {
                    _nestedRejection ??= refused;
                    return new CommitResult(CommitStatus.Rejected, 0, refused);
                }

                return new CommitResult(CommitStatus.Staged, 0, null);
            }
            finally
            {
                _poisoned |= !nested;
            }
        }

        InAtomic = true;
        var settled = false;
        try
        {
            var decision = body(new SimContext(this), args);
            var reason = decision.RejectionReason ?? _nestedRejection ?? (_poisoned ? "scope.aborted: a step inside the scope failed" : null);
            var result = reason is null ? Commit() : new CommitResult(CommitStatus.Rejected, 0, reason);
            if (result.Status != CommitStatus.Committed)
            {
                if (result.Status == CommitStatus.Rejected)
                {
                    Rollback();
                }

                Settle();
                settled = true;
                World.PublishOutcome(this, result.Status == CommitStatus.Rejected ? MutationKind.Rejected : MutationKind.NoChange, result.Reason);
            }

            return result;
        }
        catch (Exception exception) when (!settled)
        {
            Rollback();
            Settle();
            settled = true;
            World.PublishOutcome(this, MutationKind.Aborted, exception.Message);
            throw;
        }
        finally
        {
            if (!settled)
            {
                Settle();
            }
        }
    }

    /// <summary>Selects the store's subscriptions that can want this address; false when none can.</summary>
    public bool Match(Store store, int key, EntityId subject)
    {
        Matched.Clear();
        foreach (var observer in store.Observers)
        {
            if (observer.Filter.MaySelect(this, key, subject))
            {
                Matched.Add(observer);
            }
        }

        return Matched.Count != 0;
    }

    public void MatchAll(MutationSubscription[] observers)
    {
        Matched.Clear();
        foreach (var observer in observers)
        {
            Matched.Add(observer);
        }
    }

    /// <summary>Returns the frame to a reusable state.</summary>
    public void Reset()
    {
        Pending.Clear();
        Matched.Clear();
        Notify.Clear();
        Access = AccessSet.None;
        Work = null;
        Origin = string.Empty;
        Request = default;
        LastScheduled = default;
    }

    private static WriteStatus Immediate(CommitResult result) =>
        result.Status == CommitStatus.Committed ? WriteStatus.Committed : WriteStatus.Rejected;

    public void CheckStructure(Store store, StoreAccess access)
    {
        if (!access.Structure)
        {
            throw Fail("access.structure", $"'{Origin}' did not declare structure access to '{store.Name}'.");
        }
    }

    private void RequireExclusive(string what)
    {
        if (!Access.IsExclusive)
        {
            throw Fail("access.exclusive", $"'{Origin}' needs exclusive access to {what}.");
        }
    }

    private void Activate(Journal journal)
    {
        if (!journal.Active)
        {
            _touched.Add(journal);
            journal.Active = true;
        }
    }

    /// <summary>
    /// Everything that can fail (validation, evidence, capacity) happens before delivery seals the commit.
    /// What follows only increments revisions.
    /// </summary>
    private CommitResult Commit()
    {
        Pending.Clear();
        var changes = 0;
        var lifecycle = CollectionsMarshal.AsSpan(_lifecycle);
        var observedLifecycle = World.LifecycleObservers.Length != 0;
        foreach (var (created, id) in lifecycle)
        {
            if (created && World.Entities.IsAlive(id))
            {
                changes++;
                if (observedLifecycle)
                {
                    Pending.Add(new MutationRecord(this, MutationKind.EntityCreated, null, id.Index, id, id.Generation));
                }
            }
        }

        foreach (var journal in _touched)
        {
            if (journal.Prepare(this, ref changes) is { } reason)
            {
                return new CommitResult(CommitStatus.Rejected, 0, reason);
            }
        }

        foreach (var (created, id) in lifecycle)
        {
            // An entity created and destroyed by the same scope never existed outside it.
            if (!created && !_createdHere.Contains(id))
            {
                changes++;
                if (observedLifecycle)
                {
                    Pending.Add(new MutationRecord(this, MutationKind.EntityDestroyed, null, id.Index, id, id.Generation));
                }
            }
        }

        if (changes == 0)
        {
            return new CommitResult(CommitStatus.NoChange, 0, null);
        }

        foreach (var participant in World.Participants)
        {
            foreach (var input in participant.Inputs)
            {
                if (Touched(input) is not null)
                {
                    participant.Collect(this);
                    _collected.Add(participant);
                    break;
                }
            }
        }

        Matched.Clear();
        foreach (var journal in _touched)
        {
            AddDistinct(journal.Store.Observers);
        }

        AddDistinct(World.LifecycleObservers);
        var commitId = World.Deliver(this);
        foreach (var journal in _touched)
        {
            journal.Publish();
        }

        foreach (var participant in _collected)
        {
            participant.Publish();
        }

        if (_lifecycle.Count != 0)
        {
            World.PublishEntities();
        }

        return new CommitResult(CommitStatus.Committed, commitId, null);
    }

    private void AddDistinct(MutationSubscription[] observers)
    {
        foreach (var observer in observers)
        {
            if (!Matched.Contains(observer))
            {
                Matched.Add(observer);
            }
        }
    }

    private void Rollback()
    {
        foreach (var journal in _touched)
        {
            journal.Rollback();
        }

        for (var i = _lifecycle.Count - 1; i >= 0; i--)
        {
            var (created, id) = _lifecycle[i];
            if (created)
            {
                World.Entities.UndoCreate(id.Index);
            }
            else
            {
                World.Entities.UndoDestroy(id);
            }
        }
    }

    private void Settle()
    {
        foreach (var journal in _touched)
        {
            journal.Clear();
            journal.Active = false;
        }

        _touched.Clear();
        _collected.Clear();
        _lifecycle.Clear();
        _createdHere.Clear();
        Pending.Clear();
        _nestedRejection = null;
        _poisoned = false;
        InAtomic = false;
    }
}
