using System.Text.Json;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>Extras of a workload beyond one walkable rectangle.</summary>
internal sealed record NavigationScene
{
    /// <summary>A roof over the whole rectangle, reached by a one way connection near the origin.</summary>
    public bool Roof { get; init; }

    /// <summary>One way connections to the roof, far from the queries.</summary>
    public int Irrelevant { get; init; }

    /// <summary>A strip of costly ground: least X, least Z, greatest X, greatest Z.</summary>
    public (int, int, int, int)? Mud { get; init; }

    /// <summary>How long a refused mover keeps trying; null for ever.</summary>
    public SimulationDuration? Tolerance { get; init; } = SimulationDuration.FromMilliseconds(1100);

    /// <summary>The local strategy walkers use.</summary>
    public string Locomotion { get; init; } = "direct";
}

/// <summary>
/// One walkable rectangle with one metre crates where asked, a walker of 30 cm radius, a cart of 1 m, and movers.
/// </summary>
internal sealed partial class NavigationWorkload
{
    public const int Radius = 30;

    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly PhysicalCatalog _catalog;
    private readonly Operation<NavigationQuery, RouteStatus> _find;
    private (NavPoint From, NavPoint To, int Profile) _ends;

    public NavigationWorkload(int width, int depth, int complexity = 32, long retained = 0, NavigationScene? scene = null)
    {
        scene ??= new NavigationScene();
        object Domain(string id, string context) => new
        {
            id,
            context,
            polygons = new[]
            {
                new
                {
                    outer = new[] { new { x = 0, z = 0 }, new { x = width, z = 0 }, new { x = width, z = depth }, new { x = 0, z = depth } },
                    holes = Array.Empty<object>(),
                },
            },
        };
        var path = Path.Combine(Path.GetTempPath(), $"nav-bench-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schemaVersion = 2,
            definitions = Array.Empty<object>(),
            placements = Array.Empty<object>(),
            contexts = scene.Roof ? new[] { "ground", "roof" } : ["ground"],
            materials = scene.Mud is var (x0, z0, x1, z1)
                ? new object[] { new { context = "ground", material = "mud", minX = x0, minZ = z0, maxX = x1, maxZ = z1 } }
                : [],
            restrictions = Array.Empty<object>(),
            connections = !scene.Roof
                ? []
                : Enumerable.Range(0, 1 + scene.Irrelevant).Select(i =>
                {
                    int x = i == 0 ? 500 : width / 2 + (i % 40 * 200), z = i == 0 ? 500 : depth / 2 + (i / 40 * 200);
                    return (object)new
                    {
                        id = i == 0 ? "up" : $"noise{i}",
                        from = new { context = "ground", x, y = 0, z },
                        to = new { context = "roof", x, y = 0, z },
                        bidirectional = false,
                    };
                }).ToArray(),
            navigationDomains = scene.Roof ? new[] { Domain("land", "ground"), Domain("top", "roof") } : [Domain("land", "ground")],
        }));
        var content = TerrainContent.Load(path);
        File.Delete(path);

        var block = GroundMask.Create(0.5, -1, -1, 2, 2, static (_, _) => true);
        var small = GroundMask.Create(0.2, -1, -1, 2, 2, static (_, _) => true);
        static PhysicalState State(GroundMask mask) =>
            new("solid", 1, new LocalBox(new(-0.5, -0.5), new(0, 1), new(-0.5, -0.5)), [new RoleGeometry("ground", mask, new MeterRange(0, 1))]);
        _catalog = new PhysicalCatalog(
            ["ground"], [new PhysicalDefinition("crate", [State(block)]), new PhysicalDefinition("person", [State(small)])]);

        var walker = new NavigationProfile
        {
            Name = "walker",
            Domains = scene.Roof ? ["land", "top"] : ["land"],
            Radius = Radius,
            ObstructionRole = "ground",
            Connections = scene.Roof ? [.. Enumerable.Range(0, 1 + scene.Irrelevant).Select(i => i == 0 ? "up" : $"noise{i}")] : [],
            MaterialCosts = scene.Mud is null ? new Dictionary<string, double>() : new Dictionary<string, double> { ["mud"] = 4 },
        };
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _bodies = world.RegisterSpatial("bodies", _catalog);
        Navigation = NavigationService.Compose(
            world, content, _bodies, [walker, walker with { Name = "cart", Radius = 100 }], new NavigationOptions(complexity, retained));
        Movement = MovementService.Compose(
            Navigation, Clock, SimulationDuration.FromMilliseconds(100), [new MovementPolicy { Name = "walk", Profile = "walker", Speed = 150, BlockedTolerance = scene.Tolerance, Locomotion = scene.Locomotion }],
            new MovementOptions
            {
                Locomotions =
                [
                    new SamplingLocomotion(), new BoundaryLocomotion(),
                    new SearchingLocomotion("searching", Engine.Navigation.Locomotion.Direct),
                    new GapKeeping("keeping-sampling", new SamplingLocomotion("kept")),
                ],
            });
        Ground = content.Context("ground");
        Roof = scene.Roof ? content.Context("roof") : Ground;
        _find = Operation.Define<NavigationQuery, RouteStatus>(
            "bench.find", Navigation.ReadAccess, (context, query) => FindCore(context, _ends.Profile, _ends.From, _ends.To, query));
    }

    public SimulationCoordinator Clock { get; }

    public NavigationService Navigation { get; }

    public MovementService Movement { get; }

    public TerrainContextId Ground { get; }

    public TerrainContextId Roof { get; }

    public NavPoint At(int x, int z) => new(Ground, x, z);

    public RouteStatus Find(NavPoint from, NavPoint to, NavigationQuery query, int profile = 0)
    {
        _ends = (from, to, profile);
        return Clock.Execute(_find, query);
    }

    public EntityId Crate(int x, int z) => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        context.Write(_bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), default, _catalog.Id("crate")));
        context.Write(Navigation.Members).Add(id, Navigation.Structural(Ground));
        return id;
    });

    public void Move(EntityId id, int x, int z) => Clock.Setup(context =>
    {
        context.Write(_bodies).Set(id, context.Read(_bodies).Get(id) with { Position = new WorldPosition(x, 0, z) });
        return true;
    });

    /// <summary>Crates every <paramref name="spacing"/> centimetres, offset from the movers' lanes.</summary>
    public int Crates(int width, int depth, int spacing)
    {
        var count = 0;
        for (var z = spacing; z < depth; z += spacing)
        {
            for (var x = spacing; x < width; x += spacing)
            {
                Crate(x, z);
                count++;
            }
        }

        return count;
    }

    /// <summary>A closed square of crates, 6 m across.</summary>
    public void Enclose(int x, int z)
    {
        for (var i = 0; i <= 600; i += 100)
        {
            Crate(x - 300 + i, z - 300);
            Crate(x - 300 + i, z + 300);
            if (i is > 0 and < 600)
            {
                Crate(x - 300, z - 300 + i);
                Crate(x + 300, z - 300 + i);
            }
        }
    }

    /// <summary>
    /// Movers in rows 4 m apart both ways, all heading +Z: by held direction, or to a destination
    /// <paramref name="distance"/> centimetres ahead.
    /// </summary>
    public void Movers(int count, bool destinations, int distance)
    {
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        for (var i = 0; i < count; i++)
        {
            int x = 1_000 + (i % columns * 400), z = 1_000 + (i / columns * 400);
            var actor = Clock.Setup(context =>
            {
                var id = context.CreateEntity();
                context.Write(_bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), default, _catalog.Id("person")));
                context.Write(Navigation.Members).Add(id, Navigation.Actor(Ground));
                context.Write(Movement.Interactions).Add(id, Movement.Interaction(Radius, "ground"));
                return id;
            });
            Clock.Execute(Movement.Acquire, new MovementAcquire(actor, 0));
            var receipt = Clock.Execute(Movement.Current, actor);
            if (destinations)
            {
                Clock.Execute(Movement.Destination, new MoveDestination(receipt, At(x, z + distance)));
            }
            else
            {
                Clock.Execute(Movement.Direction, new MoveDirection(receipt, 0, 1));
            }
        }
    }

    /// <summary>Movers 1.5 m apart who all want the middle of their block: a crowd that keeps deciding.</summary>
    public MovementReceipt Crowd(int count)
    {
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var middle = 1_000 + (columns * 75);
        MovementReceipt first = default;
        for (var i = 0; i < count; i++)
        {
            int x = 1_000 + (i % columns * 150), z = 1_000 + (i / columns * 150);
            var actor = Clock.Setup(context =>
            {
                var id = context.CreateEntity();
                context.Write(_bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), default, _catalog.Id("person")));
                context.Write(Navigation.Members).Add(id, Navigation.Actor(Ground));
                context.Write(Movement.Interactions).Add(id, Movement.Interaction(Radius, "ground"));
                return id;
            });
            Clock.Execute(Movement.Acquire, new MovementAcquire(actor, 0));
            var receipt = Clock.Execute(Movement.Current, actor);
            Clock.Execute(Movement.Destination, new MoveDestination(receipt, At(middle, middle)));
            if (i == 0)
            {
                first = receipt;
            }
        }

        return first;
    }

    /// <summary>Summaries and detail meshes constructed so far.</summary>
    public (long Areas, long Meshes) Built
    {
        get
        {
            var s = Navigation.Statistics;
            return (s.SummariesBuilt, s.MeshesBuilt);
        }
    }

    public long Dropped => Navigation.Statistics.SummariesDropped;

    public long RetainedBytes => Navigation.Statistics.StrategicBytes + Navigation.Statistics.MeshBytes;

    public object Snapshot => Navigation.Statistics;

    public static int Detailed(NavigationQuery query) => query.Detailed;

    public void Tick() => Clock.AdvanceBy(SimulationDuration.FromMilliseconds(100));
}
