using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;

namespace Engine.Viewer.Tests;

/// <summary>
/// Native terrain composition. Registration and depth are judged by an oracle that casts every pixel's view
/// ray against the boxes authored in <c>production/terrain.ts</c>; selection is judged against the unculled
/// frame. ENGINE_GPU_BACKEND selects direct3d12 or vulkan.
/// </summary>
[NotInParallel("native")]
public sealed class TerrainRenderingTests
{
    private const int Width = 640;
    private const int Height = 480;

    private static string? Backend => Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND");

    internal enum Surface
    {
        None,
        Grass,
        Dirt,
        Rock,
        Stone,
        Cloth,
    }

    private static readonly (Surface Surface, Vector3 Color)[] Hues =
    [
        (Surface.Grass, new(0x5C, 0x9E, 0x42)),
        (Surface.Dirt, new(0xAA, 0x78, 0x40)),
        (Surface.Rock, new(0x8A, 0x8A, 0x8A)),
        (Surface.Stone, new(0x5C, 0x78, 0xB4)),
        (Surface.Cloth, new(0xC4, 0x3C, 0x84)),
    ];

    /// <summary>The authored boxes in centimetres.</summary>
    private static (Surface Surface, (int X, int Y, int Z) Min, (int X, int Y, int Z) Max)[] Boxes(string definition) => definition switch
    {
        "grass" => [(Surface.Grass, (-50, -10, -50), (50, 0, 50))],
        "dirt" => [(Surface.Dirt, (-50, -10, -50), (50, 0, 50))],
        "cliff" => [(Surface.Rock, (-50, 0, -50), (50, 90, 50))],
        "stairs" => [.. Enumerable.Range(0, 5).Select(i => (Surface.Stone, (-100 + (i * 40), 0, -50), (-60 + (i * 40), 20 * (i + 1), 50)))],
        "walker" =>
        [
            (Surface.Cloth, (-15, 0, -10), (15, 60, 10)),
            (Surface.Cloth, (-20, 60, -15), (20, 120, 15)),
            (Surface.Cloth, (-10, 120, -10), (10, 150, 10)),
            (Surface.Cloth, (20, 80, -5), (35, 95, 25)),
        ],
        _ => throw new ArgumentException(definition),
    };

    [Test]
    [Arguments("top")]
    [Arguments("iso")]
    public async Task TerrainAndTheWalkerRegisterAndOccludeAsAuthored(string profile)
    {
        var demo = TerrainDemo.Load(TerrainDemo.FindFixtures(), profile);
        var camera = demo.Scene.View with { Target = new Vector3(-0.5f, 0, -0.5f), Zoom = 1.3f };
        using var device = GraphicsDevice.Create(Backend);
        using var renderer = new SpriteRenderer(device, demo.Packages);
        using var target = renderer.CreateTarget(Width, Height);
        var frame = new FramePreparer(renderer.Atlas);
        var terrain = demo.Scene.Content.Placements
            .Select(p => (demo.Scene.Content.Definitions[p.Definition].Id, p.Position, p.Yaw)).ToArray();

        // Behind the rock, on the middle tread and on the plateau.
        foreach (var step in (int[])[0, 1, 3, 6, 8, 10])
        {
            frame.Begin(camera, Width, Height);
            demo.Scene.Field.AddTo(frame);
            frame.Add(demo.Walk(step, camera));
            frame.Complete();
            renderer.Render(target, frame);
            var image = renderer.ReadPixels(target);
            Save($"{profile}-walk-{step:00}", image);

            var (position, yaw) = TerrainDemo.Path[step];
            var expected = Trace([.. terrain, ("walker", position, yaw)], camera);
            var (mismatched, compared, cloth) = Compare(image, expected);
            await Assert.That(mismatched).IsEqualTo(0);
            await Assert.That(compared).IsGreaterThan(100_000);
            await Assert.That(cloth).IsGreaterThan(50);

            // The oracle discriminates: a walker a tread too low or a tile aside does not explain the image.
            var displaced = Trace([.. terrain, ("walker", position with { X = position.X + 20 }, yaw)], camera);
            await Assert.That(Compare(image, displaced).Mismatched).IsGreaterThan(50);
        }
    }

