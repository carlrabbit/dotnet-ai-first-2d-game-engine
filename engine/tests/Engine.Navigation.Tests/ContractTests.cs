namespace Engine.Navigation.Tests;

public class ContractTests
{
    private static Manifest Roofed() => new Manifest().Context("roof")
        .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
        .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
        .Connect("up", "ground", (600, 500), "roof", (200, 500));

    private static NavigationProfile Climber() => NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] };

    [Test]
    public async Task A_context_only_change_moves_the_obstruction_and_a_net_no_change_rebuilds_nothing()
    {
        var world = new NavWorld(Roofed(), [Climber()]);
        var crate = world.Structure("crate", 500, 500);
        var (ga, gb) = (world.At(500, 500), world.At(500, 500, "roof"));
        await Assert.That(world.Find(ga, ga).Status).IsEqualTo(RouteStatus.InvalidStart);
        await Assert.That(world.Find(gb, gb).Status).IsEqualTo(RouteStatus.Success);

        world.Edit(c =>
        {
            c.Write(world.Navigation.Members).Set(crate, world.Navigation.Structural(world.Content.Context("roof")));
            return true;
        });
        await Assert.That(world.Find(ga, ga).Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(gb, gb).Status).IsEqualTo(RouteStatus.InvalidStart);

        var before = world.Navigation.Statistics.SummariesDropped;
        world.Edit(c =>
        {
            var bodies = c.Write(world.Bodies);
            var body = bodies.Get(crate);
            bodies.Set(crate, body with { Position = new WorldPosition(100, 0, 100) });
            bodies.Set(crate, body);
            return true;
        });
        await Assert.That(world.Navigation.Statistics.SummariesDropped).IsEqualTo(before);
    }

    [Test]
    public async Task Zero_direction_stops_and_cancel_is_an_outcome()
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 1, 0));
        world.Run(1);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 0, 0));
        world.Run(1);
        await Assert.That(world.Position(actor)).IsEqualTo((200, 100));
        await Assert.That(world.Inspect(world.Current(actor)).Status).IsEqualTo(MovementStatus.Idle);

        world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, world.At(900, 100)));
        world.Run(1);
        var request = world.Current(actor);
        world.Clock.Execute(world.Movement.Cancel, request);
        world.Run(1);
        await Assert.That(world.Position(actor)).IsEqualTo((300, 100));
        await Assert.That(world.Inspect(request).Status).IsEqualTo(MovementStatus.Cancelled);
        await Assert.That(world.Inspect(request).Terminal).IsTrue();
    }

    [Test]
    public async Task Destroying_an_actor_retires_its_route_buffer()
    {
        var world = new NavWorld(NavWorld.Square());
        var actor = world.Actor(100, 100);
        world.Go(actor, world.At(2900, 100));
        world.Run(1);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(1);
        world.Edit(c =>
        {
            c.DestroyEntity(actor);
            return true;
        });
        world.Run(1);
        await Assert.That(world.Movement.Routes).IsEqualTo((0, 1));
        world.Movement.Trim();
        await Assert.That(world.Movement.Routes).IsEqualTo((0, 0));
    }

    private static (NavWorld World, Activity<MoveJob> Walk) Activities(Manifest manifest, params NavigationProfile[] profiles)
    {
        ActivityGroup group = null!;
        var world = new NavWorld(
            manifest, profiles.Length == 0 ? null : profiles, groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var walk = group.Add(world.Movement.ForActivity(group).Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        return (world, walk);
    }

    private static EntityId Start(NavWorld world, Activity<MoveJob> walk, NavPoint goal)
    {
        var actor = world.Actor(100, 500);
        var started = world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, goal, default, default)));
        return started.IsCommitted ? actor : throw new InvalidOperationException(started.Reason);
    }

    [Test]
    public async Task A_suspension_between_two_steps_is_not_walked()
    {
        var (world, walk) = Activities(NavWorld.Square());
        var actor = Start(world, walk, world.At(2000, 500));
        world.Run(1.05);
        var before = world.Position(actor).X;
        world.Clock.Execute(world.Runtime.Suspend, actor);
        world.Run(0.02);
        world.Clock.Execute(world.Runtime.Resume, actor);
        world.Run(0.03); // The step at 1.1 s counts only from the resume at 1.07 s: 3 cm, not 10.
        await Assert.That(world.Position(actor).X - before).IsBetween(2, 4);
    }

    [Test]
    public async Task A_transition_of_a_suspended_or_cancelled_activity_cannot_complete()
    {
        var (world, walk) = Activities(Roofed(), Climber());
        var actor = Start(world, walk, world.At(800, 800, "roof"));
        world.Run(10);
        var receipt = world.Clock.Execute(world.Movement.Current, actor);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);

        CommitResult Complete() => world.Clock.Execute(
            world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        world.Clock.Execute(world.Runtime.Suspend, actor);
        await Assert.That(Complete().Reason).IsEqualTo(MovementRejection.NotRunning);
        world.Clock.Execute(world.Runtime.Cancel, actor);
        world.Run(0.5);
        await Assert.That(Complete().IsCommitted).IsFalse();
        await Assert.That(world.Position(actor)).IsEqualTo((600, 500));
        await Assert.That(world.Mover(actor).Status).IsEqualTo(MovementStatus.Released);
    }

    [Test]
    public async Task A_resumed_activity_still_completes_only_from_the_end_it_entered()
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional: true);
        var (world, walk) = Activities(manifest, Climber());
        var actor = Start(world, walk, world.At(800, 800, "roof"));
        world.Run(10);
        var receipt = world.Clock.Execute(world.Movement.Current, actor);
        var state = world.Inspect(receipt);

        CommitResult Complete() => world.Clock.Execute(
            world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        void Put(int x, string context) => world.Edit(c =>
        {
            var bodies = c.Write(world.Bodies);
            bodies.Set(actor, bodies.Get(actor) with { Position = new WorldPosition(x, 0, 500) });
            c.Write(world.Navigation.Members).Set(actor, world.Navigation.Actor(world.Content.Context(context)));
            return true;
        });

        world.Clock.Execute(world.Runtime.Suspend, actor);
        Put(200, "roof");
        world.Run(0.5);
        world.Clock.Execute(world.Runtime.Resume, actor);
        await Assert.That(Complete().Reason).IsEqualTo(MovementRejection.Moved);
        await Assert.That(world.Position(actor)).IsEqualTo((200, 500));
        await Assert.That(world.Mover(actor).Status).IsEqualTo(MovementStatus.AwaitingTransition);

        Put(600, "ground");
        await Assert.That(Complete().IsCommitted).IsTrue();
        world.Run(10);
        await Assert.That(world.Position(actor)).IsEqualTo((800, 800));
    }
}
