using System.Numerics;
using Engine.Multimedia;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;

namespace Engine.Viewer.Tests;

/// <summary>Scene loading and conservative selection over the produced terrain packages. No GPU.</summary>
public sealed class TerrainSelectionTests
{
    private const int Width = 320;
    private const int Height = 240;

    [Test]
    public async Task TheFixtureSceneSharesOnePackagePerDefinition()
    {
        var scene = TerrainScene.Load(Path.Combine(TerrainDemo.FindFixtures(), "scene.json"), "iso");

        await Assert.That(scene.Content.Placements.Count).IsEqualTo(80);
        await Assert.That(scene.Packages.Count).IsEqualTo(4);
        await Assert.That(scene.Field.Count).IsEqualTo(80);
        var tunnel = scene.Content.Context("tunnel");
        var upper = scene.Content.Context("upper");
        await Assert.That(scene.Content.TryGetMaterial(tunnel, 300, 0, out var below) ? below : null).IsEqualTo("stone");
        await Assert.That(scene.Content.TryGetMaterial(upper, 300, 0, out var above) ? above : null).IsEqualTo("grass");
    }

    [Test]
    [Arguments("missing")]
    [Arguments("assets/grass_top")]
    public async Task ASceneWithAnUnusableRequestedPackageIsNotCreated(string isoDirectory)
    {
        var root = Directory.CreateTempSubdirectory("terrain-").FullName;
        try
        {
            foreach (var name in (string[])["grass_top", "dirt_iso"])
            {
                Copy(Path.Combine(TerrainDemo.FindFixtures(), "assets", name), Path.Combine(root, "assets", name));
            }

            var manifest = Path.Combine(root, "scene.json");
            File.WriteAllText(manifest, $$$"""
                {"schemaVersion":1,
                 "definitions":[{"id":"dirt","packages":{"iso":"assets/dirt_iso"}},
                                {"id":"grass","packages":{"top":"assets/grass_top","iso":"{{{(isoDirectory == "missing" ? "assets/nothing" : isoDirectory)}}}"}}],
                 "placements":[],"contexts":["ground"],"materials":[],"restrictions":[],"connections":[]}
                """);

            await Assert.That(() => TerrainScene.Load(manifest, "iso")).Throws<MultimediaException>();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Every sprite of the unculled frame that reaches the viewport, judged from the vertex data the
    /// GPU gets, must be in the selected frame; far sprites must not be.
    /// </summary>
    [Test]
    [Arguments("top", 1f)]
    [Arguments("top", 0.37f)]
    [Arguments("top", 2.5f)]
    [Arguments("iso", 1f)]
    [Arguments("iso", 0.37f)]
    [Arguments("iso", 2.5f)]
    public async Task SelectionKeepsEverythingThatReachesTheViewport(string profile, float zoom)
    {
        var (field, atlas, view, _) = Scatter(profile, 3000, new Random(17));
        var selected = new FramePreparer(atlas);
        var all = new FramePreparer(atlas);
        var random = new Random(23);
        var missing = 0;
        var reaching = 0;
        var fromOutside = 0;
        for (var i = 0; i < 60; i++)
        {
            var camera = view with { Target = new Vector3((float)((random.NextDouble() * 80) - 40), 0, (float)((random.NextDouble() * 80) - 40)), Zoom = zoom };
            all.Begin(camera, Width, Height);
            field.AddAllTo(all);
            all.Complete();
            selected.Begin(camera, Width, Height);
            var selection = field.AddTo(selected);
            selected.Complete();

            var drawn = new HashSet<string>();
            for (var q = 0; q < selected.QuadCount; q++)
            {
                drawn.Add(selected[q].InstanceId);
            }

            for (var q = 0; q < all.QuadCount; q++)
            {
                var quad = all[q];
                if (!Reaches(quad.Gpu))
                {
                    continue;
                }

                reaching++;
                missing += drawn.Contains(quad.InstanceId) ? 0 : 1;
                var origin = new Vector2(quad.Gpu.Placement.X, quad.Gpu.Placement.Y);
                fromOutside += origin.X < 0 || origin.Y < 0 || origin.X >= Width || origin.Y >= Height ? 1 : 0;
            }

            await Assert.That(selection.Submitted).IsEqualTo(drawn.Count);
            await Assert.That(selection.Examined).IsGreaterThanOrEqualTo(selection.Submitted);
        }

        await Assert.That(missing).IsEqualTo(0);
        await Assert.That(reaching).IsGreaterThan(200);

        // Sprites whose origin is off screen do reach it, so culling origins would have lost them.
        await Assert.That(fromOutside).IsGreaterThan(20);
    }

    [Test]
    public async Task ALocalViewExaminesAndSubmitsFarFewerThanThePopulation()
    {
        var (field, atlas, view, _) = Scatter("iso", 3000, new Random(17));
        var frame = new FramePreparer(atlas);
        frame.Begin(view, Width, Height);

        var selection = field.AddTo(frame);
        frame.Complete();

        await Assert.That(selection.Submitted).IsGreaterThan(0);
        await Assert.That(selection.Examined).IsLessThan(900);
        await Assert.That(frame.Instances).IsEqualTo(selection.Submitted);
    }

    [Test]
    public async Task WarmedSelectionAndPreparationAllocateNothing()
    {
        var (field, atlas, view, package) = Scatter("iso", 3000, new Random(17));
        var frame = new FramePreparer(atlas);
        var body = new SpriteInstance("body", package, default) { Direction = 0 };
        var views = Enumerable.Range(0, 16).Select(i => view with { Target = new Vector3(i - 8, 0, (i % 4) - 2), Zoom = i % 3 == 0 ? 0.5f : 1 }).ToArray();

        int Frames()
        {
            var quads = 0;
            for (var i = 0; i < 160; i++)
            {
                frame.Begin(views[i % views.Length], Width, Height);
                field.AddTo(frame);
                frame.Add(body);
                frame.Complete();
                quads += frame.QuadCount;
            }

            return quads;
        }

        Frames();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var quads = Frames();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(quads).IsGreaterThan(1000);
        await Assert.That(allocated).IsEqualTo(0);
    }

    [Test]
    public async Task AFrameTakesOneFieldOfItsOwnView()
    {
        var (field, atlas, view, package) = Scatter("iso", 10, new Random(1));
        var frame = new FramePreparer(atlas);
        frame.Begin(view with { Target = new Vector3(3, 0, 3), Zoom = 2 }, Width, Height);
        field.AddTo(frame);
        await Assert.That(() => field.AddTo(frame)).Throws<MultimediaException>();

        frame.Begin(new Camera(45, 35, view.PixelsPerUnit), Width, Height);
        await Assert.That(() => field.AddTo(frame)).Throws<MultimediaException>();
        await Assert.That(() => frame.Complete()).Throws<MultimediaException>();

        var sprite = new SpriteInstance("twice", package, default) { Direction = 0 };
        await Assert.That(() => new StaticSpriteField(view, [sprite, sprite])).Throws<MultimediaException>();
    }

    /// <summary>Whether the quad, expanded as the vertex shader does, overlaps the viewport.</summary>
    private static bool Reaches(in GpuSprite quad)
    {
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (var corner = 0; corner < 4; corner++)
        {
            var x = quad.Placement.Z + ((corner & 1) == 0 ? 0 : quad.Atlas.X);
            var y = quad.Placement.W + ((corner & 2) == 0 ? 0 : quad.Atlas.Y);
            var pixel = new Vector2(
                quad.Placement.X + (x * quad.Basis.X) + (y * quad.Basis.Z),
                quad.Placement.Y + (x * quad.Basis.Y) + (y * quad.Basis.W));
            min = Vector2.Min(min, pixel);
            max = Vector2.Max(max, pixel);
        }

        return max.X > 0 && max.Y > 0 && min.X < Width && min.Y < Height;
    }

    /// <summary>A dense random population of every produced module, raised up to 4 m and freely yawed.</summary>
    private static (StaticSpriteField Field, AtlasLayout Atlas, Camera View, SpritePackage Package) Scatter(string profile, int count, Random random)
    {
        var assets = Path.Combine(TerrainDemo.FindFixtures(), "assets");
        var packages = new[] { "grass", "dirt", "cliff", "stairs", "walker" }
            .Select(n => SpritePackage.Load(Path.Combine(assets, $"{n}_{profile}"))).ToArray();
        var view = new Camera(0, TerrainScene.ElevationOf(profile), 40);
        var sprites = Enumerable.Range(0, count).Select(i => ViewFacing.Sprite(
            $"s{i}",
            packages[random.Next(packages.Length)],
            new Vector3((float)((random.NextDouble() * 100) - 50), random.Next(5), (float)((random.NextDouble() * 100) - 50)),
            new Yaw(random.Next(360)),
            view) with { Scale = i % 97 == 0 ? 3 : 1 }).ToArray();
        return (new StaticSpriteField(view, sprites), AtlasLayout.Pack(packages), view, packages[0]);
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
