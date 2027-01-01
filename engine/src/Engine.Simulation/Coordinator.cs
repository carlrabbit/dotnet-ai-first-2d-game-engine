namespace Engine.Simulation;

/// <summary>What one periodic occurrence receives.</summary>
/// <param name="Due">The phase anchored instant of this occurrence, which is also now.</param>
/// <param name="Interval">The declared interval.</param>
/// <param name="Elapsed">
/// The duration to integrate: the interval for a fixed step system; for an elapsed time system the time since
/// its last successful occurrence, or since its configured baseline.
/// </param>
public readonly record struct PeriodicTick(SimulationInstant Due, SimulationDuration Interval, SimulationDuration Elapsed);

/// <summary>
/// A source of due work: a periodic system or the handler of a request queue. Sources named in <c>after</c>
/// run first whenever both have work in the same wave.
/// </summary>
public abstract class WorkSource
{
    private protected WorkSource(SimulationCoordinator coordinator, string name, AccessSet access, int level)
    {
        Coordinator = coordinator;
        Name = name;
        Access = access;
        Level = level;
    }

    public string Name { get; }

    internal SimulationCoordinator Coordinator { get; }

    internal AccessSet Access { get; }

    /// <summary>Longest chain of predecessors: sources of one level never order each other.</summary>
    internal int Level { get; }

    /// <summary>Earliest instant this source has work, if any.</summary>
    internal abstract bool TryPeek(out long due);

    internal abstract int CountDue(long now);

    /// <summary>
    /// Offers the members of the wave, in their semantic order, to the group. Those that conflict with an
    /// earlier eligible item stay pending.
    /// </summary>
    internal abstract void Select(long now, int wave);

    internal abstract long CorrelationOf(int item);

    /// <summary>Runs one selected item; true when gameplay refused it.</summary>
    internal abstract bool Invoke(Frame frame, int item);

    /// <summary>Applies the outcome at a coordinator boundary, after the whole group finished.</summary>
    internal abstract void Settle(int item, long now, bool rejected, bool faulted);

    internal virtual RequestHandle HandleOf(int item) => default;

    /// <summary>Disposes of a failed occurrence on the host's acknowledgement.</summary>
    internal virtual void Acknowledge(RequestHandle request)
    {
    }
}

/// <summary>A periodic schedule. Due instants are <c>first + n * interval</c>, whatever happens to them.</summary>
public sealed class PeriodicSystem : WorkSource
{
    private readonly Operation<PeriodicTick, CommitResult> _operation;
    private readonly bool _elapsed;
    private bool _exhausted;
    private bool _held;

    internal PeriodicSystem(
        SimulationCoordinator coordinator,
        Operation<PeriodicTick, CommitResult> operation,
        SimulationDuration interval,
        SimulationInstant firstDue,
        SimulationInstant baseline,
        bool elapsed,
        int level)
        : base(coordinator, operation.Name, operation.Access, level)
    {
        _operation = operation;
        _elapsed = elapsed;
        Interval = interval;
        NextDue = firstDue;
        LastSuccess = baseline;
    }

    public SimulationDuration Interval { get; }

    /// <summary>The next occurrence. A faulted one stays here until it is acknowledged.</summary>
    public SimulationInstant NextDue { get; private set; }

    /// <summary>The last successful occurrence, or the configured baseline.</summary>
    public SimulationInstant LastSuccess { get; private set; }

    internal override bool TryPeek(out long due)
    {
        due = NextDue.Ticks;
        return !_exhausted && !_held;
    }

    internal bool IsExhausted => _exhausted;

    /// <summary>Continues a saved schedule.</summary>
    internal void Restore(SimulationInstant nextDue, SimulationInstant lastSuccess, bool exhausted)
    {
        NextDue = nextDue;
        LastSuccess = lastSuccess;
        _exhausted = exhausted;
    }

    /// <summary>
    /// A system that the save does not know first runs at its next regular instant after the loaded time, and
    /// counts elapsed time from the one before.
    /// </summary>
    internal void Join(SimulationInstant now)
    {
        if (NextDue > now)
        {
            return;
        }

        var passed = ((now.Ticks - NextDue.Ticks) / Interval.Microseconds) + 1;
        if (passed > (long.MaxValue - NextDue.Ticks) / Interval.Microseconds)
        {
            _exhausted = true;
            return;
        }

        NextDue += new SimulationDuration(passed * Interval.Microseconds);
        LastSuccess = new(NextDue.Ticks - Interval.Microseconds);
    }

