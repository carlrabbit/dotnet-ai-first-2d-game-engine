namespace Engine.Simulation.Tests;

/// <summary>A small catalog with simple synthetic maps, and a world around it.</summary>
internal sealed class Yard
{
    public const uint Wall = 1;
    public const uint Furniture = 2;
    public const int Solid = 0;
    public const int Cover = 1;

    public static readonly PhysicalCatalog Catalog = CreateCatalog();

    public Yard(int cellSize = 400)
    {
        Bodies = World.RegisterSpatial("bodies", Catalog, cellSize);
        Notes = World.RegisterComponent<TradeStats>("notes");
        Notes.Require("not negative", static (in TradeStats n) => n.Count >= 0);
    }

    public SimulationWorld World { get; } = new();

    public ComponentStore<SpatialBody> Bodies { get; }

    public ComponentStore<TradeStats> Notes { get; }

    public SpatialResults Results { get; } = new(1);

    public static SpatialBody At(string definition, int x, int z, float yaw = 0, int y = 0, int state = 0) =>
        new(new WorldPosition(x, y, z), new Yaw(yaw), Catalog.Id(definition), state);

    public EntityId Spawn(SpatialBody body) => World.Setup(context =>
    {
        var id = context.CreateEntity();
        context.Write(Bodies).Add(id, body);
        return id;
    });

    public T Run<T>(Func<Yard, SimContext, T> body) => World.Execute(
        Operation.Define<Yard, T>("yard", AccessSet.Exclusive, (context, yard) => body(yard, context)), this);

    public void Run(Action<Yard, SimContext> body) => Run((yard, context) =>
    {
        body(yard, context);
        return 0;
    });

    public EntityId[] Query(SpatialArea area, uint categories = SpatialReader.AllCategories) => Run((yard, context) =>
    {
        context.Spatial(Bodies).Query(in area, Results, categories);
        return Results.Items.ToArray();
    });

    /// <summary>Everything within a window of a point.</summary>
    public EntityId[] Near(int x, int z, int half = 10) => Query(new SpatialArea(x - half, z - half, x + half, z + half));

    public EntityId[] Overlapping(SpatialBody candidate, int role = Solid, int other = Solid, EntityId ignore = default) => Run((yard, context) =>
    {
        context.Spatial(Bodies).FindOverlaps(in candidate, role, other, Results, ignore);
        return Results.Items.ToArray();
    });

    public SpatialStatistics Statistics => Run((yard, context) => context.Spatial(Bodies).Statistics);

    private static PhysicalCatalog CreateCatalog()
    {
        static LocalBox Box(double minX, double maxX, double minZ, double maxZ, double height = 1) =>
            new(new MeterRange(minX, maxX), new MeterRange(0, height), new MeterRange(minZ, maxZ));

        static PhysicalState State(string name, uint categories, LocalBox bounds, GroundMask solid, MeterRange elevation, GroundMask? cover = null) =>
            new(name, categories, bounds,
            [
                new RoleGeometry("solid", solid, elevation),
                cover is null ? RoleGeometry.Empty("cover") : new RoleGeometry("cover", cover, elevation),
            ]);

        var crate = GroundMask.FromRows(0.5, -1, -1, "##", "##");
        var ell = GroundMask.FromRows(0.25, -2, -2, "####", "#...", "#...", "#..#");
        var beam = GroundMask.FromRows(0.01, -300, 0, new string('#', 600));
        var pillars = GroundMask.FromRows(0.5, -3, -3, "#....#", "......", "......", "......", "......", "#....#");
        var huge = GroundMask.FromRows(50, -2, -2, "#..#", "....", "....", "#..#");
        var door = GroundMask.FromRows(0.25, 0, 0, "####");
        var swung = GroundMask.FromRows(0.25, 0, 0, "#", "#", "#", "#");
        var low = new MeterRange(0, 1);
        return new PhysicalCatalog(
            ["solid", "cover"],
            [
                new PhysicalDefinition("crate", [State("whole", Furniture, Box(-0.5, 0.5, -0.5, 0.5), crate, low, crate)]),
                new PhysicalDefinition("ell", [State("whole", Wall, Box(-0.5, 0.5, -0.5, 0.5), ell, low)]),
                new PhysicalDefinition("beam", [State("whole", Wall, Box(-3, 3, 0, 0.01), beam, new MeterRange(2, 2.5))]),
                new PhysicalDefinition("pillars", [State("whole", Wall | Furniture, Box(-1.5, 1.5, -1.5, 1.5, 3), pillars, new MeterRange(0, 3))]),
                new PhysicalDefinition("huge", [State("whole", Wall, Box(-100, 100, -100, 100), huge, low)]),
                new PhysicalDefinition("door",
                [
                    State("closed", Wall, Box(0, 1, 0, 0.25), door, low),
                    State("open", Furniture, Box(0, 0.25, 0, 1), swung, low),
                ]),
            ]);
    }
}
