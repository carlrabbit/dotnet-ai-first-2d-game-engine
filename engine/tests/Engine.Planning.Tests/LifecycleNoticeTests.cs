using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class LifecycleNoticeTests
{
    [Test]
    public async Task A_termination_is_published_once_and_a_rolled_back_one_not_at_all()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var runtime = new ActivityRuntime(clock);
        var group = runtime.AddGroup("work");
        var work = group.Add(Activity.Define<int>("work", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(1))));
        var seen = new List<ActivityNoticeKind>();
        group.Observe(() => Operation.Define<ActivityNotice, CommitResult>("watch", AccessSet.None, (_, notice) =>
        {
            seen.Add(notice.Kind);
            return new(CommitStatus.NoChange, 0, null);
        }));
        runtime.Seal();
        var actor = clock.Setup(context => context.CreateEntity());

        var abandon = Composed.Atomic<EntityId>("abandon", work.Start.Access, (context, id) =>
        {
            work.Start.Invoke(context, new(id, 1));
            return Decision.Reject("never mind");
        });
        clock.Execute(abandon, actor);
        clock.AdvanceBy(SimulationDuration.FromSeconds(2));
        await Assert.That(seen).IsEmpty();

        clock.Execute(work.Start, new ActivityStart<int>(actor, 1));
        clock.AdvanceBy(SimulationDuration.FromSeconds(3));
        await Assert.That(seen.Count(kind => kind == ActivityNoticeKind.Terminated)).IsEqualTo(1);
        await Assert.That(seen.Count(kind => kind == ActivityNoticeKind.Started)).IsEqualTo(1);
    }
}

public class PendingActivationTests
{
    [Test]
    public async Task One_pending_record_per_actor_is_superseded_across_groups_and_an_equal_run_number_activates_nothing()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var runtime = new ActivityRuntime(clock);
        var hands = runtime.AddGroup("hands");
        var feet = runtime.AddGroup("feet");
        var held = world.RegisterComponent<int>("held");
        var touch = AccessSet.Of(Access.Structure(held));
        var take = Composed.Atomic<EntityId>("take", touch, (context, actor) =>
        {
            context.Write(held).Add(actor, 1);
            return Decision.Commit;
        });
        var refuse = true;
        var give = Composed.Atomic<EntityId>("give", touch, (context, actor) =>
        {
            if (refuse)
            {
                return Decision.Reject("stuck");
            }

            context.Write(held).Remove(actor);
            return Decision.Commit;
        });
        var carry = hands.Add(Activity.Define<int>("carry", body => body.Holding(
            take, static (actor, _) => actor, give, static (actor, _) => actor,
            kept => kept.Wait(static (_, _) => SimulationDuration.FromSeconds(10)))));
        var count = hands.Add(Activity.Define<int>("count", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(5))));
        var walk = feet.Add(Activity.Define<long>("walk", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(5))));
        var laterCount = runtime.Deferrable(count);
        var laterWalk = runtime.Deferrable(walk);
        var terminated = new List<ActivityNotice>();
        var blocked = 0;
        foreach (var group in (ActivityGroup[])[hands, feet])
        {
            group.Observe(() => Operation.Define<ActivityNotice, CommitResult>($"{group.Name}.watch", AccessSet.None, (_, notice) =>
            {
                if (notice.Kind == ActivityNoticeKind.CleanupBlocked)
                {
                    blocked++;
                }

                if (notice.Kind == ActivityNoticeKind.Terminated)
                {
                    terminated.Add(notice);
                }

                return new(CommitStatus.NoChange, 0, null);
            }));
        }

        runtime.Seal();
        var actor = clock.Setup(context => context.CreateEntity());
        clock.Execute(carry.Start, new ActivityStart<int>(actor, 1));
        clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        clock.Execute(runtime.Cancel, actor);
        clock.AdvanceBy(SimulationDuration.FromSeconds(1));

        await Assert.That(blocked).IsEqualTo(1);
        await Assert.That(clock.Execute(laterCount.Reserve, new DeferredStart<int>(actor, 2, 1, false)).IsCommitted).IsTrue();
        await Assert.That(clock.Execute(laterWalk.Reserve, new DeferredStart<long>(actor, 3, 2, false)).Status)
            .IsEqualTo(CommitStatus.Rejected);
        await Assert.That(clock.Execute(laterWalk.Reserve, new DeferredStart<long>(actor, 3, 2, true)).IsCommitted).IsTrue();
        PendingActivation Pending() => clock.Setup(context =>
        {
            runtime.TryReadPending(context, actor, out var pending);
            return pending;
        });
        await Assert.That((Pending().Group, Pending().Outstanding, Pending().Correlation)).IsEqualTo((feet.Index, true, 2L));

        // Another actor's run of the other group may carry the same number: it is not the awaited one.
        var other = clock.Setup(context => context.CreateEntity());
        clock.Execute(walk.Start, new ActivityStart<long>(other, 1));
        clock.AdvanceBy(SimulationDuration.FromSeconds(6));
        await Assert.That(terminated.Any(notice => notice.Actor == other)).IsTrue();
        await Assert.That(Pending().Outstanding).IsTrue();
        await Assert.That(Pending().AwaitedGroup).IsEqualTo(hands.Index);
    }
}