    internal override int CountDue(long now) => TryPeek(out var due) && due <= now ? 1 : 0;

    internal override void Select(long now, int wave)
    {
        if (CountDue(now) != 0 && Coordinator.TryJoin(Access))
        {
            Coordinator.Add(this, 0);
        }
    }

    internal override long CorrelationOf(int item) => 0;

    internal override bool Invoke(Frame frame, int item)
    {
        var tick = new PeriodicTick(NextDue, Interval, _elapsed ? NextDue - LastSuccess : Interval);
        return Coordinator.World.RunAdmitted(frame, _operation, tick).Status == CommitStatus.Rejected;
    }

    internal override void Settle(int item, long now, bool rejected, bool faulted)
    {
        if (faulted)
        {
            _held = true;
            return;
        }

        if (!rejected)
        {
            LastSuccess = NextDue;
        }

        Advance();
    }

    internal override void Acknowledge(RequestHandle request)
    {
        _held = false;
        Advance();
    }

    private void Advance()
    {
        // An occurrence past the end of representable time can never become due.
        if (NextDue.Ticks > long.MaxValue - Interval.Microseconds)
        {
            _exhausted = true;
        }
        else
        {
            NextDue += Interval;
        }
    }
}

/// <summary>The handler bound to one request queue.</summary>
public sealed class RequestHandling<TArgs> : WorkSource
    where TArgs : unmanaged
{
    private readonly RequestQueue<TArgs> _queue;
    private readonly Operation<TArgs, CommitResult> _operation;
    private (RequestHandle Handle, Request<TArgs> Request)[] _selected = [];
    private int _count;

    internal RequestHandling(SimulationCoordinator coordinator, RequestQueue<TArgs> queue, Operation<TArgs, CommitResult> operation, int level)
        : base(coordinator, operation.Name, operation.Access, level)
    {
        _queue = queue;
        _operation = operation;
    }

    internal override bool TryPeek(out long due) => _queue.TryPeek(out due);

    internal override int CountDue(long now) => _queue.CountDue(now);

    internal override void Select(long now, int wave)
    {
        _count = 0;
        if (!_queue.HasMember(now, wave) || !Coordinator.TryJoin(Access))
        {
            return;
        }

        // A handler that conflicts with itself takes one request; the next waits for it to settle.
        var alone = Access.ConflictsWith(Access);
        do
        {
            // Capacity first: a request that left the heap is always recorded.
            if (_count == _selected.Length)
            {
                Array.Resize(ref _selected, Math.Max(16, _count * 2));
            }

            Coordinator.Reserve(1);
            if (!_queue.TryDispatch(now, wave, out var handle, out var request))
            {
                return;
            }

            _selected[_count] = (handle, request);
            Coordinator.Add(this, _count++);
        }
        while (!alone);
    }

    internal override long CorrelationOf(int item) => _selected[item].Request.Correlation;

    internal override RequestHandle HandleOf(int item) => _selected[item].Handle;

    internal override bool Invoke(Frame frame, int item)
    {
        ref readonly var selected = ref _selected[item];
        return Coordinator.World.RunRequest(frame, _operation, selected.Request.Args, _queue, selected.Handle).Status == CommitStatus.Rejected;
    }

    internal override void Settle(int item, long now, bool rejected, bool faulted) => _queue.Retire(_selected[item].Handle.Slot);
}

public enum AdvanceStatus
{
    /// <summary>The target was reached and nothing due at or before it remains.</summary>
    Reached,

    /// <summary>The work budget was used up at a group boundary; call again to continue.</summary>
    BudgetExhausted,

    /// <summary>One instant kept producing work for itself; nothing was dropped.</summary>
    SameInstantLimit,

    /// <summary>A handler threw; see <see cref="SimulationCoordinator.Fault"/>.</summary>
    Faulted,

    /// <summary>
    /// Persistence is copying the current instant, which must not change. The clock did not move; call again
    /// after the next call of the persistence session.
    /// </summary>
    Held,
}

