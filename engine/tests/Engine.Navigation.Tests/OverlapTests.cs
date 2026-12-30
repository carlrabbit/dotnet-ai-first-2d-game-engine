namespace Engine.Navigation.Tests;

/// <summary>One run holds movement once; a second acquisition is refused and leaves the first alone.</summary>
public class OverlapTests
{
    private const string Held = "movement.held";

    private sealed record Harness(NavWorld World, ActivityMovement Movement, Activity<MoveJob> Walk, Activity<MoveJob> Other)
    {
        public EntityId Start(Activity<MoveJob> activity, int goalX, int goalZ)
        {
            var actor = World.Actor(100, 500);
            var started = World.Clock.Execute(
                activity.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, World.At(goalX, goalZ), default, default)));
            return started.IsCommitted ? actor : throw new InvalidOperationException(started.Reason);
        }

        public ActivityStatus Status(EntityId actor) => World.Clock.Execute(World.Runtime.Status, actor);
    }

    private static Harness Build(Func<ActivityDefinition<MoveJob>, ActivityDefinition<MoveJob>> other)
    {
        ActivityGroup group = null!;
        var world = new NavWorld(NavWorld.Square(), groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var movement = world.Movement.ForActivity(group);
        var definition = movement.Define("walk-to", SimulationDuration.FromMilliseconds(100));
        var walk = group.Add(definition);
        var second = group.Add(other(definition));
        world.Runtime.Seal();
        return new Harness(world, movement, walk, second);
    }

    private static ActivityDefinition<MoveJob> Forked(ActivityDefinition<MoveJob> walk) => Activity.Define<MoveJob>("both", activity => activity
        .Fork(
            first => first.Call(walk, static (_, job) => job),
            second => second.Call(walk, static (_, job) => job)));

    private static ActivityDefinition<MoveJob> Twice(ActivityDefinition<MoveJob> walk) => Activity.Define<MoveJob>("twice", activity => activity
        .Call(walk, static (_, job) => job)
        .Call(walk, static (actor, job) => job with { Goal = job.Goal with { Z = 900 } }));

    [Test]
    public async Task A_second_acquisition_in_one_run_is_refused_and_the_first_keeps_walking()
    {
        var harness = Build(Twice);
        var actor = harness.Start(harness.Walk, 900, 500);
        harness.World.Run(1);
        var held = harness.World.Mover(actor);

        var second = harness.World.Clock.Execute(harness.Movement.Acquire, new ActivityMover(actor, 0));

        await Assert.That(second.Reason).IsEqualTo(Held);
        await Assert.That(harness.World.Mover(actor)).IsEqualTo(held);
        harness.World.Run(10);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(harness.World.Position(actor)).IsEqualTo((900, 500));
    }

    [Test]
    public async Task Forked_movement_scopes_fail_the_activity_and_release_only_what_was_acquired()
    {
        var harness = Build(Forked);
        var actor = harness.Start(harness.Other, 900, 500);
        var advanced = harness.World.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(1000));

        await Assert.That(advanced.Faulted).IsEqualTo(0);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Failed);
        await Assert.That(harness.World.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
        var direct = harness.World.Go(actor, harness.World.At(100, 900));
        harness.World.Run(20);
        await Assert.That(harness.World.Inspect(direct).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task Scopes_one_after_another_each_hold_and_release()
    {
        var harness = Build(Twice);
        var actor = harness.Start(harness.Other, 500, 500);
        harness.World.Run(20);

        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(harness.World.Position(actor)).IsEqualTo((500, 900));
        await Assert.That(harness.World.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
    }

    [Test]
    public async Task Control_a_running_activity_holds_is_not_released_from_outside()
    {
        var harness = Build(Twice);
        var actor = harness.Start(harness.Walk, 900, 500);
        harness.World.Run(1);

        var outside = harness.World.Clock.Execute(harness.World.Movement.Release, harness.World.Current(actor));

        await Assert.That(outside.Reason).IsEqualTo(Held);
        harness.World.Run(10);
        await Assert.That(harness.Status(actor)).IsEqualTo(ActivityStatus.Completed);
    }
}
