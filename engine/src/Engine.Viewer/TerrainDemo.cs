using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;
using Engine.Simulation.Producer;

namespace Engine.Viewer;

/// <summary>
/// A walker on the fixture terrain. The walker is an ordinary physical body moved along an authored
/// script; heights on the stairs are positions the script states, never read from the terrain.
/// </summary>
public sealed class TerrainDemo
{
    private readonly Operation<SpatialBody, int> _move;
    private readonly Operation<int, SpatialBody> _read;
    private readonly SpritePackage _walker;
    private EntityId _id;

    private TerrainDemo(TerrainScene scene, PhysicalCatalog catalog, SpritePackage walker)
    {
        Scene = scene;
        _walker = walker;
        World = new SimulationWorld();
        var bodies = World.RegisterSpatial("bodies", catalog);
        var start = new SpatialBody(Path[0].Position, Path[0].Yaw, catalog.Id("walker"));
        var spawn = Operation.Define<SpatialBody, CommitResult>("spawn", AccessSet.Exclusive, (context, body) =>
            context.Atomic(body, (scope, wanted) =>
            {
                _id = scope.CreateEntity();
                scope.Write(bodies).Add(_id, in wanted);
                return Decision.Commit;
            }));
        World.Execute(spawn, start);
        _move = Operation.Define<SpatialBody, int>("walk", AccessSet.Of(Access.Write(bodies)), (context, body) =>
        {
            context.Write(bodies).Set(_id, body);
            return 0;
        });
        _read = Operation.Define<int, SpatialBody>("present", AccessSet.Of(Access.Read(bodies)), (context, _) => context.Read(bodies).Get(_id));
        Definition = start.Definition;
    }

    public TerrainScene Scene { get; }

    public SimulationWorld World { get; }

    public PhysicalDefinitionId Definition { get; }

    public IReadOnlyList<SpritePackage> Packages => [.. Scene.Packages, _walker];

    /// <summary>
    /// The authored walk: behind the free-standing rock, to the foot of the stairs, up its five treads and
    /// onto the plateau.
    /// </summary>
    public static IReadOnlyList<(WorldPosition Position, Yaw Yaw)> Path { get; } =
    [
        (new(-400, 0, -200), new(0)),
        (new(-200, 0, -190), new(0)),
        (new(-80, 0, -100), new(315)),
        (new(-80, 0, 0), new(0)),
        (new(-30, 20, 0), new(0)),
        (new(10, 40, 0), new(0)),
        (new(50, 60, 0), new(0)),
        (new(90, 80, 0), new(0)),
        (new(130, 100, 0), new(0)),
        (new(250, 100, 0), new(0)),
        (new(300, 100, 100), new(270)),
    ];

    /// <summary>Walks up from the start directory to the committed terrain fixtures.</summary>
    public static string FindFixtures(string? start = null)
    {
        for (var at = new DirectoryInfo(start ?? AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = System.IO.Path.Combine(at.FullName, "tests", "fixtures", "terrain");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/terrain was not found");
    }

    public static TerrainDemo Load(string fixtures, string profile)
    {
        var scene = TerrainScene.Load(System.IO.Path.Combine(fixtures, "scene.json"), profile);
        var directory = System.IO.Path.Combine(fixtures, "assets", $"walker_{profile}");
        var catalog = new PhysicalCatalog(
            ["solid"],
            [new PhysicalDefinition("walker", [ProducerPackage.Load(directory).State(new SampleSelection("standing", 1, [new RoleSelection("solid", "solid")]))])]);
        return new TerrainDemo(scene, catalog, SpritePackage.Load(directory));
    }

    /// <summary>Moves the walker to a step of the path and returns its sprite from the committed body.</summary>
    public SpriteInstance Walk(int step, Camera camera)
    {
        var (position, yaw) = Path[step];
        World.Execute(_move, new SpatialBody(position, yaw, Definition));
        var body = World.Execute(_read, 0);
        return ViewFacing.Sprite("walker", _walker, TerrainScene.Metres(body.Position), body.Yaw, camera);
    }

    /// <summary>The viewer's <c>terrain-overhead</c> and <c>terrain-oblique</c> scenes, one frame per step.</summary>
    public static DemoScene Demo(string name, string fixtures)
    {
        var demo = Load(fixtures, name switch
        {
            "terrain-overhead" => "top",
            "terrain-oblique" => "iso",
            _ => throw new ArgumentException($"unknown scene '{name}' (terrain-overhead, terrain-oblique)", nameof(name)),
        });
        var camera = demo.Scene.View with { Target = new Vector3(-0.5f, 0, -0.5f), Zoom = 1.3f };
        return new DemoScene(name, camera, demo.Packages, step => [demo.Walk(step, camera)], Path.Count) { Field = demo.Scene.Field };
    }
}
