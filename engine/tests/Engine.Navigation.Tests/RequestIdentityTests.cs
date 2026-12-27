namespace Engine.Navigation.Tests;

/// <summary>A receipt names one request: what a later intent does is never reported under it.</summary>
public class RequestIdentityTests
{
    [Test]
    [Arguments("destination")]
    [Arguments("direction")]
    [Arguments("stop")]
    public async Task A_new_intent_through_the_same_control_supersedes_the_old_receipt(string intent)
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        var first = world.Go(actor, world.At(2000, 100));
        world.Run(1);

        var replaced = intent == "destination"
            ? world.Clock.Execute(world.Movement.Destination, new MoveDestination(first, world.At(100, 400)))
            : world.Clock.Execute(world.Movement.Direction, new MoveDirection(first, 0, intent == "stop" ? 0 : 1));
        await Assert.That(replaced.IsCommitted).IsTrue();
        var second = world.Current(actor);
        world.Run(10);

        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(world.Inspect(first).Status).IsEqualTo(MovementStatus.Superseded);
        await Assert.That(world.Inspect(first).Terminal).IsTrue();
        await Assert.That(world.Inspect(second).Status).IsNotEqualTo(MovementStatus.Superseded);
    }

    [Test]
    public async Task A_stale_cancel_touches_neither_the_newer_request_nor_its_route()
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        var first = world.Go(actor, world.At(2000, 100));
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(first, world.At(100, 2000)));
        world.Run(1);

        var stale = world.Clock.Execute(world.Movement.Cancel, first);
        await Assert.That(stale.IsCommitted).IsFalse();
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(1);
        world.Run(30);
        await Assert.That(world.Inspect(world.Current(actor)).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_terminal_outcome_stays_with_its_request()
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        var first = world.Go(actor, world.At(300, 100));
        world.Run(5);

        // Cancelling what already ended does not rewrite how it ended.
        world.Clock.Execute(world.Movement.Cancel, first);
        await Assert.That(world.Inspect(first).Status).IsEqualTo(MovementStatus.Arrived);

        world.Clock.Execute(world.Movement.Destination, new MoveDestination(first, world.At(900, 100)));
        world.Run(1);
        await Assert.That(world.Inspect(first).Status).IsEqualTo(MovementStatus.Superseded);
    }

    [Test]
    public async Task A_stale_transition_reply_changes_nothing()
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (200, 500));
        var world = new NavWorld(manifest, [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }]);
        var actor = world.Actor(100, 500);
        var first = world.Go(actor, world.At(800, 800, "roof"));
        world.Run(10);
        var waiting = world.Inspect(first);
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(first, world.At(800, 500, "roof")));
        world.Run(10);
        var again = world.Inspect(world.Current(actor));
        await Assert.That(again.Status).IsEqualTo(MovementStatus.AwaitingTransition);

        var refused = world.Clock.Execute(world.Movement.RefuseTransition, new TransitionRefusal(first, again.Transition, false));
        var completed = world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(first, again.Transition));
        await Assert.That(refused.IsCommitted || completed.IsCommitted).IsFalse();
        await Assert.That(waiting.Transition).IsNotEqualTo(again.Transition);
        await Assert.That(world.Inspect(world.Current(actor)).Status).IsEqualTo(MovementStatus.AwaitingTransition);
    }

    [Test]
    public async Task A_waiter_on_a_replaced_request_fails_instead_of_taking_the_new_outcome()
    {
        ActivityGroup group = null!;
        var world = new NavWorld(NavWorld.Square(), groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var walk = group.Add(world.Movement.ForActivity(group).Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        var actor = world.Actor(100, 100);
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, world.At(2000, 100), default, default)));
        world.Run(1);

        // Redirected through the control the activity holds: the new request would arrive.
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(world.Current(actor), world.At(100, 300)));
        var advanced = world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(5000));

        await Assert.That(advanced.Rejected).IsEqualTo(1);
        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Failed);
        await Assert.That(world.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
    }

    [Test]
    public async Task An_activity_waits_for_the_request_it_made_not_one_made_before_it_looked()
    {
        ActivityGroup group = null!;
        var world = new NavWorld(NavWorld.Square(), groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var movement = world.Movement.ForActivity(group);
        var walk = group.Add(Activity.Define<MoveJob>("slow-to-look", activity => activity.Holding(
            movement.Acquire,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            movement.Release,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            held => held
                .Command(movement.Go, static (actor, job) => new ActivityDestination(actor, job.Goal))
                .Wait(static (_, _) => SimulationDuration.FromMilliseconds(500))
                .Query(movement.Current, static (actor, _) => actor, static (job, receipt) => job with { Receipt = receipt })
                .Query(movement.Outcome, static (_, job) => job.Receipt, static (job, status) => job with { Outcome = status })
                .Require(static job => job.Outcome != MovementStatus.Superseded, "movement.superseded"))));
        world.Runtime.Seal();
        var actor = world.Actor(100, 100);
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, world.At(2000, 100), default, default)));
        world.Run(0.1);
        await Assert.That(world.Mover(actor).Status).IsEqualTo(MovementStatus.Active);

        world.Clock.Execute(world.Movement.Destination, new MoveDestination(world.Current(actor), world.At(100, 300)));
        world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(1000));

        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Failed);
    }
}