    [Test]
    public async Task ARockHidesTheWalkerBehindItOnlyInTheObliqueView()
    {
        var demo = TerrainDemo.Load(TerrainDemo.FindFixtures(), "iso");
        var camera = demo.Scene.View with { Target = new Vector3(-2, 0, -1.5f), Zoom = 2 };
        var walker = (Position: TerrainDemo.Path[1].Position, Yaw: TerrainDemo.Path[1].Yaw);
        var alone = Trace([("walker", walker.Position, walker.Yaw)], camera).Cast<Surface>().Count(s => s == Surface.Cloth);
        var behind = Trace([("walker", walker.Position, walker.Yaw), ("cliff", new WorldPosition(-200, 0, -100), new Yaw(0))], camera)
            .Cast<Surface>().Count(s => s == Surface.Cloth);

        using var device = GraphicsDevice.Create(Backend);
        using var renderer = new SpriteRenderer(device, demo.Packages);
        using var target = renderer.CreateTarget(Width, Height);
        var frame = new FramePreparer(renderer.Atlas);
        frame.Begin(camera, Width, Height);
        demo.Scene.Field.AddTo(frame);
        frame.Add(demo.Walk(1, camera));
        frame.Complete();
        renderer.Render(target, frame);
        var image = renderer.ReadPixels(target);
        Save("iso-behind-rock", image);
        var seen = Enumerable.Range(0, Width * Height).Count(i => Classify(image, i % Width, i / Width) == Surface.Cloth);

        await Assert.That(behind).IsLessThan(alone * 3 / 4);
        await Assert.That(Math.Abs(seen - behind)).IsLessThan(alone / 20);
    }

    [Test]
    [Arguments("top")]
    [Arguments("iso")]
    public async Task SelectedFramesEqualUnculledFramesAtViewportEdges(string profile)
    {
        var assets = Path.Combine(TerrainDemo.FindFixtures(), "assets");
        using var device = GraphicsDevice.Create(Backend);

        var (scattered, packages) = Population(profile, assets);
        using var renderer = new SpriteRenderer(device, packages);
        using var target = renderer.CreateTarget(Width, Height);
        var frame = new FramePreparer(renderer.Atlas);
        var random = new Random(11);
        var compared = 0;
        for (var i = 0; i < 24; i++)
        {
            var camera = scattered.View with
            {
                Target = new Vector3((float)((random.NextDouble() * 24) - 12), 0, (float)((random.NextDouble() * 24) - 12)),
                Zoom = i % 3 == 0 ? 0.6f : i % 3 == 1 ? 1 : 2.3f,
            };
            frame.Begin(camera, Width, Height);
            scattered.Field.AddAllTo(frame);
            frame.Complete();
            var submittedAll = frame.QuadCount;
            renderer.Render(target, frame);
            var reference = renderer.ReadPixels(target);

            frame.Begin(camera, Width, Height);
            var selection = scattered.Field.AddTo(frame);
            frame.Complete();
            renderer.Render(target, frame);
            var culled = renderer.ReadPixels(target);

            var differing = Enumerable.Range(0, Width * Height).Count(p => !reference.Pixels.AsSpan(p * 4, 4).SequenceEqual(culled.Pixels.AsSpan(p * 4, 4)));
            if (differing != 0)
            {
                Save($"{profile}-culling-{i:00}", reference, culled);
            }

            await Assert.That(differing).IsEqualTo(0);
            await Assert.That(selection.Submitted).IsLessThan(submittedAll);
            compared += Enumerable.Range(0, Width * Height).Count(p => reference.Pixels[(p * 4) + 3] != 0);
        }

        await Assert.That(compared).IsGreaterThan(500_000);
    }

    private static ((StaticSpriteField Field, Camera View) Scattered, SpritePackage[] Packages) Population(string profile, string assets)
    {
        var packages = new[] { "grass", "dirt", "cliff", "stairs", "walker" }
            .Select(n => SpritePackage.Load(Path.Combine(assets, $"{n}_{profile}"))).ToArray();
        var view = new Camera(0, TerrainScene.ElevationOf(profile), 40);
        var random = new Random(5);
        var sprites = new List<SpriteInstance>();

        // A metre lattice of ground, so coplanar neighbours meet, with raised and yawed pieces over it.
        for (var z = -20; z < 20; z++)
        {
            for (var x = -20; x < 20; x++)
            {
                sprites.Add(ViewFacing.Sprite($"g{x}_{z}", packages[(x + z) % 5 == 0 ? 1 : 0], new Vector3(x, 0, z), new Yaw(0), view));
                if (random.Next(5) == 0)
                {
                    sprites.Add(ViewFacing.Sprite(
                        $"o{x}_{z}",
                        packages[random.Next(2, 5)],
                        new Vector3(x + (float)random.NextDouble(), random.Next(4), z + (float)random.NextDouble()),
                        new Yaw(random.Next(360)),
                        view));
                }
            }
        }

        return ((new StaticSpriteField(view, sprites), view), packages);
    }

