using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

/// <summary>The committed packages are real producer output.</summary>
public sealed class PackageTests
{
    [Test]
    [Arguments("humanoid_overhead", 11, 5, 90f)]
    [Arguments("humanoid_oblique", 1, 5, 35f)]
    [Arguments("escarpment_modules", 1, 7, 35f)]
    [Arguments("escarpment_combined", 1, 1, 35f)]
    [Arguments("meadow_columns_top", 1, 144, 90f)]
    [Arguments("meadow_combined_top", 1, 1, 90f)]
    public async Task CommittedPackagesLoad(string name, int frames, int layers, float elevation)
    {
        var package = Fixtures.Load(name);

        await Assert.That(package.FrameCount).IsEqualTo(frames);
        await Assert.That(package.Layers.Count).IsEqualTo(layers);
        await Assert.That(package.Profile.ElevationDegrees).IsEqualTo(elevation);
        await Assert.That(package.Profile.PixelsPerUnit).IsEqualTo(32f);
        await Assert.That(package.Sprites.Any(s => !s.IsEmpty)).IsTrue();
    }

    [Test]
    public async Task DepthDecodingUsesTheStoredBytesAndTheProfileRange()
    {
        var profile = new PackageProfile(1, 0, -16, 16);

        await Assert.That(profile.DecodeDepth(0)).IsEqualTo(-16f);
        await Assert.That(profile.DecodeDepth(65535)).IsEqualTo(16f);
        await Assert.That(profile.DecodeDepth((128 * 256) + 0)).IsEqualTo(-16f + (32768f / 65535f * 32f));
    }

    [Test]
    public async Task TerrainTopSurfaceDepthMatchesTheAuthoredColumnHeights()
    {
        // Independent of the renderer: from straight above, depth is world height. Column (0, 0)
        // is one 50 cm step high and column (4, 3) six steps (meadow.ts HEIGHT_MAP).
        var meadow = Fixtures.Load("meadow_columns_top");

        foreach (var (layer, height) in new[] { (0, 0.5f), ((3 * 12) + 4, 3.0f) })
        {
            var sprite = meadow.Sprite(0, 0, 0, layer);
            var depth = meadow.Profile.DecodeDepth(sprite.DepthSample(16, 16));
            await Assert.That(MathF.Abs(depth - height)).IsLessThanOrEqualTo(0.101f);
        }
    }

