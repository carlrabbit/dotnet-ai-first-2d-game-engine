namespace Engine.Simulation.Tests;

public class HandoffPipelineIntegrationTests
{
    private readonly record struct Slot(SlotTicket Ticket, int Index);

    // Three producers publish into their own slots; consumers commit one at a time, in dispatch order.
    private sealed class Cohort
    {
        public const int Count = 3;

        public Cohort()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            Pipeline = new HandoffPipeline<int, int>(world, Count, 2);
            Total = world.RegisterComponent<long>("total");
            Producers = Clock.RegisterRequests<Slot>("produce");
            Consumers = Clock.RegisterRequests<Slot>("consume");
            Owner = Clock.Setup(context =>
            {
                var id = context.CreateEntity();
                context.Write(Total).Add(id, 0);
                return id;
            });

            var produce = Clock.Handle(Producers, Operation.Define<Slot, CommitResult>("produce", AccessSet.None, (context, slot) =>
            {
                Pipeline.TryPublish(context, slot.Ticket, slot.Index + 1, [slot.Index]);
                if (slot.Index == FailingProducer)
                {
                    throw new InvalidOperationException("producer fault");
                }

                return new(CommitStatus.NoChange, 0, null);
            }));
            Clock.Handle(
                Consumers,
                Operation.Define<Slot, CommitResult>("consume", AccessSet.Of(Access.Write(Total)), (outer, request) => outer.Atomic(request, (context, slot) =>
                {
                    var status = Pipeline.TryTake(context, slot.Ticket, out var proposal, new int[2], out _);
                    Seen.Add((slot.Index, status));
                    if (status != HandoffStatus.Taken)
                    {
                        return Decision.Commit;
                    }

                    if (slot.Index == RefusedConsumer)
                    {
                        return Decision.Reject("no");
                    }

                    if (slot.Index == FailingConsumer)
                    {
                        throw new InvalidOperationException("consumer fault");
                    }

                    var total = context.Write(Total);
                    total.Set(Owner, (total.Get(Owner) * 10) + proposal);
                    return Decision.Commit;
                })),
                produce);
        }

        public SimulationCoordinator Clock { get; }

        public HandoffPipeline<int, int> Pipeline { get; }

        public ComponentStore<long> Total { get; }

        public RequestQueue<Slot> Producers { get; }

        public RequestQueue<Slot> Consumers { get; }

        public EntityId Owner { get; }

        public int FailingProducer { get; set; } = -1;

        public int RefusedConsumer { get; set; } = -1;

        public int FailingConsumer { get; set; } = -1;

        public List<(int, HandoffStatus)> Seen { get; } = [];

        public long Value => Clock.Setup(context => context.Read(Total).Get(Owner));

        public void Dispatch() => Clock.Setup(context =>
        {
            if (!Pipeline.TryBegin(context, out var batch))
            {
                throw new InvalidOperationException("the earlier batch is still in flight");
            }

            for (var i = 0; i < Count; i++)
            {
                Pipeline.TryAssign(batch, out var ticket);
                context.Write(Producers).Schedule(context.Now, new Slot(ticket, i));
                context.Write(Consumers).Schedule(context.Now, new Slot(ticket, i));
            }

            return true;
        });

        // Runs the current instant to its end, acknowledging any fault.
        public int Settle(int budget = int.MaxValue, ExecutionMode mode = ExecutionMode.Parallel)
        {
            var faults = 0;
            for (var i = 0; i < 100; i++)
            {
                var result = Clock.AdvanceBy(SimulationDuration.Zero, budget, mode);
                if (result.Status == AdvanceStatus.Faulted)
                {
                    faults++;
                    Clock.Acknowledge();
                }
                else if (result.Status == AdvanceStatus.Reached)
                {
                    return faults;
                }
            }

            throw new InvalidOperationException("The instant never settled.");
        }
    }

    [Test]
    [Arguments(int.MaxValue, ExecutionMode.Parallel)]
    [Arguments(int.MaxValue, ExecutionMode.Serial)]
    [Arguments(1, ExecutionMode.Parallel)]
    public async Task Consumers_commit_in_dispatch_order_after_every_producer(int budget, ExecutionMode mode)
    {
        var cohort = new Cohort();
        cohort.Dispatch();
        cohort.Settle(budget, mode);
        await Assert.That(cohort.Value).IsEqualTo(123);
        await Assert.That(cohort.Pipeline.Measure().Leases).IsEqualTo(0);
    }

    [Test]
    public async Task A_refused_slot_does_not_undo_its_neighbours()
    {
        var cohort = new Cohort { RefusedConsumer = 1 };
        cohort.Dispatch();
        cohort.Settle();
        await Assert.That(cohort.Value).IsEqualTo(13);
    }

    [Test]
    public async Task A_producer_fault_leaves_its_slot_failed_and_the_others_usable()
    {
        var cohort = new Cohort { FailingProducer = 1 };
        cohort.Dispatch();
        await Assert.That(cohort.Settle()).IsEqualTo(1);
        await Assert.That(cohort.Value).IsEqualTo(13);
        await Assert.That(cohort.Seen).Contains((1, HandoffStatus.Failed));
        await Assert.That(cohort.Pipeline.Measure().Leases).IsEqualTo(0);
    }

    [Test]
    public async Task A_consumer_fault_keeps_earlier_commits_and_a_new_batch_recovers()
    {
        var cohort = new Cohort { FailingConsumer = 1 };
        cohort.Dispatch();
        await Assert.That(cohort.Settle()).IsEqualTo(1);
        await Assert.That(cohort.Value).IsEqualTo(13);
        await Assert.That(cohort.Pipeline.Measure().Leases).IsEqualTo(0);
        cohort.FailingConsumer = -1;
        cohort.Clock.AdvanceBy(SimulationDuration.FromMicroseconds(1));
        cohort.Dispatch();
        cohort.Settle();
        await Assert.That(cohort.Value).IsEqualTo(13123);
    }

    [Test]
    [NotInParallel]
    public async Task A_warmed_batch_of_publish_and_take_allocates_nothing()
    {
        var world = new SimulationWorld();
        var pipeline = new HandoffPipeline<int, int>(world, 4, 2);
        var actions = new int[2];
        var work = Operation.Define<int, bool>("hand", AccessSet.None, (context, _) =>
        {
            pipeline.TryBegin(context, out var batch);
            pipeline.TryAssign(batch, out var ticket);
            pipeline.TryPublish(context, ticket, 1, actions);
            return pipeline.TryTake(context, ticket, out var proposal, actions, out var count) == HandoffStatus.Taken;
        });
        var least = long.MaxValue;
        for (var round = 0; round < 6; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < 200; i++)
            {
                world.Execute(work, 0);
            }

            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsEqualTo(0);
    }
}
