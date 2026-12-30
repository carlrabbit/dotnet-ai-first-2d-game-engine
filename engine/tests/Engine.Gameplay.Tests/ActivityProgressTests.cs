using Engine.Gameplay.Activities;

namespace Engine.Gameplay.Tests;

public sealed class ActivityProgressTests
{
    [Test]
    public async Task InvalidGraphsAreRefusedBeforeAnythingRuns()
    {
        string Code(Func<ActivityLab, ActivityDefinition<LabJob>> definition)
        {
            try
            {
                _ = new ActivityLab(definition);
                return "accepted";
            }
            catch (ActivityException refused)
            {
                return refused.Code;
            }
        }

        static ActivityDefinition<LabJob> Define(Action<ActivityBody<LabJob>> body) => Activity.Define("lab.job", body);
        static void Bump(ActivityBody<LabJob> body, ActivityLab lab) => body.Command(lab.Bump, static (actor, _) => actor);

        var codes = new[]
        {
            Code(_ => Define(_ => { })),
            Code(lab => Define(b => b.While(static _ => true, _ => { }))),
            Code(lab => Define(b => b.Fork(one => Bump(one, lab)))),
            Code(lab => Activity.Declare<LabJob>("lab.never")),
            Code(lab =>
            {
                var self = Activity.Declare<LabJob>("lab.self");
                return self.Define(b => b.Call(self, static (_, job) => job));
            }),
            Code(lab =>
            {
                var first = Activity.Declare<LabJob>("lab.first");
                var second = Activity.Define<LabJob>("lab.second", b => b.Call(first, static (_, job) => job));
                return first.Define(b => b.Call(second, static (_, job) => job));
            }),
            Code(lab => Define(b => b.Call(Activity.Declare<LabJob>("lab.missing"), static (_, job) => job))),
            // A command that writes cannot be a query.
            Code(lab => Define(b => b.Query(lab.Bump, static (actor, _) => actor, static (job, _) => job))),
            Code(lab => Define(b => b.WaitFor(ActivityCondition.Polled(lab.IsOpen, static (EntityId _, LabJob job) => job.Gate, SimulationDuration.Zero)))),
        };

        var lab = new ActivityLab(l => Define(b => Bump(b, l)));
        // Bound to the stores of another world.
        var foreign = Assert.Throws<SimulationException>(() => _ = new ActivityLab(_ => Define(b => Bump(b, lab))));
        var sealedRefusal = Assert.Throws<ActivityException>(() => lab.Group.Add(Define(b => Bump(b, lab))));

        await Assert.That(string.Join(' ', codes)).IsEqualTo(
            "activity.empty activity.empty activity.fork activity.undefined activity.recursive activity.recursive " +
            "activity.undefined activity.query activity.interval");
        await Assert.That((sealedRefusal.Code, foreign.Code)).IsEqualTo(("activity.sealed", "world.mismatch"));
    }