    [Test]
    [Arguments("asset.schema.unsupported", "schema")]
    [Arguments("asset.tuple.closure", "missing-tuple")]
    [Arguments("asset.tuple.duplicate", "duplicate-tuple")]
    [Arguments("asset.reference.layer", "unknown-layer")]
    [Arguments("asset.reference.index", "bad-index")]
    [Arguments("asset.reference.missing", "missing-file")]
    [Arguments("asset.path.unconfined", "escape")]
    [Arguments("asset.sprite.dimensions", "dimensions")]
    [Arguments("asset.sprite.empty", "half-empty")]
    [Arguments("asset.profile.channels", "color-only")]
    [Arguments("asset.profile.values", "range")]
    [Arguments("asset.profile.projection", "projection")]
    [Arguments("asset.manifest.invalid", "missing-property")]
    public async Task InvalidManifestsAreRejectedWithADiagnosticCode(string code, string fault)
    {
        using var synthetic = TwoLayers();
        var path = Path.Combine(synthetic.Directory, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var sprites = manifest["sprites"]!.AsArray();
        var sprite = sprites[0]!.AsObject();
        var profile = manifest["profile"]!.AsObject();
        switch (fault)
        {
            case "schema": manifest["schemaVersion"] = 2; break;
            case "missing-tuple": sprites.RemoveAt(1); break;
            case "duplicate-tuple": sprites[1] = sprite.DeepClone(); break;
            case "unknown-layer": sprite["layerId"] = "nobody"; break;
            case "bad-index": sprite["frameIndex"] = 4; break;
            case "missing-file": sprite["colorPath"] = "color/none.png"; break;
            case "escape": sprite["colorPath"] = "../outside.png"; break;
            case "dimensions": sprite["width"] = 3; break;
            case "half-empty": sprite["depthPath"] = null; break;
            case "color-only": profile["channels"] = new JsonArray("color"); break;
            case "range": profile["depthMax"] = -4; break;
            case "projection": profile["projection"] = "perspective"; break;
            default: manifest.Remove("frames"); break;
        }

        File.WriteAllText(path, manifest.ToJsonString());

        var error = Assert.Throws<MultimediaException>(() => synthetic.Load());

        await Assert.That(error.Code).IsEqualTo(code);
    }

    [Test]
    [Arguments("asset.coverage.partial", "color", 3, 128)]
    [Arguments("asset.coverage.mismatch", "depth", 3, 0)]
    [Arguments("asset.depth.channel", "depth", 2, 1)]
    public async Task InvalidSampleBytesAreRejected(string code, string channel, int component, int value)
    {
        using var synthetic = TwoLayers();
        var path = Path.Combine(synthetic.Directory, channel, "0.png");
        var image = PngCodec.Decode(File.ReadAllBytes(path));
        image.Pixels[component] = (byte)value;
        File.WriteAllBytes(path, PngCodec.Encode(image));

        var error = Assert.Throws<MultimediaException>(() => synthetic.Load());

        await Assert.That(error.Code).IsEqualTo(code);
    }

    [Test]
    public async Task IncompatibleScenesAreRejectedRatherThanApproximated()
    {
        var oblique = Fixtures.Load("humanoid_oblique");
        var overhead = Fixtures.Load("humanoid_overhead");
        var atlas = AtlasLayout.Pack([oblique, overhead]);
        var camera = new Camera(315, 35, 32);
        string Code(Camera view, SpriteInstance instance) =>
            Assert.Throws<MultimediaException>(() => SpritePreparer.Prepare([instance], view, atlas, 64, 64, out _)).Code;
        var ok = new SpriteInstance("a", oblique, Vector3.Zero);

        await Assert.That(Code(camera, ok with { YawDegrees = 10 })).IsEqualTo("scene.incompatible.yaw");
        await Assert.That(Code(camera, new SpriteInstance("a", overhead, Vector3.Zero))).IsEqualTo("scene.incompatible.elevation");
        await Assert.That(Code(new Camera(315, 35, 64), ok)).IsEqualTo("scene.incompatible.scale");
        await Assert.That(Code(new Camera(45, 35, 32), ok)).IsEqualTo("scene.incompatible.view");
        await Assert.That(Code(camera, ok with { Scale = 0 })).IsEqualTo("scene.scale");
        await Assert.That(Code(camera, ok with { Frame = 1 })).IsEqualTo("asset.selection.range");
        await Assert.That(Code(camera, ok with { Direction = 1 })).IsEqualTo("asset.selection.range");
        await Assert.That(Code(camera, ok with { Layers = ["nobody"] })).IsEqualTo("asset.layer.unknown");

        // Naming a produced view explicitly is how an oblique sprite faces another way.
        var faced = SpritePreparer.Prepare([ok with { Direction = 0 }], new Camera(45, 35, 32), atlas, 64, 64, out _);
        await Assert.That(faced.Count).IsGreaterThan(0);
    }

    private static SyntheticPackage TwoLayers() => new(
    [
        new TestLayer("one", 0, 0, 0, 2, 2, (_, _) => new TestPixel(1, 2, 3, 100)),
        new TestLayer("two", 1, 0, 0, 2, 2, (_, _) => new TestPixel(4, 5, 6, 200)),
    ]);
}

/// <summary>Actual producer packages on the real GPU.</summary>
[NotInParallel("native")]
public sealed class PackageRenderingTests
{
    [Test]
    [Arguments("meadow_columns_top", "meadow_combined_top", 0f, 90f, 0)]
    [Arguments("escarpment_modules", "escarpment_combined", 315f, 35f, 2)]
    public async Task ComposedPartitionsReproduceTheProducersCombinedRender(
        string parts, string whole, float azimuth, float elevation, int coincidentSurfacePixels)
    {
        var camera = new Camera(azimuth, elevation, 32);
        const int Size = 1024;
        var modules = Fixtures.Load(parts);
        var reference = Fixtures.Load(whole);
        SpriteInstance[] instances = [new("x", modules, Vector3.Zero)];

        var composed = Gpu.Render(instances, camera, Size, Size);
        var combined = Gpu.Render([new("x", reference, Vector3.Zero)], camera, Size, Size);

        // The world origin is the target center, so target pixels are lattice pixels + Size / 2.
        static int TopDepth(SpritePackage package, int x, int y) => Enumerable.Range(0, package.Layers.Count)
            .Select(layer =>
            {
                var sprite = package.Sprite(0, 0, 0, layer);
                var (u, v) = (x - (Size / 2) - sprite.OffsetX, y - (Size / 2) - sprite.OffsetY);
                return sprite.Color is { } c && u >= 0 && v >= 0 && u < c.Width && v < c.Height && c[u, v].A != 0
                    ? sprite.DepthSample(u, v)
                    : -1;
            })
            .Max();
        var differing = (from y in Enumerable.Range(0, Size)
                         from x in Enumerable.Range(0, Size)
                         where composed[x, y] != combined[x, y]
                         select (x, y)).ToList();

        await Assert.That(Oracle.Covered(combined)).IsGreaterThan(10000);
        await Assert.That(Oracle.Differences(Oracle.Compose(instances, camera, Size, Size), composed)).IsEqualTo(0);
        // Where the producer's own raster chose another color, the stored depth is still identical:
        // coincident surfaces, which the layer tie rule resolves and a single raster cannot express.
        await Assert.That(differing.All(p => TopDepth(modules, p.x, p.y) == TopDepth(reference, p.x, p.y))).IsTrue();
        await Assert.That(differing.Count).IsEqualTo(coincidentSurfacePixels);
    }

