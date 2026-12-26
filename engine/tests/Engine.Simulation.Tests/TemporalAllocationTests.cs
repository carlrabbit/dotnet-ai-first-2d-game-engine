using static Engine.Simulation.Tests.Time;

namespace Engine.Simulation.Tests;

/// <summary>
/// Warmed, unobserved temporal workloads allocate nothing and keep a bounded footprint. The whole process is
/// counted, workers included, so these run alone; the smallest of several rounds discards unrelated background
/// allocation and what remains is far below one object per advancement.
/// </summary>
[NotInParallel]
public sealed class TemporalAllocationTests
{
    private const int Rounds = 8;
    private const int Advancements = 500;

    [Test]
    [Arguments(ExecutionMode.Serial, Shape.Periodic)]
    [Arguments(ExecutionMode.Parallel, Shape.Periodic)]
    [Arguments(ExecutionMode.Serial, Shape.ScheduleAndExecute)]
    [Arguments(ExecutionMode.Parallel, Shape.ScheduleAndExecute)]
    [Arguments(ExecutionMode.Serial, Shape.CancelAndReschedule)]
    [Arguments(ExecutionMode.Parallel, Shape.CancelAndReschedule)]
    [Arguments(ExecutionMode.Serial, Shape.Mixed)]
    [Arguments(ExecutionMode.Parallel, Shape.Mixed)]
    public async Task WarmedAdvancementAllocatesNothingAndKeepsItsSlots(ExecutionMode mode, Shape shape)
    {
        var workload = new Workload(shape);
        void Round()
        {
            for (var i = 0; i < Advancements; i++)
            {
                workload.Step(mode);
            }
        }

        Round();
        Round();
        var slots = workload.Slots;
        var executed = workload.Executed;
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Advancements);
        await Assert.That(workload.Slots).IsEqualTo(slots);
        await Assert.That(workload.Executed - executed).IsGreaterThanOrEqualTo(Rounds * Advancements);
    }

    public enum Shape
    {
        Periodic,
        ScheduleAndExecute,
        CancelAndReschedule,
        Mixed,
    }

    /// <summary>A steady population: every handled job schedules its successor, and some are moved or replaced.</summary>
    private sealed class Workload
    {
        private const int Population = 64;

        private readonly SimulationCoordinator _clock;
        private readonly RequestQueue<int>? _jobs;
        private readonly Operation<int, CommitResult>? _churn;
        private readonly RequestHandle[] _waiting = new RequestHandle[Population];
        private int _executed;
        private int _turn;

        public Workload(Shape shape)
        {
            var world = new SimulationWorld();
            var counters = world.RegisterStore("counters", new LedgerLayout(4, 1), 0);
            _clock = world.Coordinate();
            if (shape is Shape.Periodic or Shape.Mixed)
            {
                for (var i = 0; i < 4; i++)
                {
                    var cell = i;
                    _clock.AddFixedStep(
                        Operation.Define<PeriodicTick, CommitResult>($"tick{i}", AccessSet.Of(Access.Write(counters, new KeyRange(i, i + 1))), (context, _) =>
                        {
                            var values = context.Write(counters);
                            values.Set(new StockAddress(cell, 0), values.Get(new StockAddress(cell, 0)) + 1);
                            Interlocked.Increment(ref _executed);
                            return default;
                        }),
                        Ms(1 + (i % 2)),
                        AtMs(1));
                }
            }

            if (shape == Shape.Periodic)
            {
                return;
            }

            _jobs = _clock.RegisterRequests<int>("job");
            // Cached: a lambda that captures, written at the call of Atomic, would allocate per job.
            AtomicBody<int> succeed = (scope, n) =>
            {
                _executed++;
                _waiting[n] = scope.Write(_jobs).ScheduleAfter(Ms(Population / 4), n);
                return Decision.Commit;
            };
            var follow = Operation.Define<int, CommitResult>("job", AccessSet.Of(Access.Structure(_jobs)), (context, job) =>
                context.Atomic(job, succeed));
            _clock.Handle(_jobs, follow);
            for (var i = 0; i < Population; i++)
            {
                // Four jobs per millisecond, so a group overlaps admission and conflicts on the queue.
                _waiting[i] = _clock.Schedule(_jobs, AtMs(1 + (i / 4)), i);
            }

            if (shape == Shape.ScheduleAndExecute)
            {
                return;
            }

            AtomicBody<int> alter = (scope, t) =>
            {
                var queue = scope.Write(_jobs);
                var moved = t % Population;
                var replaced = (t + 7) % Population;
                queue.Reschedule(_waiting[moved], scope.Now + Ms(3));
                var before = _waiting[replaced];
                if (queue.Cancel(before))
                {
                    _waiting[replaced] = queue.ScheduleAfter(Ms(5), replaced);
                }

                // A rolled back change costs no more than a committed one, and its handles stay with the old request.
                if (t % 8 != 0)
                {
                    return Decision.Commit;
                }

                _waiting[replaced] = before;
                return Decision.Reject("undo");
            };
            _churn = Operation.Define<int, CommitResult>("churn", AccessSet.Of(Access.Structure(_jobs)), (context, turn) =>
                context.Atomic(turn, alter));
        }

        public int Executed => _executed;

        public (int, int, int) Slots => _jobs is null ? default : (_clock.Storage(_jobs).Pending, _clock.Storage(_jobs).Slots, _clock.Storage(_jobs).Capacity);

        public void Step(ExecutionMode mode)
        {
            if (_churn is not null)
            {
                _clock.Execute(_churn, _turn++);

                // The host's own calls, outside any operation.
                var probe = _clock.Schedule(_jobs!, _clock.Now + Ms(50), 0);
                _clock.Reschedule(_jobs!, probe, _clock.Now + Ms(60));
                _clock.TryGet(_jobs!, probe, out _);
                _clock.Cancel(_jobs!, probe);
            }

            var result = _clock.AdvanceBy(Ms(1), mode: mode);
            if (result.Status != AdvanceStatus.Reached)
            {
                throw new InvalidOperationException(result.Status.ToString());
            }
        }
    }
}
