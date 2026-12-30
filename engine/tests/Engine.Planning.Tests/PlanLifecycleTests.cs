using System.Reflection;
using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning.Tests;

/// <summary>The workshop with an authored progression policy in place of the default.</summary>
internal sealed class PolicyShop : Workshop, IPlanExecutor<Job>
{
    public Func<SimContext, ActivityNotice, PlanHeader, Job, PlanProgression> Policy { get; set; } =
        static (_, _, _, _) => PlanProgression.Advance;

    PlanProgression IPlanExecutor<Job>.OnTerminal(
        SimContext context, in ActivityNotice notice, in PlanHeader header, in Job action) =>
        Policy(context, notice, header, action);

    // Something the policy writes beside the plan, such as a note that a new decision is wanted.
    public int Note(SimContext context, EntityId actor)
    {
        var store = context.Write(Shops);
        var shop = store.Get(actor);
        store.Set(actor, shop with { Noted = shop.Noted + 1 });
        return shop.Noted + 1;
    }

    public int Noted => Clock.Setup(context => context.Read(Shops).Get(Actor).Noted);
}

public class PlanLifecycleTests
{
    private static readonly Job[] Three = [new(1, 1), new(2, 1), new(3, 1)];

    private static T On<T>(Workshop shop, Func<SimContext, T> change) => shop.Clock.Setup<T>(context => change(context));

    private static CommitmentResult Commit(Workshop shop, long stamp) =>
        shop.Clock.Execute(shop.Commitment.Commit, new(shop.Actor, stamp, 1, new Job[] { new(8, 1) }));

    private static CommitmentResult Resume(Workshop shop) =>
        shop.Clock.Execute(shop.Commitment.Resume, new(shop.Actor, shop.Header.Stamp));

    private static List<Job> Remaining(Workshop shop) => On(shop, context =>
    {
        var into = new Job[8];
        shop.Plans.CopyRemaining(context, shop.Actor, into, out var count);
        return into.Take(count).ToList();
    });

    [Test]
    [Arguments("invalidate")]
    [Arguments("clear")]
    [Arguments("advance")]
    [Arguments("retain")]
    [Arguments("finish")]
    [Arguments("replace")]
    public async Task A_decision_made_before_the_plan_changed_has_no_effect(string change)
    {
        var shop = new Workshop();
        shop.Propose(Three);
        shop.Run(0);
        var seen = shop.Header;
        var refused = On(shop, context => change switch
        {
            "invalidate" => shop.Plans.Invalidate(context, shop.Actor, seen.Stamp),
            "clear" => shop.Plans.Clear(context, shop.Actor, seen.Stamp),
            "advance" => shop.Plans.Advance(context, shop.Actor, seen.Stamp),
            "retain" => shop.Plans.Retain(context, shop.Actor, seen.Stamp),
            "finish" => shop.Plans.Finish(context, shop.Actor, seen.Stamp, pastCurrent: false),
            _ => shop.Plans.Publish(context, shop.Actor, seen.Stamp, Three),
        });
        await Assert.That(refused).IsNull();
        var after = shop.Header;
        await Assert.That(after.Stamp).IsEqualTo(seen.Stamp + 1);
        await Assert.That(after.Revision).IsEqualTo(change == "replace" ? 2L : 1L);

        await Assert.That(Commit(shop, seen.Stamp).Outcome).IsEqualTo(CommitmentOutcome.Obsolete);
        await Assert.That((shop.Header, shop.Status, shop.Held)).IsEqualTo((after, ActivityStatus.Running, 1));
        // Deciding again from what is there now is legal; the running activity has to end first.
        await Assert.That(Commit(shop, after.Stamp).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        await Assert.That(shop.Header.Stamp).IsGreaterThan(after.Stamp);
    }

    [Test]
    public async Task Progress_and_binding_move_the_stamp_and_keep_the_published_revision()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        var first = shop.Header;
        shop.Run(1.5);
        var second = shop.Header;
        await Assert.That((second.Revision, second.Cursor)).IsEqualTo((1L, 1));

        // Going past one action and binding the next are two changes.
        await Assert.That(second.Stamp).IsEqualTo(first.Stamp + 2);
        await Assert.That(Commit(shop, first.Stamp).Outcome).IsEqualTo(CommitmentOutcome.Obsolete);
    }

