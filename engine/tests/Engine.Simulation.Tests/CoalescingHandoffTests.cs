namespace Engine.Simulation.Tests;

public class CoalescingHandoffTests
{
    private const ulong Hungry = 1;
    private const ulong Threat = 2;

    private sealed class Channel
    {
        public Channel()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            Requests = new CoalescedRequests(Clock, "reconsider");
            var seen = world.RegisterComponent<long>("seen");
            var consume = Operation.Define<CoalescedRequest, CommitResult>(
                "consume",
                AccessSet.Union(Requests.TakeAccess, AccessSet.Of(Access.Structure(seen))),
                (context, request) => context.Atomic(request, (scope, delivered) =>
                {
                    if (!Requests.TryTake(scope, delivered, out var reasons))
                    {
                        return Decision.Commit;
                    }

                    if (Refuse)
                    {
                        return Decision.Reject("not now");
                    }

                    if (Fail)
                    {
                        throw new InvalidOperationException("consumer fault");
                    }

                    Delivered.Add((delivered.Generation, reasons, scope.Now));
                    return Decision.Commit;
                }));
            Clock.Handle(Requests.Queue, consume);
            Owner = Clock.Setup(c => c.CreateEntity());
        }

        public SimulationCoordinator Clock { get; }

        public CoalescedRequests Requests { get; }

        public EntityId Owner { get; }

        public bool Refuse { get; set; }

        public bool Fail { get; set; }

        public List<(long Generation, ulong Reasons, SimulationInstant At)> Delivered { get; } = [];

        public void Ask(ulong reasons, long microseconds) =>
            Clock.Setup(c => Requests.Request(c, Owner, reasons, c.Now + SimulationDuration.FromMicroseconds(microseconds)));

        public CoalescedEntry Entry => Clock.Setup(c => c.Read(Requests.Entries).Get(Owner));

