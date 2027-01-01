using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>
/// Names one scheduled request of one queue. A slot's generation only grows, so the handle of a finished,
/// cancelled or rolled back request never names a later one. It is a value and can be stored in a component.
/// </summary>
public readonly record struct RequestHandle
{
    internal RequestHandle(int slot, uint generation, int world, int queue)
    {
        Slot = slot;
        Generation = generation;
        World = world;
        Queue = queue;
    }

    internal int Slot { get; }

    internal uint Generation { get; }

    internal int World { get; }

    internal int Queue { get; }

    /// <summary>True for <c>default</c>, which never names a request.</summary>
    public bool IsNone => Generation == 0;

    public override string ToString() => IsNone ? "request:none" : $"request:{Queue}/{Slot}.{Generation}";
}

/// <summary>The authoritative content of one scheduled request.</summary>
/// <param name="Due">The instant it becomes eligible.</param>
/// <param name="Order">Lower values are dispatched first among requests of one queue due together.</param>
/// <param name="Correlation">Becomes the correlation of the handler's execution.</param>
/// <param name="Args">The handler's arguments.</param>
public readonly record struct Request<TArgs>(SimulationInstant Due, int Order, long Correlation, TArgs Args)
    where TArgs : unmanaged;

/// <summary>A request as inspection sees it. Dispatched requests can no longer be cancelled or rescheduled.</summary>
public readonly record struct ScheduledRequest<TArgs>(RequestHandle Handle, Request<TArgs> Request, bool IsDispatched)
    where TArgs : unmanaged;

/// <summary>Sizes of a queue: live requests, slots ever used and reserved slots.</summary>
public readonly record struct RequestStorage(int Pending, int Slots, int Capacity);

/// <summary>What the coordinator needs of a queue that has no handler yet.</summary>
internal interface IRequestQueue
{
    string Name { get; }

    /// <summary>Earliest pending due instant.</summary>
    bool TryPeek(out long due);
}