/// <summary>The outcome of one advancement call.</summary>
/// <param name="Status">Why the call returned.</param>
/// <param name="Reached">The clock after the call.</param>
/// <param name="Dispatched">Occurrences and requests dispatched by this call.</param>
/// <param name="Rejected">Of those, how many gameplay refused.</param>
/// <param name="Faulted">Of those, how many threw.</param>
/// <param name="DueRemaining">Work due at <paramref name="Reached"/> that has not been dispatched.</param>
public readonly record struct AdvanceResult(AdvanceStatus Status, SimulationInstant Reached, int Dispatched, int Rejected, int Faulted, int DueRemaining);

/// <summary>One failed occurrence or request.</summary>
public readonly record struct FaultedWork(WorkSource Source, RequestHandle Request, Exception Error);

/// <summary>Why advancement is stopped.</summary>
public sealed class TemporalFault
{
    internal TemporalFault(SimulationInstant at, FaultedWork[] work)
    {
        At = at;
        Work = Array.AsReadOnly(work);
    }

    public SimulationInstant At { get; }

    public IReadOnlyList<FaultedWork> Work { get; }
}

/// <summary>
/// The only clock authority of a coordinated world. Time moves only inside <see cref="AdvanceTo"/>, from one
/// due instant to the next; there is no engine tick and no wall clock. The host pauses by not advancing.
/// <para>
/// At one instant work runs in waves, and a wave level by level of predecessors. A level is dispatched in
/// conflict free groups: in a fixed order (sources by registration, requests by order and insertion) an item
/// joins the group unless it conflicts with an earlier eligible one. So conflicting work runs in that order,
/// one group after another, independent work overlaps, and a fault leaves later conflicting work pending.
/// Work that becomes due now while a wave runs belongs to the next wave.
/// </para>
/// All host calls are serialized here and are refused from inside operations and observer callbacks.
/// </summary>
public sealed class SimulationCoordinator
{
    /// <summary>Items of one group that are admitted or queued at once; the rest follow in order.</summary>
    private static readonly int Window = Math.Max(16, Environment.ProcessorCount * 4);

    private readonly Lock _host = new();
    private readonly Lock _sync = new();
    private readonly ManualResetEventSlim _done = new(false);
    private readonly List<WorkSource> _sources = [];
    private readonly List<IRequestQueue> _unhandled = [];
    private readonly Slot[] _slots;

    // The access of every eligible source seen while selecting a group, whether it joined or not.
    private readonly List<AccessSet> _claimed = [];
    private Item[] _group = [];
    private int _groupCount;
    private int _next;
    private int _outstanding;
    private long _now;
    private int _wave;
    private int _level;
    private int _levels;
    private bool _waveDispatched;
    private int _waveLimit = 1_000;

