using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class CommitmentTests
{
    private static readonly Job[] Three = [new(1, 1), new(2, 1), new(3, 1)];

    [Test]
    public async Task A_three_step_plan_runs_across_instants_and_completes()
    {
        var shop = new Workshop();
        var accepted = shop.Propose(Three);
        await Assert.That(accepted.Outcome).IsEqualTo(CommitmentOutcome.Accepted);
        shop.Run(1.5);
        await Assert.That(shop.Header.Cursor).IsEqualTo(1);
        var inspection = shop.Clock.Execute(shop.Plans.Inspect, shop.Actor)!;
        await Assert.That(inspection.Actions).IsEquivalentTo(Three);
        shop.Run(5);
        await Assert.That((shop.Header.Status, shop.Header.Cursor, shop.Header.Revision))
            .IsEqualTo((PlanStatus.Completed, 3, 1L));
        await Assert.That(shop.Held).IsEqualTo(0);
        await Assert.That(shop.Status).IsEqualTo(ActivityStatus.Completed);
    }

    [Test]
    public async Task Obsolete_and_refused_proposals_leave_plan_and_activity_as_they_were()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        var stale = shop.Clock.Execute(shop.Commitment.Commit, new(shop.Actor, 0, 0, 1, new Job[] { new(9, 1) }));
        await Assert.That(stale.Outcome).IsEqualTo(CommitmentOutcome.Obsolete);
        shop.Change(s => s with { ForbiddenTool = 9 });
        var refused = shop.Propose(new Job(9, 1));
        await Assert.That((refused.Outcome, refused.Reason)).IsEqualTo((CommitmentOutcome.Refused, Workshop.Forbidden));
        await Assert.That((shop.Header.Revision, shop.Header.Status, shop.Status))
            .IsEqualTo((1L, PlanStatus.Active, ActivityStatus.Running));
        shop.Run(5);
        await Assert.That(shop.Header.Status).IsEqualTo(PlanStatus.Completed);
    }

    [Test]
    public async Task A_replacement_waits_for_delayed_cleanup_and_nothing_starts_past_it()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        shop.Run(0.5);
        shop.Change(s => s with { RefuseRelease = true });
        var deferred = shop.Propose(new Job(7, 1));
        await Assert.That(deferred.Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        await Assert.That(shop.Status).IsEqualTo(ActivityStatus.Ending);
        shop.Run(1);
        await Assert.That(shop.Pending.Outstanding).IsTrue();
        var direct = shop.Clock.Execute(shop.Work.Start, new(shop.Actor, new Job(8, 1)));
        await Assert.That(direct.Reason).IsEqualTo(ActivityRejection.Pending);

        var again = shop.Propose(new Job(6, 1));
        await Assert.That(again.Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        await Assert.That((shop.Pending.Revision, shop.Pending.Correlation)).IsEqualTo((2L, 3L - 0));

        shop.Change(s => s with { RefuseRelease = false });
        shop.Clock.Execute(shop.Runtime.Retry, shop.Actor);
        shop.Run(0);
        await Assert.That(shop.Pending.Outstanding).IsFalse();
        await Assert.That((shop.Status, shop.Held)).IsEqualTo((ActivityStatus.Running, 1));
        shop.Run(2);
        await Assert.That((shop.Header.Status, shop.Header.Revision, shop.Held)).IsEqualTo((PlanStatus.Completed, 3L, 0));
    }

    [Test]
    public async Task A_change_that_invalidates_the_pending_action_discards_it_and_the_plan()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        shop.Run(0.5);
        shop.Change(s => s with { RefuseRelease = true });
        await Assert.That(shop.Propose(new Job(7, 1)).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        shop.Run(0);
        shop.Change(s => s with { RefuseRelease = false, ForbiddenTool = 7 });
        shop.Clock.Execute(shop.Runtime.Retry, shop.Actor);
        shop.Run(1);
        await Assert.That(shop.Pending.Outstanding).IsFalse();
        await Assert.That((shop.Header.Status, shop.Status, shop.Held))
            .IsEqualTo((PlanStatus.Invalidated, ActivityStatus.Cancelled, 0));
    }

    [Test]
    public async Task An_interruption_invalidates_the_plan_and_a_repeated_notice_changes_nothing()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        var run = shop.Header.Run;
        shop.Clock.Execute(shop.Runtime.Cancel, shop.Actor);
        shop.Run(1);
        await Assert.That(shop.Header.Status).IsEqualTo(PlanStatus.Invalidated);
        await Assert.That(shop.Propose(Three).Outcome).IsEqualTo(CommitmentOutcome.Accepted);

        // The notice of the interrupted run arrives again after a new plan was committed.
        var stale = new ActivityNotice(
            shop.Group.Index, shop.Actor, run, ActivityNoticeKind.Terminated, ActivityStatus.Completed, 1, shop.Clock.Now);
        await Assert.That(shop.Clock.Execute(shop.Commitment.OnNotice, stale).Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That((shop.Header.Revision, shop.Header.Cursor)).IsEqualTo((2L, 0));
    }

    [Test]
    public async Task A_refused_following_step_invalidates_the_plan_after_its_finished_step()
    {
        var shop = new Workshop();
        shop.Change(s => s with { ForbiddenTool = 2 });
        shop.Propose(Three);
        shop.Run(3);
        await Assert.That((shop.Header.Status, shop.Status)).IsEqualTo((PlanStatus.Invalidated, ActivityStatus.Completed));
    }
}

public class StaleIncarnationTests
{
    [Test]
    public async Task A_notice_of_a_destroyed_actor_changes_nothing_for_the_one_that_reuses_its_index()
    {
        var shop = new Workshop();
        shop.Propose(new Job(1, 1));
        shop.Change(s => s with { RefuseRelease = true });
        shop.Run(0.5);
        await Assert.That(shop.Propose(new Job(7, 1)).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        var run = shop.Header.Run;
        var old = shop.Actor;
        var next = shop.Clock.Setup(context =>
        {
            context.DestroyEntity(old);
            var id = context.CreateEntity();
            context.Write(shop.Shops).Add(id, default);
            return id;
        });
        await Assert.That(next.Index).IsEqualTo(old.Index);
        var notice = new ActivityNotice(shop.Group.Index, old, run, ActivityNoticeKind.Terminated, ActivityStatus.Completed, 9, shop.Clock.Now);
        await Assert.That(shop.Clock.Execute(shop.Commitment.OnNotice, notice).Status).IsEqualTo(CommitStatus.NoChange);
        shop.Run(3);
        var started = shop.Clock.Setup(context => shop.Runtime.TryReadPending(context, next, out _));
        await Assert.That(started).IsFalse();
    }
}
