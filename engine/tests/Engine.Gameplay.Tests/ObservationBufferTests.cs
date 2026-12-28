using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Tests;

/// <summary>
/// Hand over from evaluation to acquisition: only what a successful execution produced, once, matching and
/// never stale, through handles that own one generation.
/// </summary>
public sealed class ObservationBufferTests
{
    private static readonly SimulationDuration Interval = SimulationDuration.FromMilliseconds(100);

    /// <summary>What goes wrong after the observations have been prepared.</summary>
    public enum Spoil
    {
        None,
        Throws,
        Rejects,
    }

    private static CommitResult Apply(Spoil spoil) => spoil switch
    {
        Spoil.Throws => throw new InvalidOperationException("sensor broke"),
        Spoil.Rejects => new CommitResult(CommitStatus.Rejected, 0, "unusable reading"),
        _ => default,
    };

    private sealed class Relay
    {
        private readonly SimulationWorld _world = new();

        /// <param name="composed">The producer runs inside a parent operation that can fail after it.</param>
        public Relay(bool composed = false)
        {
            Log = _world.RegisterStore("log", new LedgerLayout(1, 1), 0L);
            Clock = _world.Coordinate();
            var producer = Buffer.DefineProducer<PeriodicTick>("produce", AccessSet.None, (context, tick, fill) =>
            {
                fill.Add(tick.Due.Ticks);
                fill.Add(tick.Due.Ticks + 1);
                return Apply(Producer);
            });
            var source = composed
                ? Operation.Define<PeriodicTick, CommitResult>("parent", AccessSet.None, (context, tick) =>
                {
                    producer.Invoke(context, tick);

                    // Not even the execution that produced them sees them before it has succeeded.
                    using (var early = Buffer.Take(context, SensoryOccurrence.Of(context)))
                    {
                        SeenEarly |= early.Found;
                    }

                    return Apply(Parent);
                })
                : producer;
            var produce = Clock.AddFixedStep(source, Interval, SimulationInstant.Zero);
            Clock.AddFixedStep(
                Operation.Define<PeriodicTick, CommitResult>("consume", AccessSet.Of(Access.Write(Log)), (context, tick) =>
                {
                    if (FailBeforeTake)
                    {
                        throw new InvalidOperationException("never looked");
                    }

                    return context.Atomic(tick, (scope, t) =>
                    {
                        using var batch = Buffer.Take(scope, new SensoryOccurrence(t.Due));
                        var sum = 0L;
                        foreach (var item in batch)
                        {
                            sum += item + 1;
                        }

                        var log = scope.Write(Log);
                        log.Set(new StockAddress(0, 0), log.Get(new StockAddress(0, 0)) + sum);
                        Consumed.Add(batch.Count);
                        using var again = Buffer.Take(scope, new SensoryOccurrence(t.Due));
                        SecondTakeFound |= again.Found;
                        if (FailConsumer)
                        {
                            throw new InvalidOperationException("acquisition broke");
                        }

                        return RejectConsumer ? Decision.Reject("no room") : Decision.Commit;
                    });
                }),
                Interval, SimulationInstant.Zero, produce);
        }

        public ObservationBuffer<long> Buffer { get; } = new(1);

        public DenseStore<StockAddress, long> Log { get; }

        public SimulationCoordinator Clock { get; }

        public List<int> Consumed { get; } = [];

        public Spoil Producer { get; set; }

        public Spoil Parent { get; set; }

        public bool FailConsumer { get; set; }

        public bool FailBeforeTake { get; set; }

        public bool RejectConsumer { get; set; }

        public bool SecondTakeFound { get; private set; }

        public bool SeenEarly { get; private set; }

        public long Total => Clock.Execute(
            Operation.Define<int, long>("total", AccessSet.Of(Access.Read(Log)), (context, _) => context.Read(Log).Get(new StockAddress(0, 0))), 0);

        public AdvanceResult Step(int budget = int.MaxValue) => Clock.AdvanceTo(Next, budget);