public class PendingParameterTests
{
    // One activity that can be refused release, and four that may be deferred behind it: two share a type.
    private sealed class Stage
    {
        public Stage()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            Runtime = new ActivityRuntime(Clock);
            var hands = Runtime.AddGroup("hands");
            var feet = Runtime.AddGroup("feet");
            Held = world.RegisterComponent<int>("held");
            var touch = AccessSet.Of(Access.Structure(Held));
            var take = Composed.Atomic<EntityId>("take", touch, (context, actor) =>
            {
                context.Write(Held).Add(actor, 1);
                return Decision.Commit;
            });
            var give = Composed.Atomic<EntityId>("give", touch, (context, actor) =>
            {
                if (Stuck)
                {
                    return Decision.Reject("stuck");
                }

                context.Write(Held).Remove(actor);
                return Decision.Commit;
            });
            Carry = hands.Add(Activity.Define<int>("carry", body => body.Holding(
                take, static (actor, _) => actor, give, static (actor, _) => actor,
                kept => kept.Wait(static (_, _) => SimulationDuration.FromSeconds(10)))));
            var count = hands.Add(Activity.Define<int>("count", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(5))));
            var sort = hands.Add(Activity.Define<int>("sort", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(5))));
            var walk = feet.Add(Activity.Define<long>("walk", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(5))));
            Count = Runtime.Deferrable(count);
            Sort = Runtime.Deferrable(sort);
            Walk = Runtime.Deferrable(walk);
            Runtime.Seal();
        }

        public SimulationCoordinator Clock { get; }

        public ActivityRuntime Runtime { get; }

        public ComponentStore<int> Held { get; }

        public Activity<int> Carry { get; }

        public DeferredActivation<int> Count { get; }

        public DeferredActivation<int> Sort { get; }

        public DeferredActivation<long> Walk { get; }

        public bool Stuck { get; set; } = true;

        public int Parameters => Clock.Execute(
            Operation.Define<int, int>("parameters", Runtime.PendingParameterAccess(), (context, _) => Runtime.CountPendingParameters(context)), 0);

        public EntityId Busy()
        {
            var actor = Clock.Setup(context => context.CreateEntity());
            Clock.Execute(Carry.Start, new ActivityStart<int>(actor, 1));
            Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
            Clock.Execute(Runtime.Cancel, actor);
            Clock.AdvanceBy(SimulationDuration.Zero);
            return actor;
        }

        public PendingActivation Pending(EntityId actor) => Clock.Setup(context =>
        {
            Runtime.TryReadPending(context, actor, out var pending);
            return pending;
        });

        public string? Activate(EntityId actor) =>
            Clock.Execute(Runtime.Activate, new PendingReference(actor, Pending(actor).Revision)).Reason;
    }

    [Test]
    public async Task Superseding_across_types_holds_one_record_and_consumption_or_discard_frees_it()
    {
        var stage = new Stage();
        var actor = stage.Busy();
        for (var round = 0; round < 20; round++)
        {
            stage.Clock.Execute(stage.Count.Reserve, new DeferredStart<int>(actor, round, 1, true));
            stage.Clock.Execute(stage.Sort.Reserve, new DeferredStart<int>(actor, round, 2, true));
            await Assert.That(stage.Parameters).IsEqualTo(1);
            stage.Clock.Execute(stage.Walk.Reserve, new DeferredStart<long>(actor, round, 3, true));
            await Assert.That(stage.Parameters).IsEqualTo(1);
        }

        // Not while the awaited run still holds its obligation.
        await Assert.That(stage.Activate(actor)).IsEqualTo(ActivityRejection.Busy);
        await Assert.That(stage.Pending(actor).Outstanding).IsTrue();

        var revision = stage.Pending(actor).Revision;
        await Assert.That(stage.Clock.Execute(stage.Runtime.Discard, new PendingReference(actor, revision)).IsCommitted).IsTrue();
        await Assert.That(stage.Parameters).IsEqualTo(0);

        stage.Clock.Execute(stage.Count.Reserve, new DeferredStart<int>(actor, 7, 4, false));
        stage.Stuck = false;
        stage.Clock.Execute(stage.Runtime.Retry, actor);
        stage.Clock.AdvanceBy(SimulationDuration.Zero);
        await Assert.That(stage.Activate(actor)).IsNull();
        await Assert.That((stage.Parameters, stage.Pending(actor).Revision)).IsEqualTo((0, revision + 1));
    }

    [Test]
    public async Task A_destroyed_actor_leaves_nothing_behind_and_its_reused_index_starts_clean()
    {
        var stage = new Stage();
        var actor = stage.Busy();
        stage.Clock.Execute(stage.Walk.Reserve, new DeferredStart<long>(actor, 1, 1, false));
        var reference = new PendingReference(actor, stage.Pending(actor).Revision);
        stage.Clock.Setup(context => context.DestroyEntity(actor));
        await Assert.That(stage.Parameters).IsEqualTo(0);

        stage.Stuck = false;
        var next = stage.Busy();
        await Assert.That(next.Index).IsEqualTo(actor.Index);
        await Assert.That(stage.Pending(next).Revision).IsEqualTo(0);
        await Assert.That(stage.Clock.Execute(stage.Runtime.Activate, reference).Reason).IsEqualTo(ActivityRejection.Superseded);
        await Assert.That(stage.Clock.Execute(stage.Runtime.Discard, reference).Reason).IsEqualTo(ActivityRejection.Superseded);
    }
}
