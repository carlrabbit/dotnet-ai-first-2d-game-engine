using Engine.Gameplay.Activities;
using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>The navigation test world as a persistent game, with one group of walking activities if asked.</summary>
internal sealed class NavGame : IPersistentGame
{
    public NavGame(Manifest manifest, NavigationProfile[]? profiles = null, bool activities = false, Locomotion? steering = null)
    {
        ActivityGroup group = null!;
        World = new NavWorld(
            manifest, profiles,
            policies: steering is null ? null : [NavWorld.Walk() with { Locomotion = steering.Name }],
            movement: steering is null ? null : new MovementOptions { Locomotions = [steering] },
            groups: activities ? (_, runtime) => [group = runtime.AddGroup("trips")] : null);
        if (activities)
        {
            var movement = World.Movement.ForActivity(group);
            Walk = group.Add(movement.Define("walk-to", SimulationDuration.FromMilliseconds(100)));
            World.Runtime.Seal();
        }
    }

    public NavWorld World { get; }

    public Activity<MoveJob>? Walk { get; }

    public SimulationCoordinator Clock => World.Clock;

    public void Declare(SaveDeclaration save)
    {
        save.Saved(World.Bodies);
        World.Navigation.Declare(save);
        World.Movement.Declare(save);
        if (Walk is not null)
        {
            World.Runtime.Declare(save);
        }
    }

    public void AfterLoad(SimContext context)
    {
    }

    /// <summary>The one actor that has a request; another may only stand in the way.</summary>
    public EntityId OnlyWalker() => Movers().Single(id => World.Mover(id).Intent != MovementIntent.None);

    private List<EntityId> Movers() => Clock.Setup(context =>
    {
        var movers = new List<EntityId>();
        foreach (var id in context.Read(World.Movement.Movers))
        {
            movers.Add(id);
        }

        return movers;
    });

    public EntityId OnlyMover() => Movers().Single();

    public NavGame With(int x, int z)
    {
        World.Actor(x, z);
        return this;
    }

    public string OnlyContext() => World.Content.Contexts[System.Numerics.BitOperations.TrailingZeroCount(Clock.Setup(context =>
    {
        var masks = new List<ulong>();
        foreach (var id in context.Read(World.Navigation.Members))
        {
            masks.Add(context.Read(World.Navigation.Members).Get(id).Contexts);
        }

        return masks.Single();
    }))];
}

/// <summary>Movement that was under way when the game was saved finishes after the load.</summary>
public class MovementContinueTests
{

    // Route state is found again after a load.
    private static readonly string[] MovementRoutes =
        ["movement.movers/Route", "movement.movers/Leg", "movement.movers/Waypoint", "movement.movers/Maneuver.", "movement.movers/Progress."];

    private static async Task<NavGame> SaveAndLoad(Folder folder, NavGame original, Func<NavGame> compose)
    {
        var loaded = Saves.Loaded(original.SaveOnce(folder), compose);
        await Assert.That(Dumps.Differences(
            WorldDump.Of(original.Clock, MovementRoutes), WorldDump.Of(loaded.Clock, MovementRoutes))).IsEqualTo("");
        return loaded;
    }

