namespace Engine.Navigation.Tests;

public class LifecycleTests
{
    private static NavWorld Roofed(bool bidirectional = false, int toY = 250)
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional, toY);
        var climber = NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] };
        return new NavWorld(manifest, [climber]);
    }

    private static (EntityId Actor, MovementReceipt Receipt) Climb(NavWorld world)
    {
        var actor = world.Actor(100, 500);
        var receipt = world.Go(actor, world.At(800, 800, "roof"));
        world.Run(10);
        return (actor, receipt);
    }

    private static string Complete(NavWorld world, MovementReceipt receipt, long transition, int? y = 250)
    {
        var result = world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, transition, y));
        return result.IsCommitted ? "committed" : result.Reason!;
    }

    private static TerrainContextId ContextOf(NavWorld world, EntityId actor) =>
        world.Edit(c => world.Navigation.Members.Name.Length > 0 ? c.Read(world.Navigation.Members).Get(actor).Contexts : 0) == 1
            ? world.Ground
            : world.Content.Context("roof");

    [Test]
    public async Task A_transition_waits_for_the_game_then_continues_in_the_new_context()
    {
        var world = Roofed();
        var (actor, receipt) = Climb(world);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        await Assert.That(world.Position(actor)).IsEqualTo((600, 500));
        await Assert.That(ContextOf(world, actor)).IsEqualTo(world.Ground);

        await Assert.That(Complete(world, receipt, state.Transition + 1)).IsEqualTo(MovementRejection.NotAwaiting);
        await Assert.That(Complete(world, receipt, state.Transition)).IsEqualTo("committed");
        await Assert.That(world.Body(actor).Position).IsEqualTo(new WorldPosition(200, 250, 500));
        await Assert.That(ContextOf(world, actor)).IsEqualTo(world.Content.Context("roof"));
        await Assert.That(Complete(world, receipt, state.Transition)).IsNotEqualTo("committed");
        world.Run(10);
        await Assert.That(world.Position(actor)).IsEqualTo((800, 800));
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task An_occupied_or_obstructed_exit_refuses_completion_and_keeps_the_entry_pose()
    {
        var world = Roofed();
        var blocker = world.Actor(200, 500, "roof");
        var (actor, receipt) = Climb(world);
        var state = world.Inspect(receipt);
        await Assert.That(Complete(world, receipt, state.Transition)).IsNotEqualTo("committed");
        await Assert.That(world.Position(actor)).IsEqualTo((600, 500));
        await Assert.That(ContextOf(world, actor)).IsEqualTo(world.Ground);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.AwaitingTransition);
    }

    [Test]
    public async Task A_refused_transition_retries_or_fails_by_request()
    {
        var world = Roofed();
        var (actor, receipt) = Climb(world);
        var first = world.Inspect(receipt).Transition;
        world.Clock.Execute(world.Movement.RefuseTransition, new TransitionRefusal(receipt, first, true));
        world.Run(1);
        var second = world.Inspect(receipt);
        await Assert.That(second.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        await Assert.That(Complete(world, receipt, first)).IsEqualTo(MovementRejection.NotAwaiting);
        world.Clock.Execute(world.Movement.RefuseTransition, new TransitionRefusal(receipt, second.Transition, false));
        var last = world.Inspect(receipt);
        await Assert.That((last.Status, last.Reason, last.Terminal)).IsEqualTo((MovementStatus.Failed, MovementReason.TransitionRefused, true));
        await Assert.That(world.Position(actor)).IsEqualTo((600, 500));
    }

    [Test]
    public async Task Ownership_passes_by_receipt_and_an_old_one_does_nothing()
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        var old = world.Go(actor, world.At(900, 100));
        var fresh = world.Go(actor, world.At(100, 900));
        world.Clock.Execute(world.Movement.Cancel, old);
        world.Clock.Execute(world.Movement.Release, old);
        world.Run(20);
        await Assert.That(world.Inspect(old).Status).IsEqualTo(MovementStatus.Superseded);
        await Assert.That(world.Position(actor)).IsEqualTo((100, 900));

        // A reused index is a new generation: the destroyed actor's receipt stays dead.
        world.Edit(c =>
        {
            c.DestroyEntity(actor);
            return true;
        });
        var reused = world.Actor(500, 500);
        var mine = world.Acquire(reused);
        await Assert.That(reused.Index).IsEqualTo(actor.Index);
        var stale = world.Clock.Execute(world.Movement.Destination, new MoveDestination(fresh, world.At(900, 900)));
        await Assert.That(stale.IsCommitted).IsFalse();
        await Assert.That(world.Inspect(mine).Status).IsEqualTo(MovementStatus.Idle);
    }
}
