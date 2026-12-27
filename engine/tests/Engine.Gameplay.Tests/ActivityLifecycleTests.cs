using Engine.Gameplay.Activities;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

public sealed class ActivityLifecycleTests
{
    private static ActivityDefinition<LabJob> DelayThenBump(ActivityLab l) => Activity.Define<LabJob>("lab.delay", b => b
        .Wait(static (_, job) => job.Time)
        .Command(l.Bump, static (actor, _) => actor));

    [Test]
    public async Task WakeupsOfCancelledRestartedAndDestroyedActivitiesHaveNoEffect()
    {
        var lab = new ActivityLab(DelayThenBump);
        var gate = lab.NewGate();
        var actor = lab.Actor();
        lab.Start(actor, gate, seconds: 5);
        var busy = lab.Start(actor, gate).Reason;
        lab.RunSeconds(2);
        lab.Do(lab.Runtime.Cancel, actor);
        var idle = lab.Do(lab.Runtime.Cancel, actor).Reason;
        lab.Start(actor, gate, seconds: 5);
        lab.RunSeconds(3);
        var old = lab.Of(actor).Value;
        lab.RunSeconds(2);
        var restarted = (lab.Of(actor).Value, lab.Status(actor), lab.Inspect(actor)!.Run);

        var doomed = lab.Actor();
        lab.Start(doomed, gate, seconds: 5);
        var refused = lab.Do(lab.Runtime.RemoveActor, doomed).Reason;
        // Trusted low level destruction is not gameplay removal; the wakeup it leaves must still be harmless.
        lab.Clock.Setup(context => context.DestroyEntity(doomed));
        var reused = lab.Actor();
        var run = lab.RunSeconds(10);

        await Assert.That((busy, idle, old)).IsEqualTo((ActivityRejection.Busy, ActivityRejection.Inactive, 0L));
        await Assert.That(restarted).IsEqualTo((1L, ActivityStatus.Completed, 2u));
        await Assert.That(refused).IsEqualTo(ActivityRejection.Active);
        await Assert.That(reused.Index).IsEqualTo(doomed.Index);
        await Assert.That((run.Dispatched, run.Rejected, lab.Of(reused).Value, lab.Status(reused))).IsEqualTo((1, 1, 0L, ActivityStatus.None));
    }

