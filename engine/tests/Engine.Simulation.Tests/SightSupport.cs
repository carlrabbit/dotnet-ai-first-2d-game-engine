namespace Engine.Simulation.Tests;

/// <summary>Shapes chosen for obstruction: seams, holes, diagonal neighbours, baked yaw, roles and size.</summary>
internal static class SightCatalog
{
    public const int Vision = 0;
    public const int Movement = 1;

    public static readonly PhysicalCatalog Catalog = Create();

    public static readonly string[] Shapes = ["block", "ell", "ring", "diagonal", "table", "slab", "door", "baked", "huge", "offset"];

    public static SpatialBody At(string definition, int x, int z, float yaw = 0, int y = 0, int state = 0) =>
        new(new WorldPosition(x, y, z), new Yaw(yaw), Catalog.Id(definition), state);

    private static PhysicalCatalog Create()
    {
        static PhysicalState State(string name, GroundMask? vision, double low, double high, GroundMask? movement, float baked = 0) =>
            new(name, 1, new LocalBox(new(0, 0), new(low, high), new(0, 0)),
            [
                vision is null ? RoleGeometry.Empty("vision") : new RoleGeometry("vision", vision, new MeterRange(low, high)),
                movement is null ? RoleGeometry.Empty("movement") : new RoleGeometry("movement", movement, new MeterRange(low, high)),
            ])
            { BakedYawDegrees = baked };

        static PhysicalDefinition Plain(string name, GroundMask mask, double low = 0, double high = 2) =>
            new(name, [State("whole", mask, low, high, mask)]);

        var closed = GroundMask.FromRows(0.25, -2, -1, "####");
        var open = GroundMask.FromRows(0.25, -2, -1, "#", "#", "#", "#");
        var top = GroundMask.FromRows(0.5, -1, -1, "##", "##");
        return new PhysicalCatalog(
            ["vision", "movement"],
            [
                // Four 50 cm cells around the origin: two internal seams cross at the centre.
                Plain("block", top),
                Plain("ell", GroundMask.FromRows(0.5, -1, -1, "#.", "##")),
                Plain("ring", GroundMask.FromRows(0.4, -2, -2, "#####", "#...#", "#...#", "#...#", "#####")),
                Plain("diagonal", GroundMask.FromRows(0.5, -1, -1, "#.", ".#")),
                new PhysicalDefinition("table", [State("whole", null, 0, 0.8, top)]),
                Plain("slab", top, 2, 2.5),
                new PhysicalDefinition("door", [State("closed", closed, 0, 2, closed), State("open", open, 0, 2, open)]),
                new PhysicalDefinition("baked", [State("whole", GroundMask.FromRows(0.25, 0, 0, "#########"), 0, 1, top, baked: 30)]),
                Plain("huge", GroundMask.FromRows(20, -5, -5, "#.........", "..........", "....##....", "..........", ".........#"), 0, 3),
                Plain("offset", GroundMask.FromRows(0.1, 40, -73, "#.#.#.#.#", ".........", "#########"), -1, 1),
            ]);
    }
}

/// <summary>
/// A second opinion in world space: every occupied cell becomes a turned square column, and the segment is
/// clipped against its faces. It shares no code with the engine's local frame traversal and knows nothing of
/// seams, so it is asked only about segments that do not graze within <see cref="Margin"/>.
/// </summary>
internal static class SightOracle
{
    private const double Margin = 0.01;

    /// <returns>null when the answer depends on less than the margin.</returns>
    public static bool? Blocks(WorldPosition from, WorldPosition to, IEnumerable<SpatialBody> bodies, int role)
    {
        var all = bodies.ToArray();
        var shrunk = all.Any(b => Cells(from, to, b, role, -Margin));
        var grown = all.Any(b => Cells(from, to, b, role, Margin));
        return shrunk == grown ? shrunk : null;
    }