    internal SimulationCoordinator(SimulationWorld world)
    {
        World = world;
        _slots = new Slot[Window];
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i] = new Slot(this);
        }
    }

    public SimulationWorld World { get; }

    /// <summary>The committed clock. It never moves backwards and only advancement moves it.</summary>
    public SimulationInstant Now => new(Volatile.Read(ref _now));

    /// <summary>
    /// Set by persistence while the rest of a consistent point does not fit into its buffers: the clock does not
    /// move and nothing that can write is admitted from the host.
    /// </summary>
    internal bool IsHeld { get; set; }

    /// <summary>Nothing is due at or before the current instant and no fault is waiting. Under the host lock.</summary>
    internal bool IsSettled => Fault is null && (!TryNextDue(out var next) || next > _now);

    internal IReadOnlyList<WorkSource> Sources => _sources;

    /// <summary>Runs a body under the host lock while nothing else is admitted.</summary>
    internal void Persist(Action body)
    {
        Boundary();
        lock (_host)
        {
            World.Quiescent(body);
        }
    }

    /// <summary>Sets the clock of a world that has not run, for a load.</summary>
    internal void RestoreClock(SimulationInstant now)
    {
        Boundary();
        lock (_host)
        {
            if (_now != 0)
            {
                throw new SimulationException("time.started", "Only a world that has not advanced takes a saved clock.");
            }

            Volatile.Write(ref _now, now.Ticks);
        }
    }

    private void Unheld()
    {
        if (IsHeld)
        {
            throw new SimulationException("time.held", "A save is copying this instant; nothing can be written until it has.");
        }
    }

    /// <summary>The unacknowledged fault, or null.</summary>
    public TemporalFault? Fault { get; private set; }

    /// <summary>
    /// How many consecutive waves one instant may run before advancement reports
    /// <see cref="AdvanceStatus.SameInstantLimit"/>. The count survives bounded calls; raising the limit or
    /// cancelling the work lets time continue.
    /// </summary>
    public int SameInstantWaveLimit
    {
        get => Volatile.Read(ref _waveLimit);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            Boundary();
            lock (_host)
            {
                _waveLimit = value;
            }
        }
    }

    /// <summary>Registers an authoritative queue of requests with arguments of one type.</summary>
    public RequestQueue<TArgs> RegisterRequests<TArgs>(string name)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            var queue = World.Register(name, id => new RequestQueue<TArgs>(this, id, name));
            _unhandled.Add(queue);
            return queue;
        }
    }

    /// <summary>
    /// Binds the operation that handles a queue's requests; once per queue. A rejected
    /// <see cref="CommitResult"/> consumes the request as refused gameplay, an exception faults advancement.
    /// </summary>
    public RequestHandling<TArgs> Handle<TArgs>(RequestQueue<TArgs> queue, Operation<TArgs, CommitResult> operation, params WorkSource[] after)
        where TArgs : unmanaged
    {
        ArgumentNullException.ThrowIfNull(operation);
        Boundary();
        lock (_host)
        {
            Owned(queue);
            World.CheckWorld(operation.Access);
            if (!_unhandled.Contains(queue))
            {
                throw new SimulationException("request.handled", $"Queue '{queue.Name}' already has a handler.");
            }

            var handling = new RequestHandling<TArgs>(this, queue, operation, LevelAfter(after));
            _unhandled.Remove(queue);
            Include(handling);
            return handling;
        }
    }

    /// <summary>A system that runs at every <c>firstDue + n * interval</c> with its interval as elapsed time.</summary>
    public PeriodicSystem AddFixedStep(
        Operation<PeriodicTick, CommitResult> operation,
        SimulationDuration interval,
        SimulationInstant firstDue,
        params WorkSource[] after) => AddPeriodic(operation, interval, firstDue, firstDue, elapsed: false, after);

    /// <summary>
    /// The same schedule for a system that integrates the time since its last successful occurrence, counted
    /// from <paramref name="baseline"/> at first. Every occurrence still runs; a longer interval is the
    /// author's choice and must respect what the system's effects depend on.
    /// </summary>
    public PeriodicSystem AddElapsed(
        Operation<PeriodicTick, CommitResult> operation,
        SimulationDuration interval,
        SimulationInstant firstDue,
        SimulationInstant baseline,
        params WorkSource[] after)
    {
        if (baseline > firstDue || baseline < SimulationInstant.Zero)
        {
            throw new SimulationException("time.baseline", "The baseline lies between the origin and the first occurrence.");
        }

        return AddPeriodic(operation, interval, firstDue, baseline, elapsed: true, after);
    }

    /// <summary><see cref="SimulationWorld.Setup{TResult}(SetupBody{TResult}, ExecutionStamp)"/> at the current instant.</summary>
    public TResult Setup<TResult>(SetupBody<TResult> body, long correlation = 0)
    {
        Boundary();
        lock (_host)
        {
            Unheld();
            return World.Setup(body, Stamp(correlation), coordinated: true);
        }
    }

    /// <summary>A host request: one operation at the current instant.</summary>
    public TResult Execute<TArgs, TResult>(Operation<TArgs, TResult> operation, TArgs args, long correlation = 0)
    {
        ArgumentNullException.ThrowIfNull(operation);
        Boundary();
        lock (_host)
        {
            if (operation.Access.CanWrite)
            {
                Unheld();
            }

            return World.ExecuteAt(operation, args, Stamp(correlation));
        }
    }

    /// <summary>A batch of host requests at the current instant.</summary>
    public BatchResult Run(ExecutionBatch batch, long correlation = 0, ExecutionMode mode = ExecutionMode.Parallel)
    {
        ArgumentNullException.ThrowIfNull(batch);
        Boundary();
        lock (_host)
        {
            Unheld();
            return batch.Run(World, Stamp(correlation), mode);
        }
    }

    /// <summary>Schedules from the host; see <see cref="RequestWriter{TArgs}.Schedule"/>.</summary>
    public RequestHandle Schedule<TArgs>(RequestQueue<TArgs> queue, SimulationInstant due, TArgs args, int order = 0, long correlation = 0)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            Unheld();
            Owned(queue);
            return World.ExecuteAt(queue.ScheduleOperation, new Request<TArgs>(due, order, correlation, args), Stamp(correlation));
        }
    }

    public bool Cancel<TArgs>(RequestQueue<TArgs> queue, RequestHandle handle, long correlation = 0)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            Unheld();
            Owned(queue);
            return World.ExecuteAt(queue.CancelOperation, handle, Stamp(correlation));
        }
    }

    public bool Reschedule<TArgs>(RequestQueue<TArgs> queue, RequestHandle handle, SimulationInstant due, int? order = null, long correlation = 0)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            Unheld();
            Owned(queue);
            return World.ExecuteAt(queue.RescheduleOperation, (handle, due, order), Stamp(correlation));
        }
    }

    public bool TryGet<TArgs>(RequestQueue<TArgs> queue, RequestHandle handle, out ScheduledRequest<TArgs> request)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            Owned(queue);
            (var found, request) = World.ExecuteAt(queue.InspectOperation, handle, Stamp(0));
            return found;
        }
    }

    /// <summary>Live and reserved sizes of a queue, between advancement calls.</summary>
    public RequestStorage Storage<TArgs>(RequestQueue<TArgs> queue)
        where TArgs : unmanaged
    {
        Boundary();
        lock (_host)
        {
            Owned(queue);
            return queue.Storage;
        }
    }

    public AdvanceResult AdvanceBy(SimulationDuration duration, int budget = int.MaxValue, ExecutionMode mode = ExecutionMode.Parallel)
    {
        Boundary();
        lock (_host)
        {
            return AdvanceTo(Now + duration, budget, mode);
        }
    }

    /// <summary>
    /// Runs everything due up to and including <paramref name="target"/>, visiting only instants that have
    /// work. <paramref name="budget"/> is checked between groups, which are never split, so a call can exceed
    /// it by less than one group and bounded calls behave like one unbounded call.
    /// </summary>
    public AdvanceResult AdvanceTo(SimulationInstant target, int budget = int.MaxValue, ExecutionMode mode = ExecutionMode.Parallel)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        Boundary();
        lock (_host)
        {
            if (target < Now)
            {
                throw new SimulationException("time.past", $"The clock is at {_now} and cannot go back to {target.Ticks}.");
            }

            int dispatched = 0, rejected = 0;
            if (IsHeld)
            {
                return Result(AdvanceStatus.Held, 0, 0, 0);
            }

            if (Fault is not null)
            {
                return Result(AdvanceStatus.Faulted, 0, 0, 0);
            }

            while (true)
            {
                var found = TryNextDue(out var next);
                if (!found || next > _now)
                {
                    // This instant is settled.
                    (_wave, _level, _waveDispatched) = (0, 0, false);
                    if (!found || next > target.Ticks)
                    {
                        Volatile.Write(ref _now, target.Ticks);
                        return Result(AdvanceStatus.Reached, dispatched, rejected, 0);
                    }

                    if (dispatched >= budget)
                    {
                        return Result(AdvanceStatus.BudgetExhausted, dispatched, rejected, 0);
                    }

                    Volatile.Write(ref _now, next);
                    continue;
                }

                if (_wave >= _waveLimit)
                {
                    return Result(AdvanceStatus.SameInstantLimit, dispatched, rejected, 0);
                }

                if (dispatched >= budget)
                {
                    return Result(AdvanceStatus.BudgetExhausted, dispatched, rejected, 0);
                }

                if (!SelectGroup())
                {
                    (_wave, _level, _waveDispatched) = (_wave + 1, 0, false);
                    continue;
                }

                dispatched += _groupCount;
                RunGroup(mode);
                var faulted = Settle(ref rejected);
                if (faulted != 0)
                {
                    return Result(AdvanceStatus.Faulted, dispatched, rejected, faulted);
                }
            }
        }
    }

    /// <summary>
    /// Accepts the fault so that advancement can continue. Nothing is retried: failed requests are already
    /// consumed, and a failed periodic occurrence is now skipped, keeping its last successful baseline.
    /// Effects committed before the failure stay.
    /// </summary>
    public TemporalFault Acknowledge()
    {
        Boundary();
        lock (_host)
        {
            Unheld();
            var fault = Fault ?? throw new SimulationException("time.fault", "There is no fault to acknowledge.");
            foreach (var work in fault.Work)
            {
                work.Source.Acknowledge(work.Request);
            }

            Fault = null;
            return fault;
        }
    }

    /// <summary>The wave a request due at <paramref name="due"/> joins when scheduled now.</summary>
    internal int WaveFor(SimulationInstant due) =>
        due.Ticks != _now ? 0 : _waveDispatched ? _wave + 1 : _wave;

    /// <summary>
    /// Whether work with this access conflicts with no eligible work before it. It is remembered either way,
    /// so that nothing later can overtake what stays pending.
    /// </summary>
    internal bool TryJoin(AccessSet access)
    {
        var free = true;
        foreach (var earlier in _claimed)
        {
            free &= !access.ConflictsWith(earlier);
        }

        _claimed.Add(access);
        return free;
    }

    internal void Reserve(int more)
    {
        if (_groupCount + more > _group.Length)
        {
            Array.Resize(ref _group, Math.Max(16, (_groupCount + more) * 2));
        }
    }

    internal void Add(WorkSource source, int item)
    {
        Reserve(1);
        _group[_groupCount++] = new Item { Source = source, Index = item };
    }

    private ExecutionStamp Stamp(long correlation) => new(Now, correlation);

    /// <summary>Refused before the host lock, so that caller code inside the world never waits for it.</summary>
    private void Boundary() => World.ThrowIfInside();

    private void Owned<TArgs>(RequestQueue<TArgs> queue)
        where TArgs : unmanaged
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (queue.Coordinator != this)
        {
            throw new SimulationException("world.mismatch", $"Queue '{queue.Name}' belongs to another coordinator.");
        }
    }

    private int LevelAfter(WorkSource[] after)
    {
        ArgumentNullException.ThrowIfNull(after);
        var level = 0;
        foreach (var predecessor in after)
        {
            ArgumentNullException.ThrowIfNull(predecessor);
            if (predecessor.Coordinator != this)
            {
                throw new SimulationException("world.mismatch", $"Source '{predecessor.Name}' belongs to another coordinator.");
            }

            level = Math.Max(level, predecessor.Level + 1);
        }

        return level;
    }

    private PeriodicSystem AddPeriodic(
        Operation<PeriodicTick, CommitResult> operation,
        SimulationDuration interval,
        SimulationInstant firstDue,
        SimulationInstant baseline,
        bool elapsed,
        WorkSource[] after)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (interval <= SimulationDuration.Zero)
        {
            throw new SimulationException("time.interval", "A periodic interval is positive.");
        }

        Boundary();
        lock (_host)
        {
            World.CheckWorld(operation.Access);
            if (firstDue < Now)
            {
                throw new SimulationException("time.past", $"'{operation.Name}' cannot first run at {firstDue.Ticks}, before {_now}.");
            }

            // Saves and failure reports name a system by its operation.
            if (_sources.Any(s => s is PeriodicSystem other && other.Name == operation.Name))
            {
                throw new SimulationException("time.duplicate", $"A periodic system named '{operation.Name}' exists.");
            }

            var system = new PeriodicSystem(this, operation, interval, firstDue, baseline, elapsed, LevelAfter(after));
            Include(system);
            return system;
        }
    }

    private void Include(WorkSource source)
    {
        _sources.Add(source);
        _levels = Math.Max(_levels, source.Level + 1);
    }

    private bool TryNextDue(out long next)
    {
        next = long.MaxValue;
        var found = false;
        foreach (var source in _sources)
        {
            if (source.TryPeek(out var due))
            {
                next = Math.Min(next, due);
                found = true;
            }
        }

        // Requests of a queue nobody handles must not be passed over in silence.
        foreach (var queue in _unhandled)
        {
            if (queue.TryPeek(out var due))
            {
                next = Math.Min(next, due);
                found = true;
            }
        }

        return found;
    }

    /// <summary>Freezes the next group of the current wave; false when the wave has no work left.</summary>
    private bool SelectGroup()
    {
        foreach (var queue in _unhandled)
        {
            if (queue.TryPeek(out var due) && due <= _now)
            {
                throw new SimulationException("request.unhandled", $"Requests of '{queue.Name}' are due and it has no handler.");
            }
        }

        _groupCount = 0;
        for (; _level < _levels; _level++)
        {
            _claimed.Clear();
            foreach (var source in _sources)
            {
                if (source.Level == _level)
                {
                    source.Select(_now, _wave);
                }
            }

            if (_groupCount != 0)
            {
                _waveDispatched = true;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Submits the conflict free group and waits for all of it. Every selected item runs, also when another
    /// of the group fails.
    /// </summary>
    private void RunGroup(ExecutionMode mode)
    {
        if (mode == ExecutionMode.Serial || _groupCount == 1)
        {
            for (var i = 0; i < _groupCount; i++)
            {
                var source = _group[i].Source;
                Invoke(i, World.Admit(source.Access, source.Name, Stamp(source.CorrelationOf(_group[i].Index))));
            }

            return;
        }

        lock (_sync)
        {
            _done.Reset();
            _outstanding = _groupCount;
            _next = 0;
            for (var i = 0; i < _slots.Length && _next < _groupCount; i++)
            {
                Submit(_slots[i]);
            }
        }

        _done.Wait();
    }

    private void Submit(Slot slot)
    {
        slot.Position = _next++;
        ref readonly var item = ref _group[slot.Position];
        World.Enqueue(slot, Stamp(item.Source.CorrelationOf(item.Index)));
    }

    private void Invoke(int position, Frame frame)
    {
        ref var item = ref _group[position];
        try
        {
            item.Rejected = item.Source.Invoke(frame, item.Index);
        }
        catch (Exception exception)
        {
            item.Error = exception;
        }
    }

    private void Completed(Slot slot)
    {
        lock (_sync)
        {
            if (_next < _groupCount)
            {
                Submit(slot);
            }

            if (--_outstanding == 0)
            {
                _done.Set();
            }
        }
    }

    /// <summary>Applies outcomes in selection order and records the fault, if any.</summary>
    private int Settle(ref int rejected)
    {
        List<FaultedWork>? failures = null;
        for (var i = 0; i < _groupCount; i++)
        {
            ref var item = ref _group[i];
            if (item.Error is { } error)
            {
                (failures ??= []).Add(new FaultedWork(item.Source, item.Source.HandleOf(item.Index), error));
            }
            else
            {
                rejected += item.Rejected ? 1 : 0;
            }

            item.Source.Settle(item.Index, _now, item.Rejected, item.Error is not null);
            item = default;
        }

        _groupCount = 0;
        if (failures is null)
        {
            return 0;
        }

        Fault = new TemporalFault(Now, [.. failures]);
        return failures.Count;
    }

    private AdvanceResult Result(AdvanceStatus status, int dispatched, int rejected, int faulted)
    {
        var remaining = 0;
        if (status != AdvanceStatus.Reached)
        {
            foreach (var source in _sources)
            {
                remaining += source.CountDue(_now);
            }
        }

        return new AdvanceResult(status, Now, dispatched, rejected, faulted, remaining);
    }

    private struct Item
    {
        public WorkSource Source;
        public int Index;
        public bool Rejected;
        public Exception? Error;
    }

    /// <summary>A reusable unit of parallel dispatch.</summary>
    private sealed class Slot(SimulationCoordinator coordinator) : IAdmittedWork
    {
        private Frame? _frame;

        public int Position { get; set; }

        public AccessSet Access => coordinator._group[Position].Source.Access;

        public string Name => coordinator._group[Position].Source.Name;

        public Frame? Frame
        {
            set => _frame = value;
        }

        public void Execute()
        {
            coordinator.Invoke(Position, _frame!);
            coordinator.Completed(this);
        }
    }
}