        public SimulationInstant Next { get; set; }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ASuccessfulBatchIsConsumedOnceAndSurvivesBoundedAdvancement(bool composed)
    {
        var relay = new Relay(composed);
        var first = relay.Step(budget: 1);
        await Assert.That(first.Status).IsEqualTo(AdvanceStatus.BudgetExhausted);
        await Assert.That((relay.Buffer.HasPending, relay.Consumed.Count)).IsEqualTo((true, 0));

        await Assert.That(relay.Step(budget: 1).Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That((relay.Buffer.HasPending, relay.Consumed.Single(), relay.SecondTakeFound, relay.SeenEarly))
            .IsEqualTo((false, 2, false, false));
        await Assert.That(relay.Total).IsEqualTo(3); // (0 + 1) + (1 + 1)
    }

    [Test]
    [Arguments(false, Spoil.Throws)]
    [Arguments(false, Spoil.Rejects)]
    [Arguments(true, Spoil.Throws)]
    [Arguments(true, Spoil.Rejects)]
    public async Task OutputPreparedByAFailedExecutionIsNeverAvailable(bool afterTheProducer, Spoil spoil)
    {
        // Either the evaluation itself fails after adding, or the parent does after the evaluation returned.
        var relay = new Relay(composed: afterTheProducer);
        if (afterTheProducer)
        {
            relay.Parent = spoil;
        }
        else
        {
            relay.Producer = spoil;
        }

        var result = relay.Step();
        await Assert.That((relay.Buffer.HasPending, relay.Buffer.DiscardedFills, relay.Buffer.PublishedBatches)).IsEqualTo((false, 1L, 0L));
        if (spoil == Spoil.Throws)
        {
            // The acquisition of that instant still runs after the fault is acknowledged and finds nothing.
            await Assert.That(result.Status).IsEqualTo(AdvanceStatus.Faulted);
            relay.Clock.Acknowledge();
            await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Reached);
        }
        else
        {
            await Assert.That(result.Rejected).IsEqualTo(1);
        }

        await Assert.That((relay.Consumed.Single(), relay.Total)).IsEqualTo((0, 0L));
        relay.Producer = relay.Parent = Spoil.None;
        relay.Next = SimulationInstant.Zero + Interval;
        relay.Step();
        await Assert.That((relay.Consumed[^1], relay.Total)).IsEqualTo((2, (2 * Interval.Microseconds) + 3));
    }

    [Test]
    public async Task AFailedOrRefusedAcquisitionDiscardsItsBatchAndPublishesNoKnowledge()
    {
        var relay = new Relay { FailConsumer = true };
        await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Faulted);
        await Assert.That((relay.Buffer.HasPending, relay.Total)).IsEqualTo((false, 0L));

        relay.Clock.Acknowledge();
        relay.FailConsumer = false;
        relay.RejectConsumer = true;
        relay.Next = SimulationInstant.Zero + Interval;
        await Assert.That(relay.Step().Rejected).IsEqualTo(1);
        await Assert.That((relay.Buffer.HasPending, relay.Total, relay.Buffer.TakenBatches)).IsEqualTo((false, 0L, 2L));

        relay.RejectConsumer = false;
        relay.Next = SimulationInstant.Zero + Interval + Interval;
        relay.Step();
        await Assert.That(relay.Total).IsEqualTo((2 * Interval.Microseconds * 2) + 3); // only this occurrence
    }

    [Test]
    public async Task OutputNobodyTookIsNeverReusedAtALaterInstant()
    {
        var relay = new Relay { FailBeforeTake = true };
        await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Faulted);
        await Assert.That(relay.Buffer.HasPending).IsTrue();
        relay.Clock.Acknowledge();
        relay.FailBeforeTake = false;