/// <summary>
/// The pending requests of one kind: an authoritative store, claimed like any other. Records live in slots;
/// an indexed binary heap orders the pending ones by (due, wave, order, insertion). Finished requests leave
/// nothing behind, so memory follows the largest number that were live at once.
/// </summary>
public sealed partial class RequestQueue<TArgs> : Store<Request<TArgs>>, IRequestQueue
    where TArgs : unmanaged
{
    private const byte Free = 0;
    private const byte Pending = 1;
    private const byte Dispatched = 2;

    private readonly SimulationCoordinator _coordinator;
    private uint[] _generations = [];
    private byte[] _states = [];
    private int[] _waves = [];
    private long[] _sequences = [];
    private int[] _heapPositions = [];
    private int[] _heap = [];
    private int[] _free = [];
    private int _heapCount;
    private int _freeCount;
    private int _used;
    private long _nextSequence;

    internal RequestQueue(SimulationCoordinator coordinator, int id, string name)
        : base(coordinator.World, id, name)
    {
        _coordinator = coordinator;
        var access = AccessSet.Of(Access.Structure(this));
        ScheduleOperation = Operation.Define<Request<TArgs>, RequestHandle>("schedule", access, (context, request) =>
            context.Write(this).Schedule(request.Due, request.Args, request.Order, request.Correlation));
        CancelOperation = Operation.Define<RequestHandle, bool>("cancel", access, (context, handle) =>
            context.Write(this).Cancel(handle));
        RescheduleOperation = Operation.Define<(RequestHandle Handle, SimulationInstant Due, int? Order), bool>("reschedule", access, (context, change) =>
            context.Write(this).Reschedule(change.Handle, change.Due, change.Order));
        InspectOperation = Operation.Define<RequestHandle, (bool Found, ScheduledRequest<TArgs> Request)>("inspect", AccessSet.Of(Access.Read(this)), (context, handle) =>
            context.Read(this).TryGet(handle, out var request) ? (true, request) : (false, default));
    }

    internal Operation<Request<TArgs>, RequestHandle> ScheduleOperation { get; }

    internal Operation<RequestHandle, bool> CancelOperation { get; }

    internal Operation<(RequestHandle Handle, SimulationInstant Due, int? Order), bool> RescheduleOperation { get; }

    internal Operation<RequestHandle, (bool Found, ScheduledRequest<TArgs> Request)> InspectOperation { get; }

    internal SimulationCoordinator Coordinator => _coordinator;

    internal override bool HasMembership => false;

    internal override bool AllowsStructure => true;

    internal override bool AllowsKeyRanges => false;

    internal override int ValueCount => _used;

    internal int Count => _heapCount;

    internal RequestStorage Storage => new(_heapCount, _used, Values.Length);

    internal override bool IsOccupied(int slot) => _states[slot] != Free;

    internal override int SlotOf(int key) => key;

    internal override EntityId OwnerAt(int slot) => default;

    internal override uint GenerationAt(int key) => _generations[key];

    internal override RequestHandle HandleOf(int key, uint generation) => new(key, generation, World.Id, Id);

    internal override Journal CreateJournal() => new RequestJournal<TArgs>(this);

    internal bool IsPendingSlot(int slot) => _states[slot] == Pending;

    /// <summary>False for a handle that no longer names a live request; a foreign handle is a failed access.</summary>
    internal bool Locate(Frame frame, RequestHandle handle, out bool dispatched)
    {
        dispatched = false;
        if (handle.IsNone)
        {
            return false;
        }

        if (handle.World != World.Id || handle.Queue != Id)
        {
            throw frame.Fail("request.foreign", $"{handle} does not belong to '{Name}'.");
        }

        if (handle.Slot >= _used || _generations[handle.Slot] != handle.Generation || _states[handle.Slot] == Free)
        {
            return false;
        }

        dispatched = _states[handle.Slot] == Dispatched;
        return true;
    }

    internal ScheduledRequest<TArgs> At(int slot) => new(HandleOf(slot, _generations[slot]), Values[slot], _states[slot] == Dispatched);

    internal int CopyPending(Span<ScheduledRequest<TArgs>> destination)
    {
        var count = Math.Min(destination.Length, _heapCount);
        for (var i = 0; i < count; i++)
        {
            destination[i] = At(_heap[i]);
        }

        return count;
    }

    internal long NextSequence() => _nextSequence++;

    internal (int Wave, long Sequence) Position(int slot) => (_waves[slot], _sequences[slot]);

    /// <summary>The slot the next schedule will use, with all storage for it reserved. Changes no content.</summary>
    internal int ReserveSlot()
    {
        if (_freeCount > 0)
        {
            return _free[_freeCount - 1];
        }

        if (_used == Values.Length)
        {
            var size = Math.Max(16, checked(_used * 2));
            var (values, revisions, touched) = (Values, Revisions, Touched);
            var (generations, states, waves, sequences) = (_generations, _states, _waves, _sequences);
            var (positions, heap, free) = (_heapPositions, _heap, _free);
            Array.Resize(ref values, size);
            Array.Resize(ref revisions, size);
            Array.Resize(ref touched, size);
            Array.Resize(ref generations, size);
            Array.Resize(ref states, size);
            Array.Resize(ref waves, size);
            Array.Resize(ref sequences, size);
            Array.Resize(ref positions, size);
            Array.Resize(ref heap, size);
            Array.Resize(ref free, size);
            (Values, Revisions, Touched) = (values, revisions, touched);
            (_generations, _states, _waves, _sequences) = (generations, states, waves, sequences);
            (_heapPositions, _heap, _free) = (positions, heap, free);
            Grew();
        }

        return _used;
    }

    /// <summary>Takes the reserved slot. Its generation is consumed even if the scope is rolled back.</summary>
    internal RequestHandle Allocate(int slot)
    {
        if (slot == _used)
        {
            _used++;
        }
        else
        {
            _freeCount--;
        }

        _generations[slot]++;
        MarkChanged(slot);
        return HandleOf(slot, _generations[slot]);
    }

    /// <summary>Makes a free slot's content pending. Never allocates.</summary>
    internal void Insert(int slot, in Request<TArgs> request, int wave, long sequence)
    {
        Values[slot] = request;
        _waves[slot] = wave;
        _sequences[slot] = sequence;
        _states[slot] = Pending;
        _heapPositions[slot] = _heapCount;
        _heap[_heapCount++] = slot;
        SiftUp(_heapCount - 1);
    }

    /// <summary>Changes a pending request in place. Never allocates.</summary>
    internal void Move(int slot, in Request<TArgs> request, int wave, long sequence)
    {
        Values[slot] = request;
        _waves[slot] = wave;
        _sequences[slot] = sequence;
        SiftUp(_heapPositions[slot]);
        SiftDown(_heapPositions[slot]);
    }

    /// <summary>Takes a pending request out of the order. The slot stays reserved until <see cref="Release"/>.</summary>
    internal void Remove(int slot)
    {
        var position = _heapPositions[slot];
        var last = _heap[--_heapCount];
        if (position != _heapCount)
        {
            _heap[position] = last;
            _heapPositions[last] = position;
            SiftUp(position);
            SiftDown(_heapPositions[last]);
        }

        _states[slot] = Free;
    }

    /// <summary>Offers a free slot for reuse. A slot that used every generation is retired.</summary>
    internal void Release(int slot)
    {
        if (_states[slot] == Free && _generations[slot] != uint.MaxValue)
        {
            _free[_freeCount++] = slot;
        }
    }

    /// <summary>Earliest pending due instant.</summary>
    bool IRequestQueue.TryPeek(out long due) => TryPeek(out due);

    /// <summary>Earliest pending due instant. Raw and unadmitted: for the coordinator at its boundaries only.</summary>
    internal bool TryPeek(out long due)
    {
        due = _heapCount == 0 ? 0 : Values[_heap[0]].Due.Ticks;
        return _heapCount != 0;
    }

    /// <summary>Whether the earliest pending request belongs to the wave.</summary>
    internal bool HasMember(long now, int wave) =>
        _heapCount != 0 && Values[_heap[0]].Due.Ticks <= now && _waves[_heap[0]] <= wave;

    /// <summary>
    /// Dispatch boundary, at a coordinator boundary only: the earliest member of the wave stops being pending.
    /// </summary>
    internal bool TryDispatch(long now, int wave, out RequestHandle handle, out Request<TArgs> request)
    {
        if (!HasMember(now, wave))
        {
            (handle, request) = (default, default);
            return false;
        }

        var slot = _heap[0];
        Remove(slot);
        _states[slot] = Dispatched;
        (handle, request) = (HandleOf(slot, _generations[slot]), Values[slot]);
        return true;
    }

    /// <summary>Settlement of a dispatched request, at a coordinator boundary only.</summary>
    internal void Retire(int slot)
    {
        _states[slot] = Free;
        Revisions[slot]++;
        MarkChanged(slot);
        Release(slot);
    }

    /// <summary>Pending requests due at or before an instant; visits only those and their children.</summary>
    internal int CountDue(long now, int position = 0) =>
        position >= _heapCount || Values[_heap[position]].Due.Ticks > now
            ? 0
            : 1 + CountDue(now, (2 * position) + 1) + CountDue(now, (2 * position) + 2);

    private bool Before(int left, int right)
    {
        ref readonly var a = ref Values[left];
        ref readonly var b = ref Values[right];
        if (a.Due.Ticks != b.Due.Ticks)
        {
            return a.Due.Ticks < b.Due.Ticks;
        }

        if (_waves[left] != _waves[right])
        {
            return _waves[left] < _waves[right];
        }

        return a.Order != b.Order ? a.Order < b.Order : _sequences[left] < _sequences[right];
    }

    private void SiftUp(int position)
    {
        var slot = _heap[position];
        while (position > 0)
        {
            var parent = (position - 1) / 2;
            if (!Before(slot, _heap[parent]))
            {
                break;
            }

            _heap[position] = _heap[parent];
            _heapPositions[_heap[position]] = position;
            position = parent;
        }

        _heap[position] = slot;
        _heapPositions[slot] = position;
    }

    private void SiftDown(int position)
    {
        var slot = _heap[position];
        while (true)
        {
            var child = (2 * position) + 1;
            if (child >= _heapCount)
            {
                break;
            }

            if (child + 1 < _heapCount && Before(_heap[child + 1], _heap[child]))
            {
                child++;
            }

            if (!Before(_heap[child], slot))
            {
                break;
            }

            _heap[position] = _heap[child];
            _heapPositions[_heap[position]] = position;
            position = child;
        }

        _heap[position] = slot;
        _heapPositions[slot] = position;
    }
}

