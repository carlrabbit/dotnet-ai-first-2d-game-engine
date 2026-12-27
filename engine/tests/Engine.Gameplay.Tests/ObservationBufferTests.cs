using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Tests;

/// <summary>Hand over from evaluation to acquisition under the coordinator: once, matching, and never stale.</summary>
public sealed class ObservationBufferTests
{
    private static readonly SimulationDuration Interval = SimulationDuration.FromMilliseconds(100);

    private sealed class Relay
    {
        private readonly ObservationBuffer<long> _buffer = new(1);
        private readonly SimulationWorld _world = new();

        public Relay()
        {
            Log = _world.RegisterStore("log", new LedgerLayout(1, 1), 0L);
            Clock = _world.Coordinate();
            var produce = Clock.AddFixedStep(
                Operation.Define<PeriodicTick, CommitResult>("produce", AccessSet.None, (context, tick) =>
                {
                    using var fill = Buffer.Begin(context);
                    if (!fill.IsOpen)
                    {
                        return new CommitResult(CommitStatus.Rejected, 0, "pending");
                    }

                    fill.Add(tick.Due.Ticks);
                    fill.Add(tick.Due.Ticks + 1);
                    if (FailProducer)
                    {
                        throw new InvalidOperationException("sensor broke");
                    }

                    fill.Publish();
                    return default;
                }),
                Interval, SimulationInstant.Zero);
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
                        foreach (var item in batch.Items)
                        {
                            sum += item + 1;
                        }

                        var log = scope.Write(Log);
                        log.Set(new StockAddress(0, 0), log.Get(new StockAddress(0, 0)) + sum);
                        Consumed.Add(batch.Found ? batch.Items.Length : 0);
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

        public ObservationBuffer<long> Buffer => _buffer;

        public DenseStore<StockAddress, long> Log { get; }

        public SimulationCoordinator Clock { get; }

        public List<int> Consumed { get; } = [];

        public bool FailProducer { get; set; }

        public bool FailConsumer { get; set; }

        public bool FailBeforeTake { get; set; }

        public bool RejectConsumer { get; set; }

        public bool SecondTakeFound { get; private set; }

        public long Total => Clock.Execute(
            Operation.Define<int, long>("total", AccessSet.Of(Access.Read(Log)), (context, _) => context.Read(Log).Get(new StockAddress(0, 0))), 0);

        public AdvanceResult Step(int budget = int.MaxValue) => Clock.AdvanceTo(Next, budget);

        public SimulationInstant Next { get; set; }
    }

    [Test]
    public async Task ASuccessfulBatchIsConsumedOnceAndSurvivesBoundedAdvancement()
    {
        var relay = new Relay();
        var first = relay.Step(budget: 1);
        await Assert.That(first.Status).IsEqualTo(AdvanceStatus.BudgetExhausted);
        await Assert.That((relay.Buffer.HasPending, relay.Consumed.Count)).IsEqualTo((true, 0));

        await Assert.That(relay.Step(budget: 1).Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That((relay.Buffer.HasPending, relay.Consumed.Single(), relay.SecondTakeFound)).IsEqualTo((false, 2, false));
        await Assert.That(relay.Total).IsEqualTo(3); // (0 + 1) + (1 + 1)
    }

    [Test]
    public async Task AFailedEvaluationPublishesNothingAndTheNextOccurrenceIsClean()
    {
        var relay = new Relay { FailProducer = true };
        await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Faulted);
        await Assert.That((relay.Buffer.HasPending, relay.Buffer.DiscardedFills)).IsEqualTo((false, 1L));

        // The acquisition of that instant still runs after the fault is acknowledged and finds nothing.
        relay.Clock.Acknowledge();
        relay.FailProducer = false;
        await Assert.That(relay.Step().Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That(relay.Consumed.Single()).IsEqualTo(0);
        relay.Next = SimulationInstant.Zero + Interval;
        relay.Step();
        await Assert.That(relay.Consumed[^1]).IsEqualTo(2);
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
    public async Task PendingOutputIsNotOverwrittenAndRequestsAreToldApart()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var looks = clock.RegisterRequests<int>("look");
        var takes = clock.RegisterRequests<SensoryOccurrence>("take");
        var buffer = new ObservationBuffer<int>();
        var published = new List<SensoryOccurrence>();
        var results = new List<(bool Own, int Value)>();
        var look = Operation.Define<int, CommitResult>("look", AccessSet.Of(Access.Structure(takes)), (context, value) =>
        {
            using var fill = buffer.Begin(context);
            if (!fill.IsOpen)
            {
                return new CommitResult(CommitStatus.Rejected, 0, "pending");
            }

            fill.Add(value);
            var occurrence = SensoryOccurrence.Of(context);
            published.Add(occurrence);
            context.Write(takes).Schedule(context.Now, occurrence);
            fill.Publish();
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
            results.Add((batch.Found, batch.Found ? batch.Items[0] : 0));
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
    public async Task ABufferHasOneProducer()
    {
        var world = new SimulationWorld();
        var buffer = new ObservationBuffer<int>();
        Operation<int, int> Producer(string name) => Operation.Define<int, int>(name, AccessSet.None, (context, _) =>
        {
            using var fill = buffer.Begin(context);
            return fill.IsOpen ? 1 : 0;
        });
        world.Execute(Producer("eyes"), 0);
        await Assert.That(() => world.Execute(Producer("ears"), 0)).Throws<SimulationException>();
        await Assert.That(world.Execute(Producer("eyes"), 0)).IsEqualTo(1); // abandoned fills leave it free
    }
}