    [Test]
    public async Task Refused_and_repeated_mutations_change_nothing()
    {
        var shop = new Workshop();
        shop.Propose(new Job(1, 1));
        shop.Run(2);
        var done = shop.Header;
        var results = On(shop, context => string.Join(' ',
            shop.Plans.Advance(context, shop.Actor, done.Stamp),
            shop.Plans.Retain(context, shop.Actor, done.Stamp),
            shop.Plans.Finish(context, shop.Actor, done.Stamp, pastCurrent: false),
            shop.Plans.Invalidate(context, shop.Actor, done.Stamp),
            shop.Plans.Clear(context, shop.Actor, done.Stamp - 1),
            shop.Plans.Publish(context, shop.Actor, done.Stamp, [])));
        await Assert.That(results).IsEqualTo(string.Join(' ',
            PlanRejection.Inactive, PlanRejection.Inactive, PlanRejection.Inactive, PlanRejection.Inactive,
            PlanRejection.Obsolete, PlanRejection.Empty));
        await Assert.That(shop.Header).IsEqualTo(done);
        await Assert.That(Resume(shop).Reason).IsEqualTo(PlanRejection.Inactive);

        On(shop, context => shop.Plans.Clear(context, shop.Actor, done.Stamp));
        var cleared = shop.Header;
        await Assert.That((cleared.Status, cleared.Revision, cleared.Stamp))
            .IsEqualTo((PlanStatus.None, 1L, done.Stamp + 1));
        On(shop, context => shop.Plans.Clear(context, shop.Actor, cleared.Stamp));
        On(shop, context => shop.Plans.Invalidate(context, shop.Actor, cleared.Stamp));
        await Assert.That(shop.Header).IsEqualTo(cleared);
        await Assert.That(Remaining(shop).Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_proposal_for_a_destroyed_actor_does_not_reach_the_one_that_reuses_its_index()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        var old = shop.Actor;
        var stamp = shop.Header.Stamp;
        var next = On(shop, context =>
        {
            context.DestroyEntity(old);
            var id = context.CreateEntity();
            context.Write(shop.Shops).Add(id, default);
            return id;
        });
        var result = shop.Clock.Execute(shop.Commitment.Commit, new(old, stamp, 1, Three));
        await Assert.That(result.Outcome).IsEqualTo(CommitmentOutcome.Obsolete);
        await Assert.That(On(shop, context => shop.Plans.TryRead(context, next, out _))).IsFalse();
    }

    [Test]
    public async Task A_completed_search_that_found_nothing_asks_again_instead_of_advancing()
    {
        var shop = new PolicyShop();
        shop.Policy = (context, notice, _, job) =>
        {
            if (job.Tool != 1)
            {
                return PlanProgression.Advance;
            }

            shop.Note(context, notice.Actor);
            return PlanProgression.Invalidate;
        };
        shop.Propose(Three);
        shop.Run(3);
        await Assert.That((shop.Header.Status, shop.Header.Cursor, shop.Noted)).IsEqualTo((PlanStatus.Invalidated, 0, 1));
        await Assert.That((shop.Status, shop.Held)).IsEqualTo((ActivityStatus.Completed, 0));
    }

    [Test]
    public async Task Repeat_starts_a_fresh_run_of_the_same_action_and_old_notices_are_ignored()
    {
        var shop = new PolicyShop();
        shop.Policy = (context, notice, _, job) =>
            job.Tool == 1 && shop.Note(context, notice.Actor) < 3 ? PlanProgression.Repeat : PlanProgression.Advance;
        shop.Propose(Three);
        var first = shop.Header.Run;
        shop.Run(1.5);
        var repeated = shop.Header;
        await Assert.That((repeated.Cursor, repeated.Revision, repeated.Run != first)).IsEqualTo((0, 1L, true));

        var stale = new ActivityNotice(
            shop.Group.Index, shop.Actor, first, ActivityNoticeKind.Terminated, ActivityStatus.Completed, 1, shop.Clock.Now);
        shop.Clock.Execute(shop.Commitment.OnNotice, stale);
        await Assert.That((shop.Header, shop.Noted)).IsEqualTo((repeated, 1));
        shop.Run(10);
        await Assert.That((shop.Header.Status, shop.Header.Cursor, shop.Noted, shop.Held))
            .IsEqualTo((PlanStatus.Completed, 3, 3, 0));
    }

    [Test]
    public async Task A_run_that_ended_as_it_began_is_not_repeated_in_the_same_instant()
    {
        var shop = new PolicyShop { Policy = static (_, _, _, _) => PlanProgression.Repeat };
        shop.Propose(Three);
        shop.Run(0.5);
        shop.Clock.Execute(shop.Runtime.Cancel, shop.Actor);
        shop.Run(0);
        await Assert.That((shop.Header.Status, shop.Status)).IsEqualTo((PlanStatus.Active, ActivityStatus.Running));
        shop.Clock.Execute(shop.Runtime.Cancel, shop.Actor);
        shop.Run(0);
        await Assert.That((shop.Header.Status, shop.Status, shop.Held))
            .IsEqualTo((PlanStatus.Retained, ActivityStatus.Cancelled, 0));
    }

    [Test]
    public async Task An_early_finish_leaves_the_rest_unrun()
    {
        var shop = new PolicyShop { Policy = static (_, _, _, _) => PlanProgression.Finish };
        shop.Propose(Three);
        shop.Run(5);
        await Assert.That((shop.Header.Status, shop.Header.Cursor, shop.Held)).IsEqualTo((PlanStatus.Completed, 1, 0));
        await Assert.That(Remaining(shop)).IsEquivalentTo(Three[1..]);
    }

    [Test]
    public async Task A_retained_plan_stays_idle_until_it_is_resumed_or_replaced()
    {
        var shop = new PolicyShop();
        shop.Policy = static (_, notice, _, _) =>
            notice.Outcome == ActivityStatus.Completed ? PlanProgression.Advance : PlanProgression.Retain;
        shop.Propose(Three);
        var run = shop.Header.Run;
        shop.Clock.Execute(shop.Runtime.Cancel, shop.Actor);
        shop.Run(3);
        var retained = shop.Header;
        await Assert.That((retained.Status, retained.Cursor, retained.Run)).IsEqualTo((PlanStatus.Retained, 0, 0u));
        var late = new ActivityNotice(
            shop.Group.Index, shop.Actor, run, ActivityNoticeKind.Terminated, ActivityStatus.Completed, 2, shop.Clock.Now);
        shop.Clock.Execute(shop.Commitment.OnNotice, late);
        await Assert.That(shop.Header).IsEqualTo(retained);

        shop.Change(s => s with { ForbiddenTool = 1 });
        var refused = Resume(shop);
        await Assert.That((refused.Outcome, refused.Reason)).IsEqualTo((CommitmentOutcome.Refused, Workshop.Forbidden));
        await Assert.That(shop.Header).IsEqualTo(retained);
        shop.Change(s => s with { ForbiddenTool = 0 });
        var stale = shop.Clock.Execute(shop.Commitment.Resume, new(shop.Actor, retained.Stamp - 1));
        await Assert.That(stale.Outcome).IsEqualTo(CommitmentOutcome.Obsolete);

        await Assert.That(Resume(shop).Outcome).IsEqualTo(CommitmentOutcome.Accepted);
        await Assert.That((shop.Header.Status, shop.Header.Revision, shop.Header.Run != run))
            .IsEqualTo((PlanStatus.Active, 1L, true));
        shop.Clock.Execute(shop.Runtime.Cancel, shop.Actor);
        shop.Run(1);
        await Assert.That(Commit(shop, shop.Header.Stamp).Outcome).IsEqualTo(CommitmentOutcome.Accepted);
        await Assert.That((shop.Header.Status, shop.Header.Revision)).IsEqualTo((PlanStatus.Active, 2L));
    }

    [Test]
    public async Task A_refused_next_start_undoes_the_policy_and_invalidates_that_plan()
    {
        var shop = new PolicyShop();
        shop.Policy = (context, notice, _, _) =>
        {
            shop.Note(context, notice.Actor);
            return PlanProgression.Advance;
        };
        shop.Change(s => s with { ForbiddenTool = 2 });
        shop.Propose(Three);
        shop.Run(3);
        await Assert.That((shop.Header.Status, shop.Header.Cursor, shop.Noted)).IsEqualTo((PlanStatus.Invalidated, 0, 0));
    }

    [Test]
    public async Task A_policy_that_changes_the_plan_itself_supersedes_what_it_returns()
    {
        var shop = new PolicyShop();
        shop.Policy = (context, notice, header, _) =>
        {
            shop.Plans.Retain(context, notice.Actor, header.Stamp);
            return PlanProgression.Advance;
        };
        shop.Propose(Three);
        shop.Run(3);
        await Assert.That((shop.Header.Status, shop.Header.Cursor)).IsEqualTo((PlanStatus.Retained, 0));
    }

    [Test]
    public async Task A_deferred_activation_of_an_older_plan_leaves_a_newer_one_alone()
    {
        var shop = new Workshop();
        shop.Propose(Three);
        shop.Run(0.5);
        shop.Change(s => s with { RefuseRelease = true });
        await Assert.That(Commit(shop, shop.Header.Stamp).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        var stamp = shop.Header.Stamp;
        On(shop, context => shop.Plans.Publish(context, shop.Actor, stamp, Three));
        var newer = shop.Header;
        shop.Change(s => s with { RefuseRelease = false });
        shop.Clock.Execute(shop.Runtime.Retry, shop.Actor);
        shop.Run(1);
        await Assert.That((shop.Header, shop.Pending.Outstanding)).IsEqualTo((newer, false));
    }

    [Test]
    public async Task The_plan_backing_stores_are_not_reachable_from_outside()
    {
        var exposed = typeof(PlanStore<Job>).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => typeof(Store).IsAssignableFrom(p.PropertyType));
        var mutators = typeof(PlanStore<Job>).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name is "Bind" or "Reactivate");
        await Assert.That(exposed.Count() + mutators.Count()).IsEqualTo(0);
    }
}
