using Engine.Gameplay.Examples;
using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Tests;

/// <summary>Shared and personal knowledge in ordinary relationship stores.</summary>
public sealed class KnowledgeTests
{
    private readonly record struct Fact(int Value) : IComparable<Fact>
    {
        public int CompareTo(Fact other) => Value.CompareTo(other.Value);
    }

    private readonly record struct Subject(EntityId Entity);

    private sealed class Lab
    {
        public Lab()
        {
            Members = World.RegisterRelationship<EntityId, EntityId, Membership>("member", EndpointPolicy.Live, EndpointPolicy.Live);
            Shared = World.RegisterRelationship<EntityId, Subject, Known<Fact>>("shared", EndpointPolicy.Live, EndpointPolicy.Domain);
            Personal = World.RegisterRelationship<EntityId, Subject, Known<Fact>>("personal", EndpointPolicy.Live, EndpointPolicy.Domain);
        }

        public SimulationWorld World { get; } = new();

        public RelationshipStore<EntityId, EntityId, Membership> Members { get; }

        public RelationshipStore<EntityId, Subject, Known<Fact>> Shared { get; }

        public RelationshipStore<EntityId, Subject, Known<Fact>> Personal { get; }

        public T Run<T>(Func<Lab, SimContext, T> body, long at = 1000) => World.Execute(
            Operation.Define<Lab, T>("lab", AccessSet.Exclusive, (context, lab) => body(lab, context)), this, ExecutionStamp.AtTick(at));

        public EntityId Spawn() => Run((_, context) => context.CreateEntity(), 0);

        public bool Destroy(EntityId id) => Run((_, context) => context.DestroyEntity(id));

        public Acquisition Learn(EntityId who, Subject what, Known<Fact> observed, long at = 1000) =>
            Run((lab, context) => Knowledge.Acquire(context, lab.Personal, who, what, observed), at);

        public Known<Fact>? Recall(EntityId who, Subject what) => Run<Known<Fact>?>(
            (lab, context) => context.Read(lab.Personal).TryGet(who, what, out var known) ? known : null);
    }

    private static Known<Fact> Seen(int value, long at, byte precedence = 1, KnowledgePresence presence = KnowledgePresence.Present) =>
        new(new Fact(value), new SimulationInstant(at), precedence, presence);

    [Test]
    public async Task ObserversKeepTheirOwnKnowledgeAndOnlyWhatTheyAcquired()
    {
        var lab = new Lab();
        var (first, second, thing) = (lab.Spawn(), lab.Spawn(), lab.Spawn());
        var subject = new Subject(thing);

        await Assert.That(lab.Learn(first, subject, Seen(1, 10))).IsEqualTo(Acquisition.Added);
        await Assert.That(lab.Recall(second, subject)).IsNull();
        await Assert.That(lab.Learn(second, subject, Seen(2, 20))).IsEqualTo(Acquisition.Added);
        await Assert.That(lab.Recall(first, subject)!.Value.Fact.Value).IsEqualTo(1);

        // Knowledge dies with whoever held it.
        lab.Destroy(second);
        await Assert.That(lab.Run((l, c) => c.Read(l.Personal).Count)).IsEqualTo(1);
        await Assert.That(lab.Learn(second, subject, Seen(3, 30))).IsEqualTo(Acquisition.RecipientGone);
        await Assert.That(lab.Learn(default, subject, Seen(3, 30))).IsEqualTo(Acquisition.RecipientGone);
    }

    [Test]
    public async Task OlderObservationsAreRefusedAndTiesFollowAuthoredOrderNotArrival()
    {
        // Sight (3) over hearing (1) at one instant; then presence over absence; then the fact's own order.
        Known<Fact>[] tied =
        [
            Seen(5, 100, 1), Seen(9, 100, 1), Seen(1, 100, 3), Seen(2, 100, 3), Seen(0, 100, 3, KnowledgePresence.Absent), Seen(7, 90, 9),
        ];
        var random = new Random(3);
        for (var trial = 0; trial < 30; trial++)
        {
            var lab = new Lab();
            var who = lab.Spawn();
            var subject = new Subject(who);
            foreach (var observed in tied.OrderBy(_ => random.Next()))
            {
                lab.Learn(who, subject, observed);
            }

            await Assert.That(lab.Recall(who, subject)).IsEqualTo(Seen(2, 100, 3));
        }

        var single = new Lab();
        var me = single.Spawn();
        single.Learn(me, new Subject(me), Seen(1, 100));
        await Assert.That(single.Learn(me, new Subject(me), Seen(1, 100))).IsEqualTo(Acquisition.Unchanged);
        await Assert.That(single.Learn(me, new Subject(me), Seen(2, 99, 200))).IsEqualTo(Acquisition.Outdated);
        await Assert.That(single.Learn(me, new Subject(me), Seen(1, 101))).IsEqualTo(Acquisition.Revised);
        await Assert.That(() => single.Learn(me, new Subject(me), Seen(1, 1001))).Throws<SimulationException>();
        await Assert.That(() => single.Learn(me, new Subject(me), Seen(1, 500, presence: default))).Throws<SimulationException>();
    }

