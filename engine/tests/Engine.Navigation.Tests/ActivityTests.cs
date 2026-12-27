namespace Engine.Navigation.Tests;

public class ActivityTests
{
    private sealed record Harness(NavWorld World, Activity<MoveJob> Walk, ActivityMovement Movement)
    {
        public EntityId Start(int x, int z, int goalX, int goalZ)
        {
            var actor = World.Actor(x, z);
            var started = World.Clock.Execute(
                Walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, World.At(goalX, goalZ), default, default)));
            return started.IsCommitted ? actor : throw new InvalidOperationException(started.Reason);
        }

        public ActivityStatus Status(EntityId actor) => World.Clock.Execute(World.Runtime.Status, actor);

        public void Control(Operation<EntityId, CommitResult> operation, EntityId actor)
        {
            var result = World.Clock.Execute(operation, actor);
            if (!result.IsCommitted)
            {
                throw new InvalidOperationException(result.Reason);
            }
        }
    }

    private static Harness Build(Manifest? manifest = null)
    {
        ActivityGroup group = null!;
        var world = new NavWorld(manifest ?? NavWorld.Square(), groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var movement = world.Movement.ForActivity(group);
        var walk = group.Add(movement.Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        return new Harness(world, walk, movement);
    }

    [Test]
    public async Task An_activity_walks_arrives_and_releases_what_it_held()
    {
        var harness = Build();
        var actor = harness.Start(100, 100, 700, 100);
        harness.World.Run(3);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Running);
        harness.World.Run(5);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(harness.World.Position(actor)).IsEqualTo((700, 100));
        await Assert.That(harness.World.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
    }

    [Test]
    public async Task An_unreachable_goal_fails_the_activity_and_releases_control()
    {
        var harness = Build(NavWorld.Square().Restrict("ground", 1000, 0, 1100, 3000));
        var actor = harness.Start(100, 100, 2000, 100);
        // The unmet requirement is reported as one rejected dispatch: the activity failing.
        var advanced = harness.World.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(2000));
        await Assert.That((advanced.Rejected, advanced.Faulted)).IsEqualTo((1, 0));
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Failed);
        await Assert.That(harness.World.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
        await Assert.That(harness.World.Position(actor)).IsEqualTo((100, 100));
    }

    [Test]
    public async Task Cancelling_stops_movement_at_once_and_frees_the_actor()
    {
        var harness = Build();
        var actor = harness.Start(100, 100, 2000, 100);
        harness.World.Run(1);
        harness.Control(harness.World.Runtime.Cancel, actor);
        var where = harness.World.Position(actor);
        harness.World.Run(5);
        await Assert.That(harness.World.Position(actor)).IsEqualTo(where);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Cancelled);
        var direct = harness.World.Go(actor, harness.World.At(100, 900));
        harness.World.Run(20);
        await Assert.That(harness.World.Inspect(direct).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task Suspended_time_is_never_caught_up_and_others_keep_walking()
    {
        var harness = Build();
        var actor = harness.Start(100, 100, 2000, 100);
        var other = harness.Start(100, 600, 2000, 600);
        harness.World.Run(1.05);
        harness.Control(harness.World.Runtime.Suspend, actor);
        var where = harness.World.Position(actor);
        harness.World.Run(10);
        await Assert.That(harness.World.Position(actor)).IsEqualTo(where);
        await Assert.That(harness.World.Position(other).X).IsBetween(1190, 1210);

        harness.Control(harness.World.Runtime.Resume, actor);
        harness.World.Run(0.5);
        await Assert.That(harness.World.Position(actor).X - where.X).IsBetween(40, 55);
    }

    [Test]
    public async Task A_direct_owner_cannot_take_an_actor_from_a_running_activity()
    {
        var harness = Build();
        var actor = harness.Start(100, 100, 700, 100);
        harness.World.Run(0.5);
        var taken = harness.World.Clock.Execute(harness.World.Movement.Acquire, new MovementAcquire(actor, 0));
        await Assert.That(taken.Reason).IsEqualTo(MovementRejection.Owned);
    }

    [Test]
    public async Task A_receipt_of_an_earlier_run_commands_nothing()
    {
        var harness = Build();
        var actor = harness.Start(100, 100, 700, 100);
        harness.World.Run(0.5);
        var old = harness.World.Clock.Execute(harness.World.Movement.Current, actor);
        harness.Control(harness.World.Runtime.Cancel, actor);
        harness.World.Run(0.5);
        var started = harness.World.Clock.Execute(
            harness.Walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, harness.World.At(100, 700), default, default)));
        await Assert.That(started.IsCommitted).IsTrue();
        harness.World.Run(0.2);
        await Assert.That(harness.World.Inspect(old).Status).IsEqualTo(MovementStatus.Superseded);
        var redirect = harness.World.Clock.Execute(
            harness.World.Movement.Destination, new MoveDestination(old, harness.World.At(900, 900)));
        await Assert.That(redirect.IsCommitted).IsFalse();
        harness.World.Run(10);
        await Assert.That(harness.World.Position(actor)).IsEqualTo((100, 700));
    }

    [Test]
    public async Task Suspension_gives_up_detail_and_resumption_derives_it_again()
    {
        var harness = Build(NavWorld.Square().Restrict("ground", 1400, 300, 1500, 3000));
        var world = harness.World;
        var actor = harness.Start(200, 1500, 2800, 1500);
        world.Run(8);
        await Assert.That(world.Navigation.Statistics.Meshes).IsGreaterThan(0);

        harness.Control(world.Runtime.Suspend, actor);
        world.Run(1);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        var where = world.Position(actor);

        harness.Control(world.Runtime.Resume, actor);
        world.Run(80);
        await Assert.That(world.Position(actor)).IsNotEqualTo(where);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
    }
}
