namespace Engine.Navigation.Tests;

/// <summary>A pending transition is the one from the end that was entered, whatever happens to the actor meanwhile.</summary>
public class TransitionEntryTests
{
    /// <summary>A two way link; with <paramref name="stacked"/> both ends share X and Z and differ only in context.</summary>
    private static NavWorld Linked(bool stacked)
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (stacked ? 600 : 200, 500), bidirectional: true);
        return new NavWorld(manifest, [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }]);
    }

    private sealed record Pending(
        NavWorld World, EntityId Actor, MovementReceipt Receipt, long Transition, NavPoint Entry, NavPoint Exit)
    {
        public string Complete()
        {
            var result = World.Clock.Execute(World.Movement.CompleteTransition, new TransitionCompletion(Receipt, Transition));
            return result.IsCommitted ? "committed" : result.Reason!;
        }

        public void Put(NavPoint at) => World.Edit(c =>
        {
            var bodies = c.Write(World.Bodies);
            var body = bodies.Get(Actor);
            bodies.Set(Actor, body with { Position = new WorldPosition(at.X, body.Position.Y, at.Z) });
            c.Write(World.Navigation.Members).Set(Actor, World.Navigation.Actor(at.Context));
            return true;
        });

        public (SpatialBody Body, ulong Contexts, Mover Mover) State() => World.Edit(c =>
            (c.Read(World.Bodies).Get(Actor), c.Read(World.Navigation.Members).Get(Actor).Contexts, c.Read(World.Movement.Movers).Get(Actor)));

        public bool StandsAt(NavPoint at)
        {
            var (body, contexts, _) = State();
            return (body.Position.X, body.Position.Z) == (at.X, at.Z) && contexts == 1UL << (at.Context.Value - 1);
        }
    }

    private static Pending Reach(bool stacked, bool down)
    {
        var world = Linked(stacked);
        var ground = world.At(600, 500);
        var roof = world.At(stacked ? 600 : 200, 500, "roof");
        var (from, to) = down ? ("roof", "ground") : ("ground", "roof");
        var actor = world.Actor(100, 500, from);
        var receipt = world.Go(actor, world.At(800, 800, to));
        world.Run(10);
        var state = world.Inspect(receipt);
        if (state.Status != MovementStatus.AwaitingTransition)
        {
            throw new InvalidOperationException($"not waiting: {state.Status}");
        }

        return new Pending(world, actor, receipt, state.Transition, down ? roof : ground, down ? ground : roof);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task Either_direction_completes_to_the_other_end(bool stacked, bool down)
    {
        var pending = Reach(stacked, down);
        await Assert.That(pending.StandsAt(pending.Entry)).IsTrue();
        await Assert.That(pending.State().Mover.EntryAtTo).IsEqualTo(down);
        await Assert.That(pending.Complete()).IsEqualTo("committed");
        await Assert.That(pending.StandsAt(pending.Exit)).IsTrue();
        await Assert.That(pending.State().Mover.EntryAtTo).IsFalse();
        pending.World.Run(10);
        await Assert.That(pending.World.Inspect(pending.Receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task An_actor_moved_to_the_other_end_is_not_sent_back(bool stacked, bool down)
    {
        var pending = Reach(stacked, down);
        pending.Put(pending.Exit);
        var before = pending.State();
        await Assert.That(pending.Complete()).IsEqualTo(MovementRejection.Moved);
        await Assert.That(pending.State()).IsEqualTo(before);

        // Back at its entry, the same receipt and transition still hold.
        pending.Put(pending.Entry);
        await Assert.That(pending.Complete()).IsEqualTo("committed");
        await Assert.That(pending.StandsAt(pending.Exit)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_retry_keeps_the_entry(bool down)
    {
        var pending = Reach(stacked: false, down);
        pending.Put(pending.Exit);
        pending.World.Clock.Execute(
            pending.World.Movement.RefuseTransition, new TransitionRefusal(pending.Receipt, pending.Transition, true));
        await Assert.That(pending.Complete()).IsEqualTo(MovementRejection.NotAwaiting);
        var again = pending with { Transition = pending.World.Inspect(pending.Receipt).Transition };
        await Assert.That(again.Complete()).IsEqualTo(MovementRejection.Moved);
        again.Put(again.Entry);
        await Assert.That(again.Complete()).IsEqualTo("committed");
        await Assert.That(again.StandsAt(again.Exit)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_replaced_or_cancelled_request_cannot_complete(bool cancel)
    {
        var pending = Reach(stacked: false, down: true);
        var movement = pending.World.Movement;
        if (cancel)
        {
            pending.World.Clock.Execute(movement.Cancel, pending.Receipt);
        }
        else
        {
            pending.World.Clock.Execute(movement.Destination, new MoveDestination(pending.Receipt, pending.World.At(100, 100)));
        }

        await Assert.That(pending.State().Mover.EntryAtTo).IsFalse();
        var before = pending.State();
        await Assert.That(pending.Complete()).IsEqualTo(cancel ? MovementRejection.NotAwaiting : MovementRejection.Stale);
        await Assert.That(pending.State()).IsEqualTo(before);
    }
}
