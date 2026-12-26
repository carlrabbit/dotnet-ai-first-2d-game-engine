using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>Periodic only: four partitioned systems over the population, every millisecond. Op = one advancement.</summary>
[MemoryDiagnoser]
public class TemporalPeriodicBenchmarks
{
    private TemporalWorkload _workload = null!;

    [Params(1_000, 10_000, 100_000)]
    public int Entities { get; set; }

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    [GlobalSetup]
    public void Setup() => _workload = new TemporalWorkload(0, 1, Entities, periodic: true, churn: false);

    [Benchmark]
    public int Advance() => _workload.Step(Mode);

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(_workload.TicksRun > 0 && _workload.TicksRun % 4 == 0, "every partition ran");
}

/// <summary>
/// Sixteen due requests per advancement against a queue of the given size; each commits and schedules its
/// successor. Op = one advancement, sixteen requests. The handlers share a queue and a counter, so they
/// serialize.
/// </summary>
[MemoryDiagnoser]
public class TemporalScheduleExecuteBenchmarks
{
    private const int PerAdvancement = 16;

    private TemporalWorkload _workload = null!;

    [Params(1_000, 10_000, 100_000)]
    public int Pending { get; set; }

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    // A multiple of the batch size, so every millisecond has the same number due.
    [GlobalSetup]
    public void Setup() => _workload = new TemporalWorkload(Pending / PerAdvancement * PerAdvancement, PerAdvancement, 0, periodic: false, churn: false);

    [Benchmark]
    public int Advance() => _workload.Step(Mode);

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(
        _workload.JobsRun > 0 && _workload.Clock.Storage(_workload.Jobs!).Pending == Pending / PerAdvancement * PerAdvancement,
        "jobs ran and the population is steady");
}

/// <summary>One atomic reschedule, cancel and replacement against a queue of the given size. Op = one such scope.</summary>
[MemoryDiagnoser]
public class TemporalCancelRescheduleBenchmarks
{
    private TemporalWorkload _workload = null!;

    [Params(1_000, 10_000, 100_000)]
    public int Pending { get; set; }

    [GlobalSetup]
    public void Setup() => _workload = new TemporalWorkload(Pending, 1, 0, periodic: false, churn: true);

    [Benchmark]
    public void Change() => _workload.Churn();

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(_workload.Clock.Storage(_workload.Jobs!).Pending == Pending, "the population is steady");
}

/// <summary>
/// Mixed: four periodic partitions over 1,000 entities, sixteen due requests and one reschedule scope per
/// advancement. Op = one of each.
/// </summary>
[MemoryDiagnoser]
public class TemporalMixedBenchmarks
{
    private TemporalWorkload _workload = null!;

    [Params(1_000, 10_000, 100_000)]
    public int Pending { get; set; }

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    [GlobalSetup]
    public void Setup() => _workload = new TemporalWorkload(Pending / 16 * 16, 16, 1_000, periodic: true, churn: true);

    [Benchmark]
    public int Advance()
    {
        _workload.Churn();
        return _workload.Step(Mode);
    }

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(_workload.JobsRun > 0 && _workload.TicksRun > 0, "both kinds of work ran");
}

/// <summary>
/// Concurrent due work: eight independent request kinds, one request each per advancement, every handler
/// doing the given arithmetic and scheduling nothing but its own successor in its own queue. Op = one
/// advancement.
/// </summary>
[MemoryDiagnoser]
public class TemporalConcurrentDueBenchmarks
{
    private const int Kinds = 8;

    private SimulationCoordinator _clock = null!;
    private long _runs;

    [Params(0, 2_000)]
    public int Effort { get; set; }

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _clock = new SimulationWorld().Coordinate();
        var millisecond = SimulationDuration.FromMilliseconds(1);
        for (var kind = 0; kind < Kinds; kind++)
        {
            var queue = _clock.RegisterRequests<int>($"kind{kind}");
            _clock.Handle(queue, Operation.Define<int, CommitResult>($"kind{kind}", AccessSet.Of(Access.Structure(queue)), (context, effort) =>
            {
                var value = 1f;
                for (var i = 0; i < effort; i++)
                {
                    value = MathF.Sqrt((value * value) + 0.5f);
                }

                context.Write(queue).ScheduleAfter(millisecond, value > 0 ? effort : 0);
                Interlocked.Increment(ref _runs);
                return default;
            }));
            _clock.Schedule(queue, SimulationInstant.Zero + millisecond, Effort);
        }
    }

    [Benchmark]
    public int Advance() => _clock.AdvanceBy(SimulationDuration.FromMilliseconds(1), mode: Mode).Dispatched;

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(_runs > 0 && _runs % Kinds == 0, "every kind ran");
}