/// <summary>Undo state of one request queue inside an atomic scope, held under the queue's structure claim.</summary>
internal sealed class RequestJournal<TArgs>(RequestQueue<TArgs> queue) : Journal
    where TArgs : unmanaged
{
    private readonly List<Entry> _entries = [];

    public override Store Store => queue;

    /// <summary>Records the state before the first change of a slot in this scope.</summary>
    public void Touch(int slot)
    {
        if (queue.TouchedRef(slot) != 0)
        {
            return;
        }

        // A free slot may still be unused; it has no meaningful content either way.
        var pending = slot < queue.ValueCount && queue.IsPendingSlot(slot);
        var position = pending ? queue.Position(slot) : default;
        _entries.Add(new Entry(slot, pending, pending ? queue.ValueRef(slot) : default, position.Wave, position.Sequence));
        queue.TouchedRef(slot) = _entries.Count;
    }

    public override string? Prepare(Frame frame, ref int changes)
    {
        var observed = queue.Observers.Length != 0;
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            var present = queue.IsPendingSlot(entry.Slot);
            entry.Changed = entry.WasPending != present ||
                (present && !queue.Same(in entry.Before, in queue.ValueRef(entry.Slot)));
            if (!entry.Changed)
            {
                // A net no-op also keeps its place among requests that are due together.
                if (present)
                {
                    queue.Move(entry.Slot, in entry.Before, entry.Wave, entry.Sequence);
                }

                continue;
            }

            if (present && queue.Violation(in queue.ValueRef(entry.Slot)) is { } reason)
            {
                return $"{queue.Name}: {reason}";
            }

            changes++;
            if (!observed || !queue.Selected(frame, entry.Slot, default))
            {
                continue;
            }

            var kind = !entry.WasPending ? MutationKind.RequestScheduled
                : present ? MutationKind.RequestRescheduled
                : MutationKind.RequestCancelled;
            queue.Emit(frame.Pending, frame, kind, entry.Slot, default, queue.RevisionRef(entry.Slot) + 1, in entry.Before, in queue.ValueRef(entry.Slot));
        }

        return null;
    }

    public override void Publish()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            queue.MarkChanged(entry.Slot);
            if (entry.Changed)
            {
                queue.RevisionRef(entry.Slot)++;
            }
        }
    }

    public override void Rollback()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            // A slot touched but never taken is not pending.
            if (entry.Slot < queue.ValueCount && queue.IsPendingSlot(entry.Slot))
            {
                queue.Remove(entry.Slot);
            }
        }

        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            if (entry.WasPending)
            {
                queue.Insert(entry.Slot, in entry.Before, entry.Wave, entry.Sequence);
            }
        }
    }

    public override void Clear()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            queue.TouchedRef(entry.Slot) = 0;

            // Cancelled and rolled back slots become reusable only now, so a scope never replaces its own.
            if (entry.Slot < queue.ValueCount)
            {
                queue.Release(entry.Slot);
            }
        }

        _entries.Clear();
    }

    private struct Entry(int slot, bool wasPending, Request<TArgs> before, int wave, long sequence)
    {
        public readonly int Slot = slot;
        public readonly bool WasPending = wasPending;
        public readonly Request<TArgs> Before = before;
        public readonly int Wave = wave;
        public readonly long Sequence = sequence;
        public bool Changed;
    }
}