        public AdvanceResult Run(long microseconds) => Clock.AdvanceBy(SimulationDuration.FromMicroseconds(microseconds));
    }

    [Test]
    public async Task Asks_merge_into_one_request_that_only_moves_earlier()
    {
        var channel = new Channel();
        channel.Ask(Hungry, 50);
        channel.Ask(Threat, 10);
        channel.Ask(Hungry, 100);
        await Assert.That(channel.Clock.Storage(channel.Requests.Queue).Pending).IsEqualTo(1);
        channel.Run(200);
        await Assert.That(channel.Delivered.Count).IsEqualTo(1);
        await Assert.That((channel.Delivered[0].Reasons, channel.Delivered[0].At.Ticks)).IsEqualTo((Hungry | Threat, 10L));

        // At the instant of consumption a new ask is a later delivery, not a loop.
        channel.Ask(Hungry, 0);
        channel.Run(1000);
        await Assert.That(channel.Delivered.Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_cancelled_or_superseded_delivery_takes_nothing()
    {
        var channel = new Channel();
        channel.Ask(Hungry, 5);
        channel.Clock.Setup(c => channel.Requests.Cancel(c, channel.Owner));
        channel.Ask(Threat, 5);
        var stale = channel.Clock.Setup(c => channel.Requests.TryTake(c, new(channel.Owner, 1), out _));
        await Assert.That(stale).IsFalse();
        channel.Run(10);
        await Assert.That(channel.Delivered.Single().Reasons).IsEqualTo(Threat);
    }

    [Test]
    public async Task A_refused_delivery_keeps_its_reasons_for_the_next_ask()
    {
        var channel = new Channel { Refuse = true };
        channel.Ask(Hungry, 0);
        channel.Run(10);
        await Assert.That((channel.Entry.Outstanding, channel.Entry.Reasons)).IsEqualTo((true, Hungry));
        channel.Refuse = false;
        channel.Ask(Threat, 0);
        channel.Run(10);
        await Assert.That(channel.Delivered.Single().Reasons).IsEqualTo(Hungry | Threat);
    }

    [Test]
    public async Task A_faulted_delivery_is_recovered_only_after_acknowledgment()
    {
        var channel = new Channel { Fail = true };
        channel.Ask(Hungry, 0);
        await Assert.That(channel.Run(10).Status).IsEqualTo(AdvanceStatus.Faulted);
        var failed = channel.Clock.Fault!.Work[0].Request;
        channel.Fail = false;
        var early = channel.Clock.Setup(c => channel.Requests.Recover(c, channel.Owner, failed));
        await Assert.That(early.Status).IsEqualTo(CommitStatus.Rejected);
        channel.Clock.Acknowledge();
        channel.Clock.Setup(c => channel.Requests.Recover(c, channel.Owner, failed));
        channel.Run(10);
        await Assert.That(channel.Delivered.Single().Reasons).IsEqualTo(Hungry);
        await Assert.That(() => channel.Clock.Setup(c => channel.Requests.Recover(c, channel.Owner, failed)))
            .Throws<SimulationException>();
    }

    private sealed class Pipe
    {
        public Pipe()
        {
            Pipeline = new(World, 2, 4);
        }

        public SimulationWorld World { get; } = new();

        public HandoffPipeline<long, int> Pipeline { get; }

        public T Run<T>(Func<SimContext, T> body) =>
            World.Execute(Operation.Define<int, T>("pipe", AccessSet.None, (c, _) => body(c)), 0, new ExecutionStamp(Now));

        public SimulationInstant Now { get; set; }

        public SlotTicket[] Dispatch() => Run(c =>
        {
            Pipeline.TryBegin(c, out var batch);
            Pipeline.TryAssign(batch, out var first);
            Pipeline.TryAssign(batch, out var second);
            return new[] { first, second };
        });

        public HandoffStatus Take(SlotTicket ticket) => Run(c => Pipeline.TryTake(c, ticket, out _, new int[4], out _));
    }

    [Test]
    public async Task A_result_is_offered_after_its_execution_succeeds_and_handed_out_once()
    {
        var pipe = new Pipe();
        var tickets = pipe.Dispatch();
        await Assert.That(pipe.Take(tickets[0])).IsEqualTo(HandoffStatus.Missing);
        await Assert.That(() => pipe.Run<int>(c =>
        {
            pipe.Pipeline.TryPublish(c, tickets[1], 1, [1]);
            throw new InvalidOperationException("producer fault");
        })).Throws<InvalidOperationException>();
        await Assert.That(pipe.Take(tickets[1])).IsEqualTo(HandoffStatus.Failed);

        await Assert.That(pipe.Run(c => pipe.Pipeline.TryPublish(c, tickets[0], 42, [3, 4]))).IsTrue();
        var taken = pipe.Run(c =>
        {
            var actions = new int[4];
            var status = pipe.Pipeline.TryTake(c, tickets[0], out var proposal, actions, out var count);
            return (status, proposal, count, actions[1]);
        });
        await Assert.That(taken).IsEqualTo((HandoffStatus.Taken, 42L, 2, 4));
        await Assert.That(pipe.Take(tickets[0])).IsEqualTo(HandoffStatus.Duplicate);
        await Assert.That(pipe.Pipeline.Measure().Leases).IsEqualTo(0);
    }

    [Test]
    public async Task One_batch_is_in_flight_and_a_new_instant_retires_what_was_not_taken()
    {
        var pipe = new Pipe();
        var tickets = pipe.Dispatch();
        pipe.Run(c => pipe.Pipeline.TryPublish(c, tickets[0], 1, [1]));
        await Assert.That(pipe.Run(c => pipe.Pipeline.TryBegin(c, out _))).IsFalse();
        pipe.Now = new SimulationInstant(1);
        await Assert.That(pipe.Take(tickets[0])).IsEqualTo(HandoffStatus.Stale);
        var next = pipe.Dispatch();
        await Assert.That(next[0].Batch).IsEqualTo(tickets[0].Batch + 1);
        await Assert.That(pipe.Take(tickets[0])).IsEqualTo(HandoffStatus.Stale);
        await Assert.That(pipe.Run(c => pipe.Pipeline.TryPublish(c, tickets[0], 1, [1]))).IsFalse();
        await Assert.That(pipe.Run(c => pipe.Pipeline.TryPublish(c, next[0], 1, new int[5]))).IsFalse();
    }
}