    [Test]
    public async Task SplittingResidencyOverManyAtlasPagesChangesNoPixelAndStaysOneDraw()
    {
        var meadow = Fixtures.Load("meadow_columns_top");
        var worker = Fixtures.Load("humanoid_overhead");
        var camera = new Camera(0, 90, 32) { Target = new Vector3(6, 0, 6) };
        SpriteInstance[] instances = [new("m", meadow, Vector3.Zero), new("w", worker, new Vector3(6, 3.5f, 6))];
        (byte[] Pixels, int Pages, int Draws) Run(int pageSize)
        {
            using var device = GraphicsDevice.Create(Gpu.Backend);
            using var renderer = new SpriteRenderer(device, [meadow, worker], new RendererOptions { MaxAtlasPageSize = pageSize });
            using var target = renderer.CreateTarget(384, 384);
            var stats = renderer.Render(target, instances, camera);
            return (renderer.ReadPixels(target).Pixels, renderer.Atlas.PageCount, stats.DrawCalls);
        }

        var one = Run(2048);
        var many = Run(64);

        await Assert.That(one.Pages).IsEqualTo(1);
        await Assert.That(many.Pages).IsGreaterThan(20);
        await Assert.That(many.Draws).IsEqualTo(1);
        await Assert.That(many.Pixels.SequenceEqual(one.Pixels)).IsTrue();
    }

    [Test]
    public async Task IndependentRealSpritesMatchThePerPixelOracle()
    {
        var escarpment = Fixtures.Load("escarpment_modules");
        var visitor = Fixtures.Load("humanoid_oblique");
        var camera = new Camera(315, 35, 32) { Target = new Vector3(4.5f, 1.5f, 4.5f) };
        SpriteInstance[] instances =
        [
            new("ground", escarpment, Vector3.Zero),
            new("a", visitor, new Vector3(3, 0, 6.5f)),
            new("b", visitor, new Vector3(1.5f, 0, 3)),
            new("c", visitor, new Vector3(6.13f, 0, 5.07f)),
        ];

        var actual = Gpu.Render(instances, camera, 400, 320);
        var expected = Oracle.Compose(instances, camera, 400, 320);
        var withoutTerrain = Oracle.Compose([instances[2]], camera, 400, 320);
        var hidden = Enumerable.Range(0, 400 * 320).Count(i =>
            withoutTerrain.Pixels[(i * 4) + 3] != 0 && !expected.Pixels.AsSpan(i * 4, 4).SequenceEqual(withoutTerrain.Pixels.AsSpan(i * 4, 4)));

        await Assert.That(hidden).IsGreaterThan(0);
        await Assert.That(Oracle.Differences(expected, actual)).IsEqualTo(0);
    }
}