    private static async Task Arrives(NavGame game, int x, int z)
    {
        var actor = game.OnlyMover();
        game.World.Run(100);
        await Assert.That(game.World.Inspect(game.World.Current(actor)).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(game.World.Position(actor)).IsEqualTo((x, z));
    }

    [Test]
    public async Task A_mover_part_way_along_its_route_arrives()
    {
        using var folder = new Folder();
        var manifest = NavWorld.Square().Restrict("ground", 1000, 0, 1100, 2000);
        NavGame Compose() => new(manifest);
        var game = Compose();
        var actor = game.World.Actor(100, 100);
        game.World.Go(actor, game.World.At(2500, 100));
        game.World.Run(6.05);
        await Assert.That(game.World.Mover(actor).Status).IsEqualTo(MovementStatus.Active);

        await Arrives(await SaveAndLoad(folder, game, Compose), 2500, 100);
    }

    [Test]
    public async Task A_mover_in_the_middle_of_a_local_detour_arrives()
    {
        using var folder = new Folder();
        var manifest = NavWorld.Square();
        NavGame Compose() => new(manifest, steering: new BoundaryLocomotion());
        var game = Compose();
        var actor = game.World.Actor(300, 500);
        game.World.Actor(700, 500);
        game.World.Go(actor, game.World.At(1500, 500));
        for (var i = 0; i < 200 && game.World.Mover(actor).Maneuver.Side == 0; i++)
        {
            game.World.Run(0.1);
        }

        await Assert.That(game.World.Mover(actor).Maneuver.Side).IsNotEqualTo((sbyte)0);

        var loaded = await SaveAndLoad(folder, game, Compose);
        var mover = loaded.OnlyWalker();
        loaded.World.Run(100);
        await Assert.That(loaded.World.Inspect(loaded.World.Current(mover)).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(loaded.World.Position(mover)).IsEqualTo((1500, 500));
    }

    [Test]
    public async Task A_mover_waiting_at_a_connection_can_complete_its_transition()
    {
        using var folder = new Folder();
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional: true);
        NavGame Compose() => new(manifest, [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }]);
        var game = Compose();
        var actor = game.World.Actor(100, 500);
        game.World.Go(actor, game.World.At(800, 800, "roof"));
        game.World.Run(10);
        await Assert.That(game.World.Mover(actor).Status).IsEqualTo(MovementStatus.AwaitingTransition);

        var loaded = await SaveAndLoad(folder, game, Compose);
        var mover = loaded.OnlyMover();
        var receipt = loaded.World.Current(mover);
        var state = loaded.World.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        var completed = loaded.Clock.Execute(loaded.World.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(completed.IsCommitted).IsTrue();
        await Arrives(loaded, 800, 800);
    }

    // A reordered manifest is another map and is refused, so another order is shown on the file's side.
    [Test]
    public async Task Contexts_and_connections_are_translated_by_name()
    {
        using var folder = new Folder();
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional: true)
            .Connect("ladder", "ground", (900, 900), "roof", (900, 900), bidirectional: true);
        NavGame Compose() => new(manifest, [NavWorld.Walker(connections: ["up", "ladder"]) with { Domains = ["land", "top"] }]);
        var game = Compose();
        var actor = game.World.Actor(100, 500);
        game.World.Go(actor, game.World.At(200, 500, "roof"));
        game.World.Run(10);
        var waiting = game.World.Mover(actor);
        await Assert.That(waiting.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        await Assert.That(game.World.Content.Connections[waiting.Connection].Id).IsEqualTo("up");

        var path = game.SaveOnce(folder);
        Tamper.SwapNames(path, "terrain.connections", "up", "ladder");
        var swapped = Saves.Loaded(path, Compose);
        await Assert.That(swapped.World.Content.Connections[swapped.World.Mover(swapped.OnlyMover()).Connection].Id).IsEqualTo("ladder");

        path = Compose().With(100, 500).SaveOnce(folder, "standing.save");
        Tamper.SwapNames(path, "terrain.contexts", "ground", "roof");
        var moved = Saves.Loaded(path, Compose);
        await Assert.That(moved.OnlyContext()).IsEqualTo("roof");
    }

    [Test]
    public async Task A_released_mover_of_a_game_without_activity_groups_loads()
    {
        using var folder = new Folder();
        var manifest = NavWorld.Square();
        NavGame Compose() => new(manifest);
        var game = Compose();
        var actor = game.World.Actor(100, 100);
        var receipt = game.World.Go(actor, game.World.At(500, 100));
        game.World.Run(1);
        await Assert.That(game.Clock.Execute(game.World.Movement.Release, receipt).IsCommitted).IsTrue();

        var loaded = await SaveAndLoad(folder, game, Compose);
        var mover = loaded.OnlyMover();
        var again = loaded.World.Go(mover, loaded.World.At(900, 100));
        loaded.World.Run(30);
        await Assert.That(loaded.World.Inspect(again).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_paused_walk_resumes_where_it_stopped()
    {
        using var folder = new Folder();
        var manifest = NavWorld.Square();
        NavGame Compose() => new(manifest, activities: true);
        var game = Compose();
        var actor = game.World.Actor(100, 100);
        var started = game.Clock.Execute(game.Walk!.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, game.World.At(2000, 100), default, default)));
        await Assert.That(started.IsCommitted).IsTrue();
        game.World.Run(3);
        await Assert.That(game.Clock.Execute(game.World.Runtime.Suspend, actor).IsCommitted).IsTrue();
        game.World.Run(5);

        var loaded = await SaveAndLoad(folder, game, Compose);
        var mover = loaded.OnlyMover();
        var where = loaded.World.Position(mover);
        loaded.World.Run(5);
        await Assert.That(loaded.World.Position(mover)).IsEqualTo(where);

        await Assert.That(loaded.Clock.Execute(loaded.World.Runtime.Resume, mover).IsCommitted).IsTrue();
        loaded.World.Run(0.5);
        await Assert.That(loaded.World.Position(mover).X - where.X).IsBetween(30, 60);
        loaded.World.Run(30);
        await Assert.That(loaded.Clock.Execute(loaded.World.Runtime.Status, mover)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(loaded.World.Position(mover)).IsEqualTo((2000, 100));
    }
}
