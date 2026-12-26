using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Viewer;

/// <summary>A representative scene over the committed fixture packages.</summary>
public sealed record DemoScene(
    string Name,
    Camera Camera,
    IReadOnlyList<SpritePackage> Packages,
    Func<int, IReadOnlyList<SpriteInstance>> Instances,
    int Frames)
{
    /// <summary>Game-owned effects of the scene; null for an opaque-only scene.</summary>
    public RainEffects? Rain { get; init; }
}

public static class DemoScenes
{
    private static readonly string[] HeightMap =
    [
        "001122221100", "011233332210", "112344443210", "123455443210", "123455543210", "123444543210",
        "112334443210", "112233332210", "011223322110", "001122211100", "000111110000", "000011100000",
    ];

    /// <summary>Walks up from the start directory to the committed fixture packages.</summary>
    public static string FindPackages(string? start = null)
    {
        for (var at = new DirectoryInfo(start ?? AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "tests", "fixtures", "packages");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/packages was not found; pass --packages");
    }

    public static DemoScene Load(string name, string packages) => name switch
    {
        "overhead" => Overhead(packages),
        "oblique" => Oblique(packages),
        "rain" => Oblique(packages) with { Name = "rain", Rain = new RainEffects(RainDrops, 315, 35, 32) },
        _ => throw new ArgumentException($"unknown scene '{name}' (overhead, oblique, rain)", nameof(name)),
    };

    public const int RainDrops = 700;

    /// <summary>Height in meters of the meadow column under a ground position.</summary>
    public static float MeadowHeight(float x, float z) => 0.5f * (HeightMap[(int)z][(int)x] - '0' + 1);

    private static DemoScene Overhead(string root)
    {
        var meadow = SpritePackage.Load(Path.Combine(root, "meadow_columns_top"));
        var worker = SpritePackage.Load(Path.Combine(root, "humanoid_overhead"));
        (float X, float Z, float Yaw, float Scale)[] people =
        [
            (2.5f, 9.5f, 0, 1), (4.5f, 5.5f, 90, 1), (6.5f, 4.5f, 45, 1.5f), (3.5f, 7.5f, 180, 1), (8.5f, 8.5f, 270, 1),
        ];
        return new DemoScene(
            "overhead",
            new Camera(0, 90, 32) { Target = new Vector3(6, 0, 6), Zoom = 1.5f },
            [meadow, worker],
            frame =>
            [
                new SpriteInstance("meadow", meadow, Vector3.Zero),
                .. people.Select((p, i) => new SpriteInstance($"worker-{i}", worker, new Vector3(p.X, MeadowHeight(p.X, p.Z), p.Z))
                {
                    Frame = (frame + i) % worker.FrameCount,
                    YawDegrees = p.Yaw,
                    Scale = p.Scale,
                }),
            ],
            worker.FrameCount);
    }

    private static DemoScene Oblique(string root)
    {
        var escarpment = SpritePackage.Load(Path.Combine(root, "escarpment_modules"));
        var visitor = SpritePackage.Load(Path.Combine(root, "humanoid_oblique"));
        Vector3[] people = [new(3f, 0, 6.5f), new(6f, 0, 5f), new(1.5f, 0, 3f), new(7.5f, 0, 7f)];
        return new DemoScene(
            "oblique",
            new Camera(315, 35, 32) { Target = new Vector3(4.5f, 1.5f, 4.5f), Zoom = 1.5f },
            [escarpment, visitor],
            frame =>
            [
                new SpriteInstance("escarpment", escarpment, Vector3.Zero),
                .. people.Select((p, i) => new SpriteInstance(
                    $"visitor-{i}",
                    visitor,
                    p + new Vector3(i == 0 ? frame * 0.25f : 0, 0, 0))),
            ],
            8);
    }
}