    private static bool Cells(WorldPosition from, WorldPosition to, SpatialBody body, int role, double grow)
    {
        var state = SightCatalog.Catalog.Definitions[body.Definition.Value - 1].States[body.State];
        var geometry = state.Geometry.Single(g => g.Role == SightCatalog.Catalog.Roles[role]);
        if (geometry.Mask is not { } mask)
        {
            return false;
        }

        var angle = ((double)body.Yaw.Degrees - state.BakedYawDegrees) * Math.PI / 180;
        var (c, s) = (Math.Cos(angle), Math.Sin(angle));
        var size = mask.CellSizeMeters * 100;
        for (var row = 0; row < mask.Height; row++)
        {
            for (var column = 0; column < mask.Width; column++)
            {
                if (!mask.IsSet(column, row))
                {
                    continue;
                }

                var x0 = (mask.OffsetX + column) * size;
                var z0 = (mask.OffsetZ + row) * size;
                // Positive yaw takes local +X toward world -Z.
                var corners = new (double X, double Z)[] { (x0, z0), (x0 + size, z0), (x0 + size, z0 + size), (x0, z0 + size) }
                    .Select(p => (X: body.Position.X + (p.X * c) + (p.Z * s), Z: body.Position.Z - (p.X * s) + (p.Z * c))).ToArray();
                double t0 = 0, t1 = 1;
                var centre = (X: corners.Average(p => p.X), Z: corners.Average(p => p.Z));
                var inside = true;
                for (var i = 0; i < 4 && inside; i++)
                {
                    var a = corners[i];
                    var b = corners[(i + 1) % 4];
                    var (nx, nz) = (b.Z - a.Z, a.X - b.X);
                    var length = Math.Sqrt((nx * nx) + (nz * nz));
                    (nx, nz) = (nx / length, nz / length);
                    if ((nx * (centre.X - a.X)) + (nz * (centre.Z - a.Z)) > 0)
                    {
                        (nx, nz) = (-nx, -nz);
                    }

                    var start = (nx * (from.X - a.X)) + (nz * (from.Z - a.Z)) - grow;
                    var step = (nx * ((double)to.X - from.X)) + (nz * ((double)to.Z - from.Z));
                    inside = Halfspace(ref t0, ref t1, start, step);
                }

                var low = body.Position.Y + (geometry.Elevation.Min * 100);
                var high = body.Position.Y + (geometry.Elevation.Max * 100);
                inside = inside &&
                    Halfspace(ref t0, ref t1, low - grow - from.Y, -((double)to.Y - from.Y)) &&
                    Halfspace(ref t0, ref t1, from.Y - high - grow, (double)to.Y - from.Y);
                if (inside && t1 > t0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Keeps the parameters where <c>start + t * step &lt; 0</c>.</summary>
    private static bool Halfspace(ref double t0, ref double t1, double start, double step)
    {
        if (step == 0)
        {
            return start < 0;
        }

        var t = -start / step;
        if (step > 0)
        {
            t1 = Math.Min(t1, t);
        }
        else
        {
            t0 = Math.Max(t0, t);
        }

        return t0 < t1;
    }
}

internal sealed class SightWorld
{
    public SightWorld(int cellSize = 400)
    {
        Bodies = World.RegisterSpatial("bodies", SightCatalog.Catalog, cellSize);
    }

    public SimulationWorld World { get; } = new();

    public ComponentStore<SpatialBody> Bodies { get; }

    public SegmentScratch Scratch { get; } = new();

    public EntityId Spawn(SpatialBody body) => World.Setup(context =>
    {
        var id = context.CreateEntity();
        context.Write(Bodies).Add(id, body);
        return id;
    });

    public T Run<T>(Func<SightWorld, SimContext, T> body) => World.Execute(
        Operation.Define<SightWorld, T>("sight", AccessSet.Exclusive, (context, world) => body(world, context)), this);

    public bool Blocked(WorldPosition from, WorldPosition to, int role = SightCatalog.Vision, EntityId ignore = default, EntityId also = default) =>
        Run((world, context) => context.Spatial(Bodies).IsObstructed(from, to, role, Scratch, ignore, also));
}
