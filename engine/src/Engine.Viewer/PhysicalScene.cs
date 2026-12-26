using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;
using Engine.Simulation.Producer;

namespace Engine.Viewer;

/// <summary>
/// A yard of produced physical objects. The simulation owns pose and state; this host, which alone knows both
/// libraries, reads detached values and submits sprites. Nothing here is authoritative.
/// </summary>
public sealed class PhysicalScene
{
    public const string Solid = "solid";
    public const uint Barrier = 1;
    public const uint Passage = 2;

    private readonly Dictionary<(int Definition, int State), SpritePackage> _visuals;
    private readonly Operation<List<(EntityId Id, SpatialBody Body)>, int> _detach;

    private PhysicalScene(
        SimulationWorld world,
        ComponentStore<SpatialBody> bodies,
        PhysicalCatalog catalog,
        Dictionary<(int, int), SpritePackage> visuals)
    {
        World = world;
        Bodies = bodies;
        Catalog = catalog;
        _visuals = visuals;
        _detach = Operation.Define<List<(EntityId, SpatialBody)>, int>("present", AccessSet.Of(Access.Read(bodies)), (context, into) =>
        {
            var reader = context.Read(bodies);
            foreach (var id in reader)
            {
                into.Add((id, reader.Get(id)));
            }

            return into.Count;
        });
        Packages = [.. visuals.Values];
    }

    public SimulationWorld World { get; }

    public ComponentStore<SpatialBody> Bodies { get; }

    public PhysicalCatalog Catalog { get; }

    /// <summary>Every visual package of the view this scene was loaded for.</summary>
    public IReadOnlyList<SpritePackage> Packages { get; }