    /// <summary>The surface class seen through every pixel centre.</summary>
    internal static Surface[,] Trace((string Definition, WorldPosition Position, Yaw Yaw)[] placed, Camera camera)
    {
        var result = new Surface[Width, Height];
        var nearest = new double[Width, Height];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                nearest[x, y] = double.NegativeInfinity;
            }
        }

        var toward = camera.Basis.TowardCamera;
        foreach (var (definition, position, yaw) in placed)
        {
            // An oblique view shows one of eight produced directions; overhead rotates freely.
            var turned = camera.ElevationDegrees == 90 ? yaw.Degrees : (float)(Math.Round(yaw.Degrees / 45.0) * 45 % 360);
            var (sin, cos) = Math.SinCos(turned * Math.PI / 180);
            var at = TerrainScene.Metres(position);
            var (dx, dy, dz) = ((toward.X * cos) - (toward.Z * sin), (double)toward.Y, (toward.X * sin) + (toward.Z * cos));
            var centre = camera.WorldToScreen(at, Width, Height);
            var reach = (int)(3 * camera.PixelsPerUnit * camera.Zoom);
            for (var py = Math.Max(0, (int)centre.Y - reach); py < Math.Min(Height, (int)centre.Y + reach); py++)
            {
                for (var px = Math.Max(0, (int)centre.X - reach); px < Math.Min(Width, (int)centre.X + reach); px++)
                {
                    var point = camera.ScreenToViewPlane(new Vector2(px + 0.5f, py + 0.5f), Width, Height);
                    var (wx, wy, wz) = ((double)point.X - at.X, (double)point.Y - at.Y, (double)point.Z - at.Z);
                    var (ox, oy, oz) = ((wx * cos) - (wz * sin), wy, (wx * sin) + (wz * cos));
                    foreach (var box in Boxes(definition))
                    {
                        double near = double.NegativeInfinity, far = double.PositiveInfinity;
                        if (Slab(ox, dx, box.Min.X, box.Max.X, ref near, ref far)
                            && Slab(oy, dy, box.Min.Y, box.Max.Y, ref near, ref far)
                            && Slab(oz, dz, box.Min.Z, box.Max.Z, ref near, ref far))
                        {
                            // The ray parameter grows toward the camera, so the largest one is seen.
                            if (far > nearest[px, py])
                            {
                                nearest[px, py] = far;
                                result[px, py] = box.Surface;
                            }
                        }
                    }
                }
            }
        }

        return result;

        static bool Slab(double origin, double direction, int minCm, int maxCm, ref double near, ref double far)
        {
            var (min, max) = (minCm / 100.0, maxCm / 100.0);
            if (Math.Abs(direction) < 1e-9)
            {
                return origin >= min && origin <= max;
            }

            var a = (min - origin) / direction;
            var b = (max - origin) / direction;
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            return near <= far;
        }
    }

    private static Surface Classify(RgbaImage image, int x, int y)
    {
        var (r, g, b, a) = image[x, y];
        if (a == 0)
        {
            return Surface.None;
        }

        var chroma = new Vector3(r, g, b) / Math.Max(1, r + g + b);
        return Hues.MinBy(h => Vector3.DistanceSquared(chroma, h.Color / (h.Color.X + h.Color.Y + h.Color.Z))).Surface;
    }

    /// <summary>Compares pixels whose predicted 3x3 neighbourhood agrees, so edges are not judged.</summary>
    internal static (int Mismatched, int Compared, int Cloth) Compare(RgbaImage image, Surface[,] expected)
    {
        var mismatched = 0;
        var compared = 0;
        var cloth = 0;
        for (var py = 1; py < Height - 1; py++)
        {
            for (var px = 1; px < Width - 1; px++)
            {
                var surface = expected[px, py];
                var uniform = true;
                for (var y = py - 1; y <= py + 1; y++)
                {
                    for (var x = px - 1; x <= px + 1; x++)
                    {
                        uniform &= expected[x, y] == surface;
                    }
                }

                if (!uniform)
                {
                    continue;
                }

                compared++;
                cloth += surface == Surface.Cloth ? 1 : 0;
                mismatched += Classify(image, px, py) != surface ? 1 : 0;
            }
        }

        return (mismatched, compared, cloth);
    }

    /// <summary>Evidence images go to ignored outputs.</summary>
    internal static void Save(string name, params RgbaImage[] frames) => Save("m062", name, frames);

    internal static void Save(string milestone, string name, RgbaImage[] frames)
    {
        var at = new DirectoryInfo(TerrainDemo.FindFixtures());
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Engine.slnx")))
        {
            at = at.Parent;
        }

        var directory = Path.Combine(at!.Parent!.FullName, "artifacts", "greenfield", milestone, "frames", Backend ?? "default");
        for (var i = 0; i < frames.Length; i++)
        {
            FrameCapture.Save(frames[i], Path.Combine(directory, frames.Length == 1 ? $"{name}.png" : $"{name}-{i}.png"));
        }
    }
}
