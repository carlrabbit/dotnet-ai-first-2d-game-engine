namespace Engine.Simulation.Benchmarks;

/// <summary>
/// A steady temporal population. <c>pending</c> jobs wait at all times; each handled job atomically counts
/// itself and schedules its successor <c>pending / perMillisecond</c> milliseconds later, so exactly
/// <c>perMillisecond</c> jobs are due per millisecond.
/// </summary>
internal sealed class TemporalWorkload
{
    private const int Partitions = 4;

    private readonly RequestHandle[] _waiting;
    private readonly Operation<int, CommitResult>? _churn;
    private long _jobsRun;
    private long _ticksRun;
    private int _turn;

    public TemporalWorkload(int pending, int perMillisecond, int entities, bool periodic, bool churn)
    {
        var (store, _) = entities == 0 ? default : Workload.Populate(World, entities);
        var done = World.RegisterStore("done", new LedgerLayout(1, 1), 0L);
        Clock = World.Coordinate();
        if (periodic)
        {
            foreach (var range in KeyRange.Partition(entities, Partitions))
            {
                Clock.AddFixedStep(
                    Operation.Define<PeriodicTick, CommitResult>("metabolize", AccessSet.Of(Access.Write(store, range)), (context, _) =>
                    {
                        context.Write(store).Update(0, static (EntityId _, ref Metabolism m, int _) => m = m with { Ticks = m.Ticks + 1 });
                        Interlocked.Increment(ref _ticksRun);
                        return default;
                    }),
                    SimulationDuration.FromMilliseconds(1),
                    At(1));
            }
        }

        _waiting = new RequestHandle[pending];
        if (pending == 0)
        {
            return;
        }

        var jobs = Clock.RegisterRequests<int>("job");
        Jobs = jobs;
        var delay = SimulationDuration.FromMilliseconds(pending / perMillisecond);
        AtomicBody<int> succeed = (scope, job) =>
        {
            var counter = scope.Write(done);
            counter.Set(new StockAddress(0, 0), counter.Get(new StockAddress(0, 0)) + 1);
            _waiting[job] = scope.Write(jobs).ScheduleAfter(delay, job);
            return Decision.Commit;
        };
        Clock.Handle(jobs, Operation.Define<int, CommitResult>("job", AccessSet.Of(Access.Write(done), Access.Structure(jobs)), (context, job) =>
        {
            _jobsRun++;
            return context.Atomic(job, succeed);
        }));
        for (var i = 0; i < pending; i++)
        {
            _waiting[i] = Clock.Schedule(jobs, At(1 + (i / perMillisecond)), i);
        }

        if (!churn)
        {
            return;
        }

        // Moves one waiting job and replaces another; the population stays the same.
        AtomicBody<int> alter = (scope, turn) =>
        {
            var queue = scope.Write(jobs);
            var moved = (int)(turn * 7919L % pending);
            var replaced = (int)(((turn * 104_729L) + 1) % pending);
            queue.Reschedule(_waiting[moved], scope.Now + delay);
            if (queue.Cancel(_waiting[replaced]))
            {
                _waiting[replaced] = queue.ScheduleAfter(delay, replaced);
            }

            return Decision.Commit;
        };
        _churn = Operation.Define<int, CommitResult>("churn", AccessSet.Of(Access.Structure(jobs)), (context, turn) => context.Atomic(turn, alter));
    }

    public SimulationWorld World { get; } = new();

    public SimulationCoordinator Clock { get; }

    public RequestQueue<int>? Jobs { get; }

    public long JobsRun => _jobsRun;

    public long TicksRun => _ticksRun;

    public void Churn()
    {
        _turn = (_turn + 1) % 1_000_000;
        var status = Clock.Execute(_churn!, _turn).Status;
        Workload.Verify(status is CommitStatus.Committed or CommitStatus.NoChange, "the change committed");
    }

    /// <summary>One millisecond of semantic time; returns the number of items dispatched.</summary>
    public int Step(ExecutionMode mode)
    {
        var result = Clock.AdvanceBy(SimulationDuration.FromMilliseconds(1), mode: mode);
        Workload.Verify(result.Status == AdvanceStatus.Reached && result.Faulted == 0 && result.Rejected == 0, "advancement was clean");
        return result.Dispatched;
    }

    private static SimulationInstant At(int milliseconds) => SimulationInstant.Zero + SimulationDuration.FromMilliseconds(milliseconds);
}
