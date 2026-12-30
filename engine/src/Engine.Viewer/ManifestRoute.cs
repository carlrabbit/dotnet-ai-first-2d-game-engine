using System.Numerics;
using System.Text.Json;
using Engine.Navigation;
using Engine.Simulation;
using Engine.Simulation.Producer;

namespace Engine.Viewer;

/// <summary>A planar point of a named context, in centimetres.</summary>
public sealed record CheckPoint(string Context, int X, int Z);

/// <summary>Who walks: authored domains, permitted connections and clearance in centimetres.</summary>
public sealed record CheckWalker(string Name, IReadOnlyList<string> Domains, IReadOnlyList<string> Connections, int Radius);

/// <summary>A route query and the <see cref="RouteStatus"/> name it must yield.</summary>
public sealed record CheckRoute(string Name, string Walker, CheckPoint From, CheckPoint To, string Expect);

/// <summary>A segment query against one physical role. Coordinates are world centimetres.</summary>
public sealed record CheckSegment(string Name, string Role, WorldPoint From, WorldPoint To, bool Blocked);

public sealed record WorldPoint(int X, int Y, int Z);

/// <summary>What a resolved manifest is expected to do, authored beside it.</summary>
public sealed record ManifestChecks(
    string Profile,
    IReadOnlyList<string> RequiredRoles,
    IReadOnlyList<CheckWalker> Walkers,
    IReadOnlyList<CheckRoute> Routes,
    IReadOnlyList<CheckSegment> Sight)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public static ManifestChecks Load(string path) =>
        JsonSerializer.Deserialize<ManifestChecks>(File.ReadAllText(path), Options)
            ?? throw new JsonException($"'{path}' holds no checks");
}

public sealed record CheckResult(string Kind, string Name, string Expected, string Actual)
{
    public bool Passed => Expected == Actual;
}

/// <summary>What the engine's own loaders made of a manifest, and how each check came out.</summary>
public sealed record ManifestReport(
    int SchemaVersion,
    float ElevationDegrees,
    float AzimuthDegrees,
    float PixelsPerUnit,
    int Packages,
    int Placements,
    int PhysicalPlacements,
    long PhysicalRetainedBytes,
    IReadOnlyList<CheckResult> Results)
{
    public bool Passed => Results.All(r => r.Passed);
}

/// <summary>
/// Headless acceptance of an exported manifest through the runtime's consumers: the manifest itself is
/// loaded by the terrain, scene and physical loaders and queried through navigation and segment obstruction.
/// </summary>
public static class ManifestRoute
{
    private const string Walking = "walking";

    public static ManifestReport Verify(string manifestPath, ManifestChecks checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var scene = TerrainScene.Load(manifestPath, checks.Profile);
        var content = scene.Content;
        var field = TerrainPhysicalLoader.Load(content, checks.RequiredRoles);
        var results = new List<CheckResult>();
        var scratch = new SegmentScratch();
        foreach (var segment in checks.Sight)
        {
            var blocked = field.IsObstructed(
                Point(segment.From), Point(segment.To), field.Catalog.Role(segment.Role), scratch);
            results.Add(new CheckResult(
                "sight", segment.Name, segment.Blocked ? "blocked" : "clear", blocked ? "blocked" : "clear"));
        }

        if (checks.Routes.Count > 0)
        {
            Routes(content, checks, results);
        }

        return new ManifestReport(
            content.Version,
            scene.View.ElevationDegrees,
            scene.View.AzimuthDegrees,
            scene.View.PixelsPerUnit,
            scene.Packages.Count,
            content.Placements.Count,
            content.PhysicalPlacements.Count,
            field.RetainedBytes,
            results);

        static WorldPosition Point(WorldPoint point) => new(point.X, point.Y, point.Z);
    }

    private static void Routes(TerrainContent content, ManifestChecks checks, List<CheckResult> results)
    {
        // Static terrain never blocks navigation: the authored domains and restrictions alone do. The one
        // definition only gives the composition a role to name; no body is placed.
        var catalog = new PhysicalCatalog(
            [Walking],
            [new PhysicalDefinition("walker", [new PhysicalState("standing", 1, new LocalBox(new(0, 0), new(0, 1), new(0, 0)), [RoleGeometry.Empty(Walking)])])]);
        var world = new SimulationWorld();
        var bodies = world.RegisterSpatial("bodies", catalog);
        var navigation = NavigationService.Compose(
            world,
            content,
            bodies,
            checks.Walkers.Select(w => new NavigationProfile
            {
                Name = w.Name,
                Domains = w.Domains,
                Connections = w.Connections,
                Radius = w.Radius,
                ObstructionRole = Walking,
            }));
        var clock = world.Coordinate();
        var query = new NavigationQuery();
        foreach (var route in checks.Routes)
        {
            var from = new NavPoint(content.Context(route.From.Context), route.From.X, route.From.Z);
            var to = new NavPoint(content.Context(route.To.Context), route.To.X, route.To.Z);
            var status = clock.Setup(context => navigation.Find(context, navigation.ProfileIndex(route.Walker), from, to, query));
            results.Add(new CheckResult("route", route.Name, route.Expect, status.ToString()));
        }
    }

    /// <summary>The viewer's <c>manifest</c> scene: one still frame of an exported manifest.</summary>
    public static DemoScene Demo(string manifestPath, string profile, Vector3 target, float zoom)
    {
        var scene = TerrainScene.Load(manifestPath, profile);
        return new DemoScene("manifest", scene.View with { Target = target, Zoom = zoom }, scene.Packages, _ => [], 1)
        {
            Field = scene.Field,
        };
    }
}