    [Test]
    public async Task AFailedBranchCancelsItsSiblingsAndReleasesInReverseOrder()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.fork", b => b
            .Holding(l.Hold, static (actor, job) => new Held(actor, job.Gate, 1), l.Drop, static (actor, job) => new Held(actor, job.Gate, 1), outer => outer
                .Holding(l.Hold, static (actor, job) => new Held(actor, job.Gate, 2), l.Drop, static (actor, job) => new Held(actor, job.Gate, 2), inner => inner
                    .Fork(
                        waits => waits.WaitFor(l.GateOpen()).Command(l.Bump, static (actor, _) => actor),
                        sleeps => sleeps.Wait(static (_, _) => SimulationDuration.FromSeconds(100)).Command(l.Bump, static (actor, _) => actor),
                        fails => fails.Wait(static (_, job) => job.Time).Command(l.Poison, static (actor, _) => actor))))));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();
        var held = lab.Inspect(actor)!;
        lab.RunSeconds(1);
        var failed = lab.Inspect(actor)!;
        var after = lab.RunSeconds(200);

        await Assert.That((held.Obligations.Length, lab.State(gate).Listener.IsNone)).IsEqualTo((2, true));
        await Assert.That((failed.Status, failed.Reason, failed.Obligations.Length)).IsEqualTo((ActivityStatus.Failed, ActivityLab.Late, 0));
        await Assert.That(lab.Of(actor)).IsEqualTo(new Tally(0, 0, 21));
        await Assert.That((after.Dispatched, lab.Group.Storage.Pending)).IsEqualTo((0, 0));
    }

    [Test]
    public async Task RefusedCleanupKeepsTheObligationAndTheActor()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.claim", b => b
            .Holding(l.Hold, static (actor, job) => new Held(actor, job.Gate, 1), l.Drop, static (actor, job) => new Held(actor, job.Gate, 1), held => held
                .Wait(static (_, job) => job.Time))
            .Command(l.Bump, static (actor, _) => actor)));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate, seconds: 5);
        lab.Run();
        lab.Change(gate, g => g with { RefuseRelease = true });
        lab.Do(lab.Runtime.Cancel, actor);
        lab.Run();
        var blocked = lab.Inspect(actor)!;
        var removal = lab.Do(lab.Runtime.RemoveActor, actor).Reason;
        var another = lab.Start(actor, gate).Reason;
        var resumed = lab.Do(lab.Runtime.Suspend, actor).Reason;
        lab.Do(lab.Runtime.Retry, actor);
        lab.Run();
        var stillBlocked = lab.Status(actor);
        lab.Change(gate, g => g with { RefuseRelease = false });
        lab.Do(lab.Runtime.Retry, actor);
        lab.Run();
        var settled = (lab.Status(actor), lab.Of(actor).Holds, lab.Of(actor).Value);
        var terminal = lab.Inspect(actor)!;
        var removed = lab.Do(lab.Runtime.RemoveActor, actor);

        // The same refusal at the normal end of the scope blocks the branch; it does not fail the activity.
        var second = lab.Actor();
        lab.Change(gate, g => g with { RefuseRelease = true });
        lab.Start(second, gate);
        lab.RunSeconds(2);
        var stuck = lab.Inspect(second)!;
        lab.Change(gate, g => g with { RefuseRelease = false });
        lab.Do(lab.Runtime.Retry, second);
        lab.Run();

        await Assert.That((blocked.Status, blocked.Outcome, blocked.Blocker, blocked.Obligations.Length, blocked.CleanupPending))
            .IsEqualTo((ActivityStatus.Ending, ActivityStatus.Cancelled, ActivityLab.Refused, 1, false));
        await Assert.That((removal, another, resumed, stillBlocked))
            .IsEqualTo((ActivityRejection.Obligations, ActivityRejection.Busy, ActivityRejection.NotRunning, ActivityStatus.Ending));
        await Assert.That(settled).IsEqualTo((ActivityStatus.Cancelled, 0L, 0L));
        await Assert.That(terminal.Blocker).IsNull();
        await Assert.That((removed.IsCommitted, lab.Clock.World.EntityCount)).IsEqualTo((true, 2));
        await Assert.That((stuck.Status, stuck.Blocker, stuck.Branches[0].Phase))
            .IsEqualTo((ActivityStatus.Running, ActivityLab.Refused, BranchPhase.Blocked));
        await Assert.That((lab.Status(second), lab.Of(second).Holds, lab.Of(second).Value)).IsEqualTo((ActivityStatus.Completed, 0L, 1L));
    }

    /// <summary>Holds 1 to <paramref name="depth"/> nested, so that release order reads off the trail.</summary>
    private static void Nest(ActivityLab l, ActivityBody<LabJob> body, int level, int depth, Action<ActivityBody<LabJob>> inner)
    {
        if (level > depth)
        {
            inner(body);
            return;
        }

        body.Holding(l.Hold, (actor, job) => new Held(actor, job.Gate, level), l.Drop, (actor, job) => new Held(actor, job.Gate, level), held => Nest(l, held, level + 1, depth, inner));
    }

    [Test]
    public async Task CleanupBeyondTheBudgetYieldsAndSurvivesRefusalAndFault()
    {
        var lab = new ActivityLab(
            l => Activity.Define<LabJob>("lab.many", b => Nest(l, b, 1, 5, inner => inner.Wait(static (_, job) => job.Time))),
            transitionLimit: 2);
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate, seconds: 100);
        lab.Run();
        lab.Do(lab.Runtime.Cancel, actor);

        lab.Clock.AdvanceBy(default, budget: 1);
        var partial = lab.Inspect(actor)!;
        var first = lab.Of(actor).Trail;

        lab.Change(gate, g => g with { RefuseRelease = true });
        lab.Run();
        var blocked = lab.Inspect(actor)!;
        lab.Change(gate, g => g with { RefuseRelease = false, Explode = true });
        lab.Do(lab.Runtime.Retry, actor);
        var faulted = lab.Run();
        lab.Clock.Acknowledge();
        lab.Change(gate, g => g with { Explode = false });
        var recovered = lab.Runtime.Recover(actor);
        var duplicate = lab.Runtime.Recover(actor).Reason;
        var rest = lab.Run();
        var settled = lab.Inspect(actor)!;

        await Assert.That((partial.Status, partial.Obligations.Length, partial.CleanupPending, first))
            .IsEqualTo((ActivityStatus.Ending, 3, true, 54L));
        await Assert.That((blocked.Status, blocked.Blocker, blocked.Obligations.Length))
            .IsEqualTo((ActivityStatus.Ending, ActivityLab.Refused, 3));
        await Assert.That((faulted.Status, recovered.IsCommitted, duplicate))
            .IsEqualTo((AdvanceStatus.Faulted, true, ActivityRejection.NotRecoverable));
        await Assert.That((rest.Dispatched, settled.Status, settled.Obligations.Length, settled.Blocker))
            .IsEqualTo((2, ActivityStatus.Cancelled, 0, (string?)null));
        await Assert.That(lab.Of(actor)).IsEqualTo(new Tally(0, 0, 54321));
        await Assert.That(lab.Group.Storage.Pending).IsEqualTo(0);
    }

    [Test]
    public async Task FailureTriggeredCleanupSharesTheActivationBudget()
    {
        var lab = new ActivityLab(
            l => Activity.Define<LabJob>("lab.doomed", b => Nest(l, b, 1, 5, inner => inner
                .Wait(static (_, job) => job.Time)
                .Command(l.Poison, static (actor, _) => actor))),
            transitionLimit: 3);
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();

        // Passing the delay and the refused step take two of three; one release is left.
        lab.Clock.AdvanceBy(Seconds(1), budget: 1);
        var one = (lab.Status(actor), lab.Of(actor).Trail);
        lab.Clock.AdvanceBy(default, budget: 1);
        var four = (lab.Status(actor), lab.Of(actor).Trail);
        lab.Run();
        var settled = lab.Inspect(actor)!;

        await Assert.That(one).IsEqualTo((ActivityStatus.Ending, 5L));
        await Assert.That(four).IsEqualTo((ActivityStatus.Ending, 5432L));
        await Assert.That((settled.Status, settled.Reason, settled.Blocker)).IsEqualTo((ActivityStatus.Failed, ActivityLab.Late, (string?)null));
        await Assert.That(lab.Of(actor)).IsEqualTo(new Tally(0, 0, 54321));
    }

    [Test]
    public async Task AFaultKeepsCommittedStepsAndRecoveryDoesNotRepeatThem()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.fault", b => b
            .Command(l.Bump, static (actor, _) => actor)
            .Command(l.Explode, static (actor, job) => (actor, job.Gate))
            .Command(l.Bump, static (actor, _) => actor)));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Change(gate, g => g with { Explode = true });
        lab.Start(actor, gate);

        var faulted = lab.Run();
        var unacknowledged = lab.Runtime.Recover(actor).Reason;
        lab.Clock.Acknowledge();
        var idle = lab.RunSeconds(10);
        var kept = (lab.Of(actor).Value, lab.Inspect(actor)!.Branches[0]);
        lab.Change(gate, g => g with { Explode = false });
        var recovered = lab.Runtime.Recover(actor);
        var duplicate = lab.Runtime.Recover(actor).Reason;
        var run = lab.Run();

        await Assert.That((faulted.Status, unacknowledged)).IsEqualTo((AdvanceStatus.Faulted, ActivityRejection.Faulted));
        await Assert.That((idle.Dispatched, kept.Value, kept.Item2.WakePending)).IsEqualTo((0, 1L, false));
        await Assert.That(kept.Item2.Node).IsEqualTo("lab.fault/1.lab.explode");
        await Assert.That((recovered.IsCommitted, duplicate)).IsEqualTo((true, ActivityRejection.NotRecoverable));
        await Assert.That((run.Dispatched, lab.Status(actor), lab.Of(actor).Value)).IsEqualTo((1, ActivityStatus.Completed, 12L));
    }
}
