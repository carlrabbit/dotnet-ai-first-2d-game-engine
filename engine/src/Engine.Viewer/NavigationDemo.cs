using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Navigation;
using Engine.Simulation;
using Engine.Simulation.Producer;

namespace Engine.Viewer;

/// <summary>
/// The fixture walker sent to a point on the plateau. Every pose shown is one the simulation committed:
/// the route goes around the free standing rock, stops at the foot of the stairs, continues after the game
/// completes the authored transition, and arrives in the upper context. Only the facing is presentation.
/// </summary>
public sealed class NavigationDemo
{
    public const int Radius = 25;

    private readonly SpritePackage _walker;
    private readonly SimulationCoordinator _clock;
    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly NavigationService _navigation;
    private readonly MovementService _movement;
    private readonly MovementReceipt _receipt; // Of the one destination request.
    private Yaw _facing;

    private NavigationDemo(TerrainScene scene, PhysicalCatalog catalog, SpritePackage walker)
    {
        Scene = scene;
        _walker = walker;
        var content = scene.Content;
        var world = new SimulationWorld();
        _clock = world.Coordinate();
        _bodies = world.RegisterSpatial("bodies", catalog);
        _navigation = NavigationService.Compose(
            world,
            content,
            _bodies,
            [
                new NavigationProfile
                {
                    Name = "walker",
                    Domains = ["walkable", "plateau"],
                    Radius = Radius,
                    ObstructionRole = "solid",
                    Connections = ["stairs"],
                },
            ]);
        _movement = MovementService.Compose(
            _navigation,
            _clock,
            SimulationDuration.FromMilliseconds(100),
            [new MovementPolicy { Name = "walk", Profile = "walker", Speed = 150 }]);

        var ground = content.Context("ground");
        Actor = _clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_bodies).Add(id, new SpatialBody(new WorldPosition(Start.X, 0, Start.Z), default, catalog.Id("walker")));
            context.Write(_navigation.Members).Add(id, _navigation.Actor(ground));
            context.Write(_movement.Interactions).Add(id, _movement.Interaction(Radius, "solid"));
            return id;
        });
        Require(_clock.Execute(_movement.Acquire, new MovementAcquire(Actor, 0)));
        var control = _clock.Execute(_movement.Current, Actor);
        Require(_clock.Execute(_movement.Destination, new MoveDestination(control, new NavPoint(content.Context("upper"), Goal.X, Goal.Z))));
        _receipt = _clock.Execute(_movement.Current, Actor);
    }

    public static (int X, int Z) Start => (-400, -200);

    public static (int X, int Z) Goal => (300, 100);

    public TerrainScene Scene { get; }

    public EntityId Actor { get; }

    public IReadOnlyList<SpritePackage> Packages => [.. Scene.Packages, _walker];

    public MovementStatus Status => _clock.Execute(_movement.Inspect, _receipt).Status;

    /// <summary>The committed pose and navigation context.</summary>
    public (WorldPosition Position, Yaw Facing, string Context) Pose => _clock.Setup(context =>
    {
        var member = context.Read(_navigation.Members).Get(Actor);
        var ordinal = BitOperations.TrailingZeroCount(member.Contexts);
        return (context.Read(_bodies).Get(Actor).Position, _facing, Scene.Content.Contexts[ordinal]);
    });

    public static NavigationDemo Load(string fixtures, string profile)
    {
        var scene = TerrainScene.Load(System.IO.Path.Combine(fixtures, "navigation.json"), profile);
        var directory = System.IO.Path.Combine(fixtures, "assets", $"walker_{profile}");
        var catalog = new PhysicalCatalog(
            ["solid"],
            [new PhysicalDefinition("walker", [ProducerPackage.Load(directory).State(new SampleSelection("standing", 1, [new RoleSelection("solid", "solid")]))])]);
        return new NavigationDemo(scene, catalog, SpritePackage.Load(directory));
    }

    /// <summary>
    /// Advances the simulation. A transition the walker waits at is this game's to decide: it is completed
    /// at the elevation the connection authors.
    /// </summary>
    public void Advance(SimulationDuration duration)
    {
        var before = Pose.Position;
        var state = _clock.Execute(_movement.Inspect, _receipt);
        if (state.Status == MovementStatus.AwaitingTransition)
        {
            var connection = Scene.Content.Connections[state.Connection];
            Require(_clock.Execute(
                _movement.CompleteTransition, new TransitionCompletion(_receipt, state.Transition, connection.To.Position.Y)));
            before = Pose.Position;
        }

        _clock.AdvanceBy(duration);
        var after = Pose.Position;
        if (after.X != before.X || after.Z != before.Z)
        {
            _facing = new Yaw((float)(-Math.Atan2(after.Z - before.Z, after.X - before.X) * 180 / Math.PI));
        }
    }

    public SpriteInstance Sprite((WorldPosition Position, Yaw Facing, string Context) pose, Camera camera) =>
        ViewFacing.Sprite("walker", _walker, TerrainScene.Metres(pose.Position), pose.Facing, camera);

    /// <summary>
    /// The viewer's <c>navigation-overhead</c> and <c>navigation-oblique</c> scenes: the journey is run once,
    /// and each frame shows the committed pose after another fifth of a second.
    /// </summary>
    public static DemoScene Demo(string name, string fixtures)
    {
        var demo = Load(fixtures, name switch
        {
            "navigation-overhead" => "top",
            "navigation-oblique" => "iso",
            _ => throw new ArgumentException($"unknown scene '{name}' (navigation-overhead, navigation-oblique)", nameof(name)),
        });
        var poses = new List<(WorldPosition, Yaw, string)> { demo.Pose };
        while (demo.Status is MovementStatus.Active or MovementStatus.AwaitingTransition or MovementStatus.Blocked && poses.Count < 200)
        {
            demo.Advance(SimulationDuration.FromMilliseconds(200));
            poses.Add(demo.Pose);
        }

        var camera = demo.Scene.View with { Target = new Vector3(-0.5f, 0, -0.5f), Zoom = 1.3f };
        return new DemoScene(name, camera, demo.Packages, frame => [demo.Sprite(poses[frame], camera)], poses.Count) { Field = demo.Scene.Field };
    }

    private static void Require(CommitResult result)
    {
        if (!result.IsCommitted)
        {
            throw new InvalidOperationException(result.Reason);
        }
    }
}