    [Test]
    public async Task FactsOfADestroyedSubjectAreAcquiredAndKeptApartFromItsSlotsNextTenant()
    {
        var lab = new Lab();
        var (observer, thing) = (lab.Spawn(), lab.Spawn());
        var captured = Seen(4, 10); // taken while the thing existed
        lab.Destroy(thing);
        var successor = lab.Spawn();
        await Assert.That(successor.Index).IsEqualTo(thing.Index);
        await Assert.That(successor).IsNotEqualTo(thing);

        // The first acquisition happens after destruction and slot reuse.
        await Assert.That(lab.Learn(observer, new Subject(thing), captured)).IsEqualTo(Acquisition.Added);
        await Assert.That(lab.Recall(observer, new Subject(thing))!.Value.Presence).IsEqualTo(KnowledgePresence.Present);
        await Assert.That(lab.Recall(observer, new Subject(successor))).IsNull();

        // Only an observation says that it is gone, and it names when.
        await Assert.That(lab.Learn(observer, new Subject(thing), Seen(4, 500, presence: KnowledgePresence.Absent))).IsEqualTo(Acquisition.Revised);
        await Assert.That(lab.Recall(observer, new Subject(thing))).IsEqualTo(Seen(4, 500, presence: KnowledgePresence.Absent));
    }

    [Test]
    public async Task SharedKnowledgeIsHeldOnceAndReachedThroughCurrentMembership()
    {
        var lab = new Lab();
        var (settlement, scout, newcomer, facility) = (lab.Spawn(), lab.Spawn(), lab.Spawn(), lab.Spawn());
        Acquisition Report(EntityId by, Known<Fact> observed) => lab.Run((l, c) =>
            Knowledge.Contribute(c, l.Shared, l.Members, by, settlement, new Subject(facility), observed));
        int Visible(EntityId who) => lab.Run((l, c) =>
        {
            var found = 0;
            foreach (var membership in c.Read(l.Members).From(who))
            {
                found += c.Read(l.Shared).From(membership.Target).Count;
            }

            return found;
        });
        void Grant(EntityId who) => lab.Run((l, c) => c.Write(l.Members).Add(who, settlement, new Membership(0)));

        await Assert.That(Report(scout, Seen(1, 10))).IsEqualTo(Acquisition.NotMember);
        Grant(scout);
        await Assert.That(Report(scout, Seen(1, 10))).IsEqualTo(Acquisition.Added);
        await Assert.That(Visible(newcomer)).IsEqualTo(0);
        Grant(newcomer);
        await Assert.That(Visible(newcomer)).IsEqualTo(1);
        lab.Run((l, c) => c.Write(l.Members).Remove(newcomer, settlement));
        await Assert.That(Visible(newcomer)).IsEqualTo(0);
        await Assert.That(lab.Run((l, c) => c.Read(l.Shared).Count)).IsEqualTo(1);

        // Membership as it is when acquiring decides, not as it was when observing.
        lab.Run((l, c) => c.Write(l.Members).Remove(scout, settlement));
        await Assert.That(Report(scout, Seen(2, 20))).IsEqualTo(Acquisition.NotMember);
        lab.Destroy(scout);
        await Assert.That(Report(scout, Seen(2, 20))).IsEqualTo(Acquisition.RecipientGone);
        lab.Destroy(settlement);
        await Assert.That(lab.Run((l, c) => c.Read(l.Shared).Count)).IsEqualTo(0);
    }

    [Test]
    public async Task AFailedComposedUpdatePublishesNoKnowledge()
    {
        var lab = new Lab();
        var (who, other) = (lab.Spawn(), lab.Spawn());
        lab.Learn(who, new Subject(who), Seen(1, 10));

        var result = lab.Run((l, c) => c.Atomic(0, (scope, _) =>
        {
            Knowledge.Acquire(scope, l.Personal, who, new Subject(who), Seen(2, 20));
            Knowledge.Acquire(scope, l.Personal, who, new Subject(other), Seen(3, 20));
            return Decision.Reject("something else failed");
        }));
        await Assert.That(result.IsCommitted).IsFalse();
        await Assert.That(() => lab.Run((l, c) => c.Atomic(0, (scope, _) =>
        {
            Knowledge.Acquire(scope, l.Personal, who, new Subject(other), Seen(3, 20));
            Knowledge.Acquire(scope, l.Personal, who, new Subject(who), Seen(2, 5000)); // from the future
            return Decision.Commit;
        }))).Throws<SimulationException>();

        await Assert.That(lab.Recall(who, new Subject(who))).IsEqualTo(Seen(1, 10));
        await Assert.That(lab.Recall(who, new Subject(other))).IsNull();
    }
}
