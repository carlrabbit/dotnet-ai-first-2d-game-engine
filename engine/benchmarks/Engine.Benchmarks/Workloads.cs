using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Viewer;

namespace Engine.Benchmarks;

/// <summary>Representative populations over the committed packages.</summary>
public sealed record Workload(
    string Name,
    Camera Camera,
    IReadOnlyList<SpritePackage> Packages,
    IReadOnlyList<SpriteInstance> Instances)
{
    public static readonly string[] Names = ["overhead-100", "overhead-2000", "oblique-100", "oblique-1000"];

    public static Workload Create(string name)
    {
        var root = DemoScenes.FindPackages();
        var parts = name.Split('-');
        var count = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
        var random = new Random(54);
        float Next(float span) => (float)random.NextDouble() * span;
        var instances = new List<SpriteInstance>();
        if (parts[0] == "overhead")
        {
            var meadow = SpritePackage.Load(Path.Combine(root, "meadow_columns_top"));
            var worker = SpritePackage.Load(Path.Combine(root, "humanoid_overhead"));
            instances.Add(new SpriteInstance("meadow", meadow, Vector3.Zero));
            for (var i = 0; i < count; i++)
            {
                var (x, z) = (Next(11.99f), Next(11.99f));
                instances.Add(new SpriteInstance($"w{i:D5}", worker, new Vector3(x, DemoScenes.MeadowHeight(x, z), z))
                {
                    Frame = i % worker.FrameCount,
                    YawDegrees = Next(360),
                });
            }

            return new Workload(name, new Camera(0, 90, 32) { Target = new Vector3(6, 0, 6), Zoom = 1.75f }, [meadow, worker], instances);
        }

        var escarpment = SpritePackage.Load(Path.Combine(root, "escarpment_modules"));
        var visitor = SpritePackage.Load(Path.Combine(root, "humanoid_oblique"));
        instances.Add(new SpriteInstance("escarpment", escarpment, Vector3.Zero));
        for (var i = 0; i < count; i++)
        {
            instances.Add(new SpriteInstance($"v{i:D5}", visitor, new Vector3(Next(9), 0, 2.4f + Next(5.6f))));
        }

        return new Workload(name, new Camera(315, 35, 32) { Target = new Vector3(4.5f, 1.5f, 4.5f), Zoom = 1.75f }, [escarpment, visitor], instances);
    }
}
