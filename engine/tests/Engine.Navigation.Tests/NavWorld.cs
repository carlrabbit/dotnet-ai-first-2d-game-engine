global using Engine.Gameplay;
global using Engine.Gameplay.Activities;
global using Engine.Navigation;
global using Engine.Simulation;

using System.Text.Json;

namespace Engine.Navigation.Tests;

/// <summary>A hand authored resolved exchange v2 manifest.</summary>
internal sealed class Manifest
{
    private readonly List<object> _domains = [];
    private readonly List<object> _restrictions = [];
    private readonly List<object> _materials = [];
    private readonly List<object> _connections = [];
    private readonly List<string> _contexts = ["ground"];

    public Manifest Context(string name)
    {
        _contexts.Add(name);
        return this;
    }

    public static (int X, int Z)[] Box(int x0, int z0, int x1, int z1) => [(x0, z0), (x1, z0), (x1, z1), (x0, z1)];

    public Manifest Domain(string id, string context, (int X, int Z)[] outer, params (int X, int Z)[][] holes)
    {
        _domains.Add(new { id, context, polygons = new[] { Polygon(outer, holes) } });
        return this;
    }

    public Manifest Domain(string id, string context, params object[] polygons)
    {
        _domains.Add(new { id, context, polygons });
        return this;
    }

    public static object Polygon((int X, int Z)[] outer, params (int X, int Z)[][] holes) => new
    {
        outer = outer.Select(p => new { x = p.X, z = p.Z }),
        holes = holes.Select(h => h.Select(p => new { x = p.X, z = p.Z })),
    };

    public Manifest Restrict(string context, int x0, int z0, int x1, int z1)
    {
        _restrictions.Add(new { context, minX = x0, minZ = z0, maxX = x1, maxZ = z1 });
        return this;
    }

    public Manifest Material(string material, int x0, int z0, int x1, int z1, string context = "ground")
    {
        _materials.Add(new { context, material, minX = x0, minZ = z0, maxX = x1, maxZ = z1 });
        return this;
    }

    public Manifest Connect(string id, string from, (int X, int Z) a, string to, (int X, int Z) b, bool bidirectional = false, int toY = 0)
    {
        _connections.Add(new
        {
            id,
            from = new { context = from, x = a.X, y = 0, z = a.Z },
            to = new { context = to, x = b.X, y = toY, z = b.Z },
            bidirectional,
        });
        return this;
    }

    public string Json(int version = 2)
    {
        var manifest = new Dictionary<string, object>
        {
            ["schemaVersion"] = version,
            ["definitions"] = Array.Empty<object>(),
            ["placements"] = Array.Empty<object>(),
            ["contexts"] = _contexts,
            ["materials"] = _materials,
            ["restrictions"] = _restrictions,
            ["connections"] = _connections,
            ["navigationDomains"] = _domains,
        };
        if (version >= TerrainContent.PhysicalSchemaVersion)
        {
            manifest["physicalDefinitions"] = Array.Empty<object>();
            manifest["physicalPlacements"] = Array.Empty<object>();
        }

        return JsonSerializer.Serialize(manifest);
    }

    public TerrainContent Load(int version = 2) => Load(Json(version));