    /// <summary>Walks up from the start directory to the committed physical fixtures.</summary>
    public static string FindFixtures(string? start = null)
    {
        for (var at = new DirectoryInfo(start ?? AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "tests", "fixtures", "spatial");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/spatial was not found");
    }

    /// <summary>
    /// The shared definitions, from the produced ground maps, and the matching visuals of one view:
    /// <c>top</c> (freely rotated in an exact overhead view) or <c>iso</c> (eight authored directions).
    /// </summary>
    public static PhysicalScene Load(string fixtures, string view)
    {
        PhysicalState State(string asset, string state, uint categories) =>
            ProducerPackage.Load(Path.Combine(fixtures, $"{asset}_{view}"))
                .State(new SampleSelection(state, categories, [new RoleSelection(Solid, Solid)]));

        var catalog = new PhysicalCatalog(
            [Solid],
            [
                new PhysicalDefinition("barricade", [State("barricade", "standing", Barrier)]),
                new PhysicalDefinition("gate", [State("gate_closed", "closed", Barrier | Passage), State("gate_open", "open", Passage)]),
            ]);
        SpritePackage Visual(string asset) => SpritePackage.Load(Path.Combine(fixtures, $"{asset}_{view}"));
        var barricade = catalog.Id("barricade").Value;
        var gate = catalog.Id("gate").Value;
        var visuals = new Dictionary<(int, int), SpritePackage>
        {
            [(barricade, 0)] = Visual("barricade"),
            [(gate, catalog.State("gate", "closed"))] = Visual("gate_closed"),
            [(gate, catalog.State("gate", "open"))] = Visual("gate_open"),
        };
        var world = new SimulationWorld();
        return new PhysicalScene(world, world.RegisterSpatial("bodies", catalog), catalog, visuals);
    }

    /// <summary>Creates an entity with a body, only if it overlaps no solid geometry: check and commit are one step.</summary>
    public bool TryPlace(in SpatialBody body, out EntityId placed)
    {
        var id = default(EntityId);
        var results = new SpatialResults();
        var operation = Operation.Define<SpatialBody, CommitResult>("place", AccessSet.Exclusive, (context, candidate) =>
            context.Atomic(candidate, (scope, wanted) =>
            {
                var role = Catalog.Role(Solid);
                scope.Spatial(Bodies).FindOverlaps(in wanted, role, role, results);
                if (results.Count != 0)
                {
                    return Decision.Reject("occupied");
                }

                id = scope.CreateEntity();
                scope.Write(Bodies).Add(id, in wanted);
                return Decision.Commit;
            }));
        var committed = World.Execute(operation, body).IsCommitted;
        placed = committed ? id : default;
        return committed;
    }

    /// <summary>A small yard: barricades at several headings and a closed and an open gate.</summary>
    public void Arrange()
    {
        var barricade = Catalog.Id("barricade");
        var gate = Catalog.Id("gate");
        SpatialBody[] yard =
        [
            new(new WorldPosition(200, 0, 200), new Yaw(0), barricade),
            new(new WorldPosition(550, 0, 220), new Yaw(90), barricade),
            new(new WorldPosition(900, 0, 250), new Yaw(225), barricade),
            new(new WorldPosition(250, 0, 600), new Yaw(0), gate, Catalog.State("gate", "closed")),
            new(new WorldPosition(580, 0, 620), new Yaw(45), gate, Catalog.State("gate", "open")),
            new(new WorldPosition(920, 0, 620), new Yaw(315), barricade),
        ];
        foreach (var body in yard)
        {
            if (!TryPlace(in body, out _))
            {
                throw new InvalidOperationException($"the yard layout overlaps at {body.Position}");
            }
        }
    }

    /// <summary>
    /// Sprites for the committed bodies, in metres relative to <paramref name="origin"/> so that large world
    /// coordinates keep their precision. An exact overhead camera rotates the sprite by the physical yaw;
    /// otherwise the authored direction nearest to it is shown, while the body keeps its free yaw.
    /// </summary>
    public IReadOnlyList<SpriteInstance> Instances(Camera camera, WorldPosition origin = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var bodies = new List<(EntityId Id, SpatialBody Body)>();
        World.Execute(_detach, bodies);
        var overhead = camera.ElevationDegrees == 90;
        return
        [
            .. bodies.Select(item =>
            {
                var (id, body) = item;
                var package = _visuals[(body.Definition.Value, body.State)];
                var position = new Vector3(
                    (float)(((long)body.Position.X - origin.X) / 100.0),
                    (float)(((long)body.Position.Y - origin.Y) / 100.0),
                    (float)(((long)body.Position.Z - origin.Z) / 100.0));
                var sprite = new SpriteInstance(id.ToString(), package, position);
                return overhead
                    ? sprite with { YawDegrees = body.Yaw.Degrees }
                    : sprite with { Direction = NearestDirection(package, camera.AzimuthDegrees - body.Yaw.Degrees) };
            }),
        ];
    }

    /// <summary>Seeing an object turned by yaw equals seeing it unturned from azimuth camera - yaw.</summary>
    private static int NearestDirection(SpritePackage package, float azimuth)
    {
        var best = 0;
        for (var i = 1; i < package.Directions.Count; i++)
        {
            if (Distance(package.Directions[i].AzimuthDegrees, azimuth) < Distance(package.Directions[best].AzimuthDegrees, azimuth))
            {
                best = i;
            }
        }

        return best;

        static float Distance(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360));
    }

    /// <summary>The viewer's <c>yard-overhead</c> and <c>yard-oblique</c> scenes.</summary>
    public static DemoScene Demo(string name, string fixtures)
    {
        var overhead = name switch
        {
            "yard-overhead" => true,
            "yard-oblique" => false,
            _ => throw new ArgumentException($"unknown scene '{name}' (yard-overhead, yard-oblique)", nameof(name)),
        };
        var scene = Load(fixtures, overhead ? "top" : "iso");
        scene.Arrange();
        var camera = new Camera(0, overhead ? 90 : 35, 40) { Target = new Vector3(5.6f, 0, 4.2f), Zoom = 1.2f };
        var instances = scene.Instances(camera);
        return new DemoScene(name, camera, scene.Packages, _ => instances, 1);
    }
}