    [Test]
    public async Task EachStepCommitsOnceAndALateRefusalLeavesNothingBehind()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.work", b => b
            .Holding(l.Hold, static (actor, job) => new Held(actor, job.Gate, 1), l.Drop, static (actor, job) => new Held(actor, job.Gate, 1), held => held
                .While(static job => job.Count < job.Limit, loop => loop
                    .Wait(static (_, job) => job.Time)
                    .Command(l.Bump, static (actor, _) => actor)
                    .Query(l.Value, static (actor, _) => actor, static (job, value) => job with { Count = (int)value }))
                .Command(l.Bump, static (actor, _) => actor)
                .Command(l.Poison, static (actor, _) => actor))));
        var actor = lab.Actor();
        var gate = lab.NewGate();
        using var evidence = lab.Clock.World.Subscribe(
            new MutationFilter { Fields = [lab.Tallies.Field("Value")], Outcomes = true });

        lab.Start(actor, gate);
        lab.RunSeconds(10);
        var records = evidence.Drain();
        var changes = records.Where(r => r.Kind == MutationKind.Changed && r.Subject == actor)
            .Select(r => (r.Before<long>(), r.After<long>())).ToArray();
        var refused = records.Where(r => r.Kind == MutationKind.Rejected && r.Origin == "lab.advance").ToArray();
        var inspected = lab.Inspect(actor)!;

        await Assert.That(changes.SequenceEqual([(0L, 1L), (1L, 2L), (2L, 3L), (3L, 4L)])).IsTrue();
        await Assert.That(refused.Length).IsEqualTo(1);
        await Assert.That(lab.Of(actor)).IsEqualTo(new Tally(4, 0, 1));
        await Assert.That((inspected.Status, inspected.Reason, inspected.Blocker)).IsEqualTo((ActivityStatus.Failed, ActivityLab.Late, null));
        await Assert.That(inspected.FailedNode).IsEqualTo("lab.work/0.holding/body/2.lab.poison");
        await Assert.That(inspected.Obligations).IsEmpty();
        await Assert.That(lab.Group.Storage.Pending).IsEqualTo(0);
    }

    [Test]
    public async Task AGraphThatNeverWaitsIsBoundedWithinItsInstant()
    {
        var lab = new ActivityLab(
            l => Activity.Define<LabJob>("lab.spin", b => b
                .While(static _ => true, loop => loop.Command(l.Bump, static (actor, _) => actor))),
            transitionLimit: 8);
        var actor = lab.Actor();
        lab.Clock.SameInstantWaveLimit = 5;
        // Driving inside somebody's atomic scope, or without a request, does nothing.
        var nested = lab.Clock.Execute(
            Operation.Define<ActivityWake, CommitResult>("lab.nest", lab.Group.Advance.Access, (context, wake) =>
            {
                var result = default(CommitResult);
                context.Atomic(wake, (scope, w) =>
                {
                    result = lab.Group.Advance.Invoke(scope, w);
                    return Decision.Commit;
                });
                return result;
            }),
            new ActivityWake(actor, 0, 0));
        lab.Start(actor, lab.NewGate());
        var direct = lab.Clock.Execute(lab.Group.Advance, new ActivityWake(actor, 0, 0));
        var untouched = lab.Of(actor).Value;

        var bounded = lab.RunSeconds(1);
        var bumps = lab.Of(actor).Value;
        var cancelled = lab.Do(lab.Runtime.Cancel, actor);
        var after = lab.RunSeconds(1);

        await Assert.That((nested.Reason, direct.Reason, untouched)).IsEqualTo((ActivityRejection.Nested, ActivityRejection.Stale, 0L));
        await Assert.That((bounded.Status, bounded.Reached)).IsEqualTo((AdvanceStatus.SameInstantLimit, SimulationInstant.Zero));
        // Five activations of eight steps, half of which are the loop test.
        await Assert.That(bumps).IsEqualTo(20);
        await Assert.That(cancelled.IsCommitted).IsTrue();
        await Assert.That((after.Status, lab.Of(actor).Value)).IsEqualTo((AdvanceStatus.Reached, 20L));
    }

    [Test]
    public async Task SubactivitiesReuseSlotsAndForkedBranchesJoinAfterAll()
    {

        var lab = new ActivityLab(l =>
        {
            var inner = Activity.Define<LabJob>("lab.inner", b => b
                .Require(static job => job.Count == 0, "lab.slot-not-reset")
                .While(static job => job.Count < job.Limit, loop => loop
                    .Wait(static (_, job) => job.Time)
                    .Command(l.Bump, static (actor, _) => actor)
                    .Query(l.IsOpen, static (_, job) => job.Gate, static (job, _) => job with { Count = job.Count + 1 })));
            var outer = Activity.Define<LabJob>("lab.outer", b => b
                .Call(inner, static (_, job) => job with { Count = 0 }, static (job, sub) => job with { Seen = job.Seen + sub.Count }));
            return Activity.Define<LabJob>("lab.join", b => b
                .Call(outer, static (_, job) => job with { Limit = 1 }, static (job, sub) => job with { Seen = job.Seen + sub.Seen })
                .Fork(
                    left => left.Call(outer, static (_, job) => job with { Limit = 2, Seen = 0 }, static (job, sub) => job with { Seen = job.Seen + (10 * sub.Seen) }),
                    right => right.Call(outer, static (_, job) => job with { Limit = 5, Seen = 0 }, static (job, sub) => job with { Seen = job.Seen + (100 * sub.Seen) }))
                .Require(static job => job.Seen == 1 + 20 + 500, "lab.join-lost-a-result")
                .Command(l.Bump, static (actor, _) => actor));
        });
        var actor = lab.Actor();
        lab.Start(actor, lab.NewGate());

        lab.RunSeconds(1 + 2);
        var waiting = lab.Inspect(actor)!;
        lab.RunSeconds(3);
        var done = lab.Inspect(actor)!;
        var states = done.Bindings.Select(b => b.Store).Where(s => s.Contains(".state.")).Order(StringComparer.Ordinal).ToArray();


        // One branch is done and the parent waits for the other.
        await Assert.That(string.Join(' ', waiting.Branches.Select(b => b.Phase))).IsEqualTo("Joining Done Delay");
        await Assert.That((done.Status, done.Reason, lab.Of(actor).Value)).IsEqualTo((ActivityStatus.Completed, null, 9L));
        // Root, the outer call and its inner call, and a second pair for the simultaneous branch.
        await Assert.That(states.Length).IsEqualTo(5);
    }

    [Test]
    public async Task TheRegisteredGroupsCannotBeChangedFromOutside()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.one", b => b.Command(l.Bump, static (actor, _) => actor)));
        var view = (IList<ActivityGroup>)lab.Runtime.Groups;

        await Assert.That(() => view.Clear()).Throws<NotSupportedException>();
        await Assert.That(() => view[0] = lab.Group).Throws<NotSupportedException>();
        await Assert.That(lab.Runtime.Groups is List<ActivityGroup>).IsFalse();
        await Assert.That(lab.Runtime.Groups).IsSameReferenceAs(view);
    }
}