    public static TerrainContent Load(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"nav-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        try
        {
            return TerrainContent.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

internal sealed class NavWorld
{
    public const int Radius = 30;

    /// <summary>The finest partitioning, so that behaviour is tested across many leaves.</summary>
    public const int Small = 8;

    public static readonly PhysicalCatalog Catalog = new(["ground", "hit"],
    [
        // A one metre block centred on its origin.
        Solid("crate", GroundMask.FromRows(1, 0, 0, "#"), -0.5),
        Solid("pebble", GroundMask.FromRows(0.1, 0, 0, "#"), 0),

        // A thin fence, 10 cm deep and 6 m along X from its origin.
        Solid("fence", GroundMask.Create(0.1, 0, 0, 60, 1, static (_, _) => true), 0),

        // Two cells that only share a corner.
        Solid("diagonal", GroundMask.FromRows(1, -1, -1, "#.", ".#"), 0),

        // An L of 50 cm cells produced at a baked heading of 90 degrees.
        Solid("ell", GroundMask.FromRows(0.5, 0, 0, "###", "#..", "#.."), 0, baked: 90),
        new PhysicalDefinition("gate",
        [
            State("open", null, 0, 0),
            State("shut", GroundMask.Create(0.5, 0, 0, 1, 12, static (_, _) => true), 0, 0),
        ]),
        Solid("person", GroundMask.FromRows(0.2, -1, -1, "##", "##"), 0),

        // People of other categories, and a 1 m block of many cells.
        Person("red", 2),
        Person("blue", 4),
        new PhysicalDefinition("block", [State("solid", GroundMask.Create(0.1, -5, -5, 10, 10, static (_, _) => true), 0, 0)]),
    ]);

    public NavWorld(
        Manifest manifest,
        NavigationProfile[]? profiles = null,
        MovementPolicy[]? policies = null,
        NavigationOptions? options = null,
        int intervalMs = 100,
        TerrainContent? content = null,
        Func<SimulationCoordinator, ActivityRuntime, ActivityGroup[]>? groups = null,
        MovementOptions? movement = null,
        PhysicalCatalog? catalog = null)
    {
        World = new SimulationWorld();
        Clock = World.Coordinate();
        Content = content ?? manifest.Load();
        Physical = catalog ?? Catalog;
        Bodies = World.RegisterSpatial("bodies", Physical);
        Navigation = NavigationService.Compose(World, Content, Bodies, profiles ?? [Walker()], options ?? new NavigationOptions(Small));
        Runtime = new ActivityRuntime(Clock);
        Groups = groups?.Invoke(Clock, Runtime) ?? [];
        Movement = MovementService.Compose(
            Navigation, Clock, SimulationDuration.FromMilliseconds(intervalMs), policies ?? [Walk()], movement ?? new MovementOptions(), Groups);
    }

    public SimulationWorld World { get; }

    public SimulationCoordinator Clock { get; }

    public TerrainContent Content { get; }

    /// <summary>The catalog of this world's bodies.</summary>
    public PhysicalCatalog Physical { get; }

    public ComponentStore<SpatialBody> Bodies { get; }

    public NavigationService Navigation { get; }

    public MovementService Movement { get; }

    public ActivityRuntime Runtime { get; }

    public ActivityGroup[] Groups { get; }

    public static NavigationProfile Walker(string name = "walker", int radius = Radius, params string[] connections) => new()
    {
        Name = name,
        Domains = ["land"],
        Radius = radius,
        ObstructionRole = "ground",
        Connections = connections,
    };

    public static MovementPolicy Walk(string name = "walk", string profile = "walker", double speed = 100) =>
        new() { Name = name, Profile = profile, Speed = speed };

    public static Manifest Square(int size = 3000) => new Manifest().Domain("land", "ground", Manifest.Box(0, 0, size, size));

    public TerrainContextId Ground => Content.Context("ground");

    public NavPoint At(int x, int z, string context = "ground") => new(Content.Context(context), x, z);

    public EntityId Structure(string definition, int x, int z, float yaw = 0, int state = 0, string context = "ground") => Clock.Setup(c =>
    {
        var id = c.CreateEntity();
        c.Write(Bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), new Yaw(yaw), Physical.Id(definition), state));
        c.Write(Navigation.Members).Add(id, Navigation.Structural(Content.Context(context)));
        return id;
    });

    /// <summary>An actor with a body circle that is kept apart from the categories it names.</summary>
    public EntityId Actor(
        int x, int z, string context = "ground", string definition = "person", uint collides = uint.MaxValue)
    {
        var id = Passive(x, z, context, definition);
        Interact(id, collides);
        return id;
    }

    /// <summary>An actor with no interaction: only its map stands in others' way.</summary>
    public EntityId Passive(int x, int z, string context = "ground", string definition = "person") => Clock.Setup(c =>
    {
        var id = c.CreateEntity();
        c.Write(Bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), default, Physical.Id(definition)));
        c.Write(Navigation.Members).Add(id, Navigation.Actor(Content.Context(context)));
        return id;
    });

    /// <summary>Gives an actor its interaction, or replaces it.</summary>
    public void Interact(EntityId id, uint collides, int radius = Radius) => Clock.Setup(c =>
    {
        var interactions = c.Write(Movement.Interactions);
        var value = Movement.Interaction(radius, "ground", collides);
        if (interactions.Has(id))
        {
            interactions.Set(id, value);
        }
        else
        {
            interactions.Add(id, value);
        }

        return true;
    });

    public T Edit<T>(SetupBody<T> body) => Clock.Setup(body);

    public SpatialBody Body(EntityId id) => Clock.Setup(c => c.Read(Bodies).Get(id));

    public (int X, int Z) Position(EntityId id)
    {
        var p = Body(id).Position;
        return (p.X, p.Z);
    }

    public Mover Mover(EntityId id) => Clock.Setup(c => c.Read(Movement.Movers).Get(id));

    public MovementReceipt Acquire(EntityId actor, string policy = "walk")
    {
        var result = Clock.Execute(Movement.Acquire, new MovementAcquire(actor, Movement.PolicyIndex(policy)));
        if (!result.IsCommitted)
        {
            throw new InvalidOperationException(result.Reason);
        }

        return Clock.Execute(Movement.Current, actor);
    }

    public MovementReceipt Go(EntityId actor, NavDestination goal, string policy = "walk")
    {
        var receipt = Acquire(actor, policy);
        Clock.Execute(Movement.Destination, new MoveDestination(receipt, goal));
        return Current(actor);
    }

    /// <summary>The receipt of the actor's current request.</summary>
    public MovementReceipt Current(EntityId actor) => Clock.Execute(Movement.Current, actor);

    public MovementState Inspect(MovementReceipt receipt) => Clock.Execute(Movement.Inspect, receipt);

    public void Run(double seconds)
    {
        var result = Clock.AdvanceBy(SimulationDuration.FromMicroseconds((long)(seconds * 1e6)));
        if (result.Status != AdvanceStatus.Reached || result.Rejected != 0)
        {
            throw new InvalidOperationException($"advancement {result} {(result.Status == AdvanceStatus.Faulted ? string.Join(";", Clock.Fault!.Work.Select(f => f.Error.ToString())) : "")}");
        }
    }

    public (RouteStatus Status, NavigationQuery Query) Find(NavPoint from, NavPoint to, string profile = "walker")
    {
        var query = new NavigationQuery();
        var status = Edit(c => Navigation.Find(c, Navigation.ProfileIndex(profile), from, to, query));
        return (status, query);
    }

    public bool Clear(double x0, double z0, double x1, double z1, string profile = "walker", string context = "ground") =>
        Edit(c => Navigation.IsClear(c, Navigation.ProfileIndex(profile), Content.Context(context), x0, z0, x1, z1));

    /// <summary>Builds every summary of a context.</summary>
    public void Prepare(string context = "ground", string profile = "walker") => Edit(c =>
    {
        Navigation.Prepare(
            c, Navigation.ProfileIndex(profile), Content.Context(context),
            new SpatialArea(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue));
        return true;
    });

    /// <summary>The route's length from its start, following the waypoints.</summary>
    public static double Length(NavPoint start, ReadOnlySpan<RouteWaypoint> points)
    {
        double x = start.X, z = start.Z, total = 0;
        foreach (var p in points)
        {
            total += Math.Sqrt(((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z)));
            (x, z) = (p.X, p.Z);
        }

        return total;
    }

    private static PhysicalState State(string name, GroundMask? mask, double offset, float baked)
    {
        var geometry = mask is null ? RoleGeometry.Empty("ground") : new RoleGeometry("ground", mask, new MeterRange(0, 1));
        var hit = mask is null ? RoleGeometry.Empty("hit") : new RoleGeometry("hit", mask, new MeterRange(0, 1));
        return new PhysicalState(name, 1, new LocalBox(new(offset, offset), new(0, 1), new(offset, offset)), [geometry, hit])
        {
            BakedYawDegrees = baked,
        };
    }

    private static PhysicalDefinition Person(string name, uint categories) =>
        new(name, [State("solid", GroundMask.FromRows(0.2, -1, -1, "##", "##"), 0, 0) with { Categories = categories }]);

    private static PhysicalDefinition Solid(string name, GroundMask mask, double centre, float baked = 0) =>
        new(name, [State("solid", centre == 0 ? mask : Centred(mask), 0, baked)]);

    private static GroundMask Centred(GroundMask mask) => GroundMask.Create(mask.CellSizeMeters / 2, -1, -1, 2, 2, static (_, _) => true);
}