        relay.Next = SimulationInstant.Zero + Interval;
        await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That((relay.Buffer.ExpiredBatches, relay.Consumed.Single())).IsEqualTo((1L, 2));
        await Assert.That(relay.Total).IsEqualTo((Interval.Microseconds * 2) + 3);
    }

    [Test]
    public async Task ABatchLeftUndisposedDoesNotHoldTheBufferPastItsInstant()
    {
        var world = new SimulationWorld();
        var buffer = new ObservationBuffer<int>();
        var producer = buffer.DefineProducer<int>("eyes", AccessSet.None, (_, value, fill) =>
        {
            fill.Add(value);
            return default;
        });
        var leak = Operation.Define<int, int>("leak", AccessSet.None, (context, _) =>
            buffer.Take(context, SensoryOccurrence.Of(context)).Count);
        var later = new ExecutionStamp(SimulationInstant.Zero + Interval);

        world.Execute(producer, 1);
        await Assert.That(world.Execute(leak, 0)).IsEqualTo(1);
        await Assert.That(world.Execute(producer, 2).Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(world.Execute(producer, 3, later).Status).IsEqualTo(CommitStatus.Committed);
        await Assert.That(world.Execute(leak, 0, later)).IsEqualTo(1);
    }

    [Test]
    public async Task CopiesOfABatchEndTogetherAndDoNotReachTheNextEvaluation()
    {
        var world = new SimulationWorld();
        var buffer = new ObservationBuffer<long>();
        var producer = buffer.DefineProducer<long>("eyes", AccessSet.None, (_, value, fill) =>
        {
            var copy = fill;
            fill.Add(value);
            copy.Add(value + 1); // A copy is the same fill, not a second one.
            return default;
        });
        var seen = new List<string>();
        var consume = Operation.Define<int, int>("mind", AccessSet.None, (context, _) =>
        {
            var batch = buffer.Take(context, SensoryOccurrence.Of(context));
            var copy = batch;
            seen.Add($"taken {batch.Count} {copy[1]}");
            batch.Dispose();
            batch.Dispose();
            seen.Add($"disposed {copy.Found} {copy.Count} {Refused(copy)}");

            // The buffer is reused while the stale copy is still around.
            producer.Invoke(context, 20);
            var visible = 0;
            foreach (var item in copy)
            {
                visible++;
            }

            copy.Dispose();
            seen.Add($"reused {copy.Found} {visible} {Refused(copy)}");
            return 0;
        });

        world.Execute(producer, 10);
        world.Execute(consume, 0);
        await Assert.That(seen).IsEquivalentTo(new[] { "taken 2 11", "disposed False 0 perception.closed", "reused False 0 perception.closed" });

        // What the reuse prepared arrived intact.
        var intact = Operation.Define<int, long>("check", AccessSet.None, (context, _) =>
        {
            using var batch = buffer.Take(context, SensoryOccurrence.Of(context));
            return (batch[0] * 100) + batch[1];
        });
        await Assert.That(world.Execute(intact, 0)).IsEqualTo(2021L);
    }

    /// <summary>
    /// The compiler keeps a handle inside the execution that got it, so handles of ended generations are forged
    /// here to show that the buffer refuses them in every later state.
    /// </summary>
    [Test]
    public async Task HandlesOfEndedGenerationsChangeNothingInLaterOnes()
    {
        const long FirstFilling = 4 + 1, FirstTaken = 4 + 3;
        var world = new SimulationWorld();
        var buffer = new ObservationBuffer<long>();
        var stale = new List<string>();
        void Poke(string when)
        {
            var batch = new ObservationBatch<long>(buffer, FirstTaken);
            var found = batch.Found;
            var count = batch.Count;
            batch.Dispose();
            buffer.Complete(FirstFilling, succeeded: true);
            stale.Add($"{when} {found} {count} {Refused(new ObservationFill<long>(buffer, FirstFilling))}");
        }

        var producer = buffer.DefineProducer<long>("eyes", AccessSet.None, (context, value, fill) =>
        {
            fill.Add(value);
            if (value == 2)
            {
                Poke("filling");
            }

            return default;
        });
        var consume = Operation.Define<int, long>("mind", AccessSet.None, (context, _) =>
        {
            using var batch = buffer.Take(context, SensoryOccurrence.Of(context));
            if (batch[0] == 2)
            {
                Poke("taken");
            }

            return (batch.Count * 100) + batch[0];
        });

        world.Execute(producer, 1);
        await Assert.That(world.Execute(consume, 0)).IsEqualTo(101L);
        world.Execute(producer, 2);
        Poke("published");
        await Assert.That(world.Execute(consume, 0)).IsEqualTo(102L);
        await Assert.That(stale).IsEquivalentTo(new[]
        {
            "filling False 0 perception.closed", "published False 0 perception.closed", "taken False 0 perception.closed",
        });
        await Assert.That((buffer.PublishedBatches, buffer.TakenBatches, buffer.DiscardedFills)).IsEqualTo((2L, 2L, 0L));
    }

    [Test]
    public async Task PendingOutputIsNotOverwrittenAndRequestsAreToldApart()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var looks = clock.RegisterRequests<int>("look");
        var takes = clock.RegisterRequests<SensoryOccurrence>("take");
        var buffer = new ObservationBuffer<int>();
        var published = new List<SensoryOccurrence>();
        var results = new List<(bool Own, int Value)>();
        var look = buffer.DefineProducer<int>("look", AccessSet.Of(Access.Structure(takes)), (context, value, fill) =>
        {
            fill.Add(value);
            var occurrence = SensoryOccurrence.Of(context);
            published.Add(occurrence);
            context.Write(takes).Schedule(context.Now, occurrence);
            return default;
        });
        var take = Operation.Define<SensoryOccurrence, CommitResult>("take", AccessSet.None, (context, wanted) =>
        {
            // Another request of the same instant does not get this batch.
            using (var foreign = buffer.Take(context, wanted with { Request = default }))
            {
                if (foreign.Found)
                {
                    return default;
                }
            }

            using var batch = buffer.Take(context, wanted);
            results.Add((batch.Found, batch.Found ? batch[0] : 0));
            return default;
        });
        clock.Handle(takes, take, clock.Handle(looks, look));
        clock.Schedule(looks, SimulationInstant.Zero, 7);
        clock.Schedule(looks, SimulationInstant.Zero, 8);
        var advanced = clock.AdvanceTo(SimulationInstant.Zero);

        // The second look found the first still pending and was refused; the first arrived intact.
        await Assert.That(advanced.Rejected).IsEqualTo(1);
        await Assert.That(published.Count).IsEqualTo(1);
        await Assert.That(published[0].Request).IsNotEqualTo(default(RequestHandle));
        await Assert.That(results).IsEquivalentTo(new[] { (true, 7) });
        await Assert.That(buffer.RefusedFills).IsEqualTo(1L);
    }

    [Test]
    [Arguments(false, Spoil.Throws)]
    [Arguments(false, Spoil.Rejects)]
    [Arguments(true, Spoil.Throws)]
    [Arguments(true, Spoil.Rejects)]
    public async Task AFailedRequestHandlerLeavesNothingForTheHandlerThatFollows(bool afterTheProducer, Spoil spoil)
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var looks = clock.RegisterRequests<int>("look");
        var takes = clock.RegisterRequests<int>("take");
        var buffer = new ObservationBuffer<int>();
        var found = new List<bool>();
        var look = buffer.DefineProducer<int>("look", AccessSet.None, (_, value, fill) =>
        {
            fill.Add(value);
            return afterTheProducer ? default : Apply(spoil);
        });
        var handler = afterTheProducer
            ? Operation.Define<int, CommitResult>("parent", AccessSet.None, (context, value) =>
            {
                look.Invoke(context, value);
                return Apply(spoil);
            })
            : look;
        var take = Operation.Define<int, CommitResult>("take", AccessSet.None, (context, _) =>
        {
            // Whatever occurrence it might ask for, there is nothing.
            using var batch = buffer.Take(context, SensoryOccurrence.Of(context));
            found.Add(batch.Found || buffer.HasPending);
            return default;
        });
        clock.Handle(takes, take, clock.Handle(looks, handler));
        clock.Schedule(looks, SimulationInstant.Zero, 7);
        clock.Schedule(takes, SimulationInstant.Zero, 0);
        if (clock.AdvanceTo(SimulationInstant.Zero).Status == AdvanceStatus.Faulted)
        {
            clock.Acknowledge();
            clock.AdvanceTo(SimulationInstant.Zero);
        }

        await Assert.That(found.Single()).IsFalse();
        await Assert.That((buffer.DiscardedFills, buffer.PublishedBatches)).IsEqualTo((1L, 0L));
    }

    [Test]
    public async Task ABufferDefinesOneProducerWhateverTheNames()
    {
        var buffer = new ObservationBuffer<int>();
        var other = new ObservationBuffer<int>();
        ObservationBody<int, int> body = (_, value, fill) =>
        {
            fill.Add(value);
            return default;
        };
        var eyes = buffer.DefineProducer("eyes", AccessSet.None, body);
        await Assert.That(() => buffer.DefineProducer("eyes", AccessSet.None, body)).Throws<SimulationException>();
        await Assert.That(() => buffer.DefineProducer("ears", AccessSet.None, body)).Throws<SimulationException>();

        // Equal names on different buffers are different producers, and neither touches the other's output.
        var twin = other.DefineProducer("eyes", AccessSet.None, body);
        var world = new SimulationWorld();
        world.Execute(eyes, 1);
        world.Execute(twin, 2);
        var read = Operation.Define<ObservationBuffer<int>, int>("read", AccessSet.None, (context, source) =>
        {
            using var batch = source.Take(context, SensoryOccurrence.Of(context));
            return batch[0];
        });
        await Assert.That((world.Execute(read, buffer), world.Execute(read, other))).IsEqualTo((1, 2));
    }

    [Test]
    public async Task SerialAndParallelFailuresLeaveTheSameObservations()
    {
        static string Run(ExecutionMode mode)
        {
            var world = new SimulationWorld();
            var clock = world.Coordinate();
            var taken = new List<string>();
            var buffers = Enumerable.Range(0, 3).Select(_ => new ObservationBuffer<long>()).ToArray();
            var sources = buffers.Select((buffer, i) => clock.AddFixedStep(
                buffer.DefineProducer<PeriodicTick>($"look-{i}", AccessSet.None, (_, tick, fill) =>
                {
                    fill.Add(tick.Due.Ticks + i);
                    var turn = (tick.Due.Ticks / Interval.Microseconds) + i;
                    return (turn % 3) switch
                    {
                        0 => throw new InvalidOperationException("sensor broke"),
                        1 => new CommitResult(CommitStatus.Rejected, 0, "unusable"),
                        _ => default,
                    };
                }),
                Interval, SimulationInstant.Zero)).ToArray<WorkSource>();
            clock.AddFixedStep(
                Operation.Define<PeriodicTick, CommitResult>("gather", AccessSet.None, (context, tick) =>
                {
                    foreach (var buffer in buffers)
                    {
                        using var batch = buffer.Take(context, new SensoryOccurrence(tick.Due));
                        foreach (var item in batch)
                        {
                            taken.Add($"{item}");
                        }
                    }

                    return default;
                }),
                Interval, SimulationInstant.Zero, sources);
            var target = SimulationInstant.Zero + SimulationDuration.FromSeconds(1);
            var faults = 0;
            while (clock.AdvanceTo(target, mode: mode).Status == AdvanceStatus.Faulted)
            {
                faults += clock.Acknowledge().Work.Count;
            }

            return $"{faults} faults; {string.Join(",", taken)}";
        }

        var serial = Run(ExecutionMode.Serial);
        await Assert.That(serial).Contains("11 faults");
        await Assert.That(Run(ExecutionMode.Parallel)).IsEqualTo(serial);
    }

    private static string Refused(ObservationBatch<long> batch)
    {
        try
        {
            _ = batch[0];
            return "read";
        }
        catch (SimulationException exception)
        {
            return exception.Code;
        }
    }

    private static string Refused(ObservationFill<long> fill)
    {
        try
        {
            fill.Add(-1);
            return "added";
        }
        catch (SimulationException exception)
        {
            return exception.Code;
        }
    }
}