/// <summary>Read access to the live requests of a queue.</summary>
public readonly ref struct RequestReader<TArgs>
    where TArgs : unmanaged
{
    private readonly Frame _frame;
    private readonly RequestQueue<TArgs> _queue;

    internal RequestReader(Frame frame, RequestQueue<TArgs> queue)
    {
        _frame = frame;
        _queue = queue;
    }

    /// <summary>Pending requests, not counting dispatched ones.</summary>
    public int Count => _queue.Count;

    /// <summary>False once the request finished or was cancelled.</summary>
    public bool TryGet(RequestHandle handle, out ScheduledRequest<TArgs> request)
    {
        var found = _queue.Locate(_frame, handle, out _);
        request = found ? _queue.At(handle.Slot) : default;
        return found;
    }

    /// <summary>Copies pending requests in no particular order and returns how many were copied.</summary>
    public int CopyTo(Span<ScheduledRequest<TArgs>> destination) => _queue.CopyPending(destination);
}

/// <summary>
/// Scheduling access to a queue. Every change joins the surrounding atomic scope; outside one it is a commit
/// of its own.
/// </summary>
public readonly ref struct RequestWriter<TArgs>
    where TArgs : unmanaged
{
    private readonly Frame _frame;
    private readonly RequestQueue<TArgs> _queue;
    private readonly StoreAccess _access;

    internal RequestWriter(Frame frame, RequestQueue<TArgs> queue, StoreAccess access)
    {
        _frame = frame;
        _queue = queue;
        _access = access;
    }

    public int Count => _queue.Count;

    public bool TryGet(RequestHandle handle, out ScheduledRequest<TArgs> request)
    {
        var found = _queue.Locate(_frame, handle, out _);
        request = found ? _queue.At(handle.Slot) : default;
        return found;
    }

    public int CopyTo(Span<ScheduledRequest<TArgs>> destination) => _queue.CopyPending(destination);

    /// <summary>
    /// Adds a request due at <paramref name="due"/>, not before now. One due now runs in a later wave. Without
    /// <paramref name="correlation"/> it inherits this execution's. Returns <c>default</c> only when a queue
    /// invariant rejected a schedule that formed its own commit.
    /// </summary>
    public RequestHandle Schedule(SimulationInstant due, TArgs args, int order = 0, long? correlation = null)
    {
        _frame.CheckStructure(_queue, _access);
        CheckDue(due);
        var request = new Request<TArgs>(due, order, correlation ?? _frame.Stamp.Correlation, args);
        if (!_frame.InAtomic)
        {
            var result = _frame.Atomic((_queue, _access, request), static (context, s) =>
            {
                context.Frame.LastScheduled = context.Write(s._queue).Schedule(s.request.Due, s.request.Args, s.request.Order, s.request.Correlation);
                return Decision.Commit;
            });
            return result.Status == CommitStatus.Committed ? _frame.LastScheduled : default;
        }

        var slot = _queue.ReserveSlot();
        _frame.RequestJournalFor(_queue).Touch(slot);
        var handle = _queue.Allocate(slot);
        _queue.Insert(slot, in request, _queue.Coordinator.WaveFor(due), _queue.NextSequence());
        return handle;
    }

    /// <summary>Schedules relative to now.</summary>
    public RequestHandle ScheduleAfter(SimulationDuration delay, TArgs args, int order = 0, long? correlation = null) =>
        Schedule(_frame.Stamp.At + delay, args, order, correlation);

    /// <summary>False, without effect, when the request is no longer pending: finished, cancelled or dispatched.</summary>
    public bool Cancel(RequestHandle handle)
    {
        _frame.CheckStructure(_queue, _access);
        if (!_queue.Locate(_frame, handle, out var dispatched) || dispatched)
        {
            return false;
        }

        if (!_frame.InAtomic)
        {
            return _frame.Atomic((_queue, handle), static (context, s) =>
            {
                context.Write(s._queue).Cancel(s.handle);
                return Decision.Commit;
            }).Status == CommitStatus.Committed;
        }

        _frame.RequestJournalFor(_queue).Touch(handle.Slot);
        _queue.Remove(handle.Slot);
        return true;
    }

    /// <summary>
    /// Moves a pending request, which then ranks behind others already waiting with the same due instant and
    /// order. Rescheduling to what it already is changes nothing. False when it is no longer pending.
    /// </summary>
    public bool Reschedule(RequestHandle handle, SimulationInstant due, int? order = null)
    {
        _frame.CheckStructure(_queue, _access);
        CheckDue(due);
        if (!_queue.Locate(_frame, handle, out var dispatched) || dispatched)
        {
            return false;
        }

        if (!_frame.InAtomic)
        {
            var result = _frame.Atomic((_queue, handle, due, order), static (context, s) =>
            {
                context.Write(s._queue).Reschedule(s.handle, s.due, s.order);
                return Decision.Commit;
            });
            return result.Status != CommitStatus.Rejected;
        }

        var before = _queue.ValueRef(handle.Slot);
        var after = before with { Due = due, Order = order ?? before.Order };
        if (after.Due != before.Due || after.Order != before.Order)
        {
            _frame.RequestJournalFor(_queue).Touch(handle.Slot);
            _queue.Move(handle.Slot, in after, _queue.Coordinator.WaveFor(due), _queue.NextSequence());
        }

        return true;
    }

    private void CheckDue(SimulationInstant due)
    {
        if (due < _frame.Stamp.At)
        {
            throw _frame.Fail("time.past", $"'{_queue.Name}' cannot schedule at {due.Ticks}, before {_frame.Stamp.At.Ticks}.");
        }
    }
}
