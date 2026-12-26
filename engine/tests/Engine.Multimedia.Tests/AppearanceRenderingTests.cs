using System.Numerics;
using Engine.Multimedia.Appearance;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using static Engine.Multimedia.Tests.Wardrobe;

namespace Engine.Multimedia.Tests;

/// <summary>GPU readback of composed appearances. Evidence images go to ignored outputs.</summary>
internal static class Evidence
{
    public static void Save(string name, params RgbaImage[] frames)
    {
        var at = new DirectoryInfo(Fixtures.Root);
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Engine.slnx")))
        {
            at = at.Parent;
        }

        var backend = Gpu.Backend ?? "default";
        var directory = Path.Combine(at!.Parent!.FullName, "artifacts", "greenfield", "m055", "frames", backend);
        Directory.CreateDirectory(directory);

        // One sheet per sequence, frames left to right.
        var width = frames.Sum(f => f.Width);
        var height = frames.Max(f => f.Height);
        var pixels = new byte[width * height * 4];
        var x = 0;
        foreach (var frame in frames)
        {
            for (var y = 0; y < frame.Height; y++)
            {
                Buffer.BlockCopy(frame.Pixels, y * frame.Width * 4, pixels, ((y * width) + x) * 4, frame.Width * 4);
            }

            x += frame.Width;
        }

        File.WriteAllBytes(Path.Combine(directory, name + ".png"), PngCodec.Encode(new RgbaImage(width, height, pixels)));
    }
}

[NotInParallel("native")]
public sealed class AppearanceRenderingTests
{
    private const int Size = 320;

    private static Stage AdultStage(float azimuth, AppearanceDefinition definition) =>
        new(new Camera(azimuth, 25, 80) { Target = new Vector3(0, 0.9f, 0) }, Size, Size,
            [.. definition.Packages, Packages.Get("layer_combined")]);

    [Test]
    [Arguments(35f)]
    [Arguments(90f)]
    public async Task IndependentLayersReproduceTheProducersCombinedRenderThroughTheClip(float azimuth)
    {
        var definition = Adult();
        using var stage = AdultStage(azimuth, definition);
        var composed = Spawn(definition, "a", 0, 0, 0, 0);
        var combined = Spawn(Single("layer_combined"), "a");
        var frames = new List<RgbaImage>();
        for (var frame = 0; frame < 4; frame++)
        {
            var now = frame * 0.25;
            var parts = stage.Draw(now, composed);
            await Assert.That(stage.LastStats.DrawCalls).IsEqualTo(1);
            await Assert.That(stage.LastStats.Quads).IsEqualTo(3);
            var whole = stage.Draw(now, combined);
            await Assert.That(Oracle.Covered(whole)).IsGreaterThan(2000);
            await Assert.That(Oracle.Differences(whole, parts)).IsEqualTo(0);
            frames.Add(parts);
        }

        await Assert.That(Oracle.Differences(frames[0], frames[2])).IsGreaterThan(100);
        Evidence.Save($"layered-swing-{azimuth}", [.. frames]);
    }

    [Test]
    public async Task ReplacingAComponentMidMotionJoinsTheCurrentPhase()
    {
        var definition = Adult();
        using var stage = AdultStage(35, definition);
        var worn = Spawn(definition, "a", 0, 0, 0, 0);
        var before = stage.Draw(0.6, worn);
        worn.SetVariant(1, 1);
        var after = stage.Draw(0.6, worn);
        var fresh = stage.Draw(0.6, Spawn(definition, "a", 0, 0, 1, 0));

        await Assert.That(Oracle.Differences(before, after)).IsGreaterThan(100);
        await Assert.That(Oracle.Differences(fresh, after)).IsEqualTo(0);

        // Hidden and removed components disappear; the rest keeps its pixels and phase.
        worn.SetVisible(2, false);
        var hidden = stage.Draw(0.6, worn);
        var removed = stage.Draw(0.6, Spawn(definition, "a", 0, 0, 1, -1));
        await Assert.That(Oracle.Differences(removed, hidden)).IsEqualTo(0);
        // At this phase the pack and staff are mostly behind the figure.
        await Assert.That(Oracle.Differences(after, hidden)).IsGreaterThan(20);
        Evidence.Save("replacement", before, after, hidden);
    }

    [Test]
    public async Task DistinctPhasesAndALongOffscreenGapMatchExplicitFrames()
    {
        var body = Packages.Get("layer_body");
        var clothing = Packages.Get("layer_clothing");
        var definition = AppearanceDefinition.Prepare("two", [One("body", "b", body), One("clothing", "c", clothing)]);
        var camera = new Camera(35, 25, 80) { Target = new Vector3(0, 0.9f, 0) };
        using var stage = new Stage(camera, 480, Size, [.. definition.Packages]);
        var a = Spawn(definition, "a", now: 0);
        var b = Spawn(definition, "b", now: 0.5);
        a.Position = new Vector3(-0.8f, 0, 0);
        b.Position = new Vector3(0.8f, 0, 0.2f);

        // 1000.3 s later, without any intermediate update: a is in frame 1, b in frame 3.
        var actual = stage.Draw(1000.3, a, b);
        SpriteInstance[] Explicit(string id, int frame, Vector3 at) =>
        [
            new($"{id}-b", body, at) { Frame = frame },
            new($"{id}-c", clothing, at) { Frame = frame },
        ];
        var expected = Oracle.Compose(
            [.. Explicit("a", 1, a.Position), .. Explicit("b", 3, b.Position)], camera, 480, Size,
            recolor: null);

        await Assert.That(Oracle.Differences(expected, actual)).IsEqualTo(0);
    }

    [Test]
    public async Task FacingAndScaleApplyToTheWholeGroup()
    {
        var definition = Adult();
        var camera = new Camera(35, 25, 80) { Target = new Vector3(0, 0.9f, 0) };
        using var stage = new Stage(camera, Size, Size, [.. definition.Packages]);
        var character = Spawn(definition, "a", 0, 0, 0, 0);
        var facing = stage.Draw(0, character);
        character.Direction = 1;
        var side = stage.Draw(0, character);
        character.Direction = null;
        character.Scale = 1.5f;
        var large = stage.Draw(0, character);

        await Assert.That(Oracle.Differences(facing, side)).IsGreaterThan(100);
        await Assert.That(Oracle.Covered(large)).IsGreaterThan(Oracle.Covered(facing) * 2);
    }

    [Test]
    public async Task TopDownYawTurnsAComposedInstance()
    {
        var package = Packages.Get("humanoid_overhead");
        var character = Spawn(Single("humanoid_overhead"), "w");
        using var stage = new Stage(new Camera(0, 90, 32), 128, 128, package);
        var straight = stage.Draw(0.5, character);
        character.YawDegrees = 90;
        var turned = stage.Draw(0.5, character);
        var expected = SpritePreparer.Prepare(
            [new("w", package, Vector3.Zero) { Frame = 4, YawDegrees = 90 }], stage.Camera, stage.Renderer.Atlas, 128, 128, out _);

        await Assert.That(Oracle.Differences(straight, turned)).IsGreaterThan(50);
        await Assert.That(Enumerable.Range(0, stage.Preparer.QuadCount).Select(i => stage.Preparer[i]).SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task APreparedFramePresentsTheSameTargetToAWindow()
    {
        var definition = Adult();
        using var device = GraphicsDevice.Create(Gpu.Backend);
        {
            using var renderer = new SpriteRenderer(device, definition.Packages);
            using var target = renderer.CreateTarget(Size, Size);
            var frame = new FramePreparer(renderer.Atlas);
            frame.Begin(new Camera(35, 25, 80), Size, Size);
            Spawn(definition, "a", 0, 0, 0, 0).AddTo(frame, 0);
            frame.Complete();
            renderer.Render(target, frame);
            var offscreen = renderer.ReadPixels(target);
            using var window = new GameWindow(device, "Engine test", Size, Size);
            var stats = renderer.Render(target, frame, window: window);

            await Assert.That(stats.Presented).IsTrue();
            await Assert.That(Oracle.Differences(offscreen, renderer.ReadPixels(target))).IsEqualTo(0);

            using var smaller = renderer.CreateTarget(64, 64);
            await Assert.That(Assert.Throws<MultimediaException>(() => renderer.Render(smaller, frame)).Code).IsEqualTo("scene.frame.target");
            using var other = new SpriteRenderer(device, definition.Packages);
            await Assert.That(Assert.Throws<MultimediaException>(() => other.Render(target, frame)).Code).IsEqualTo("atlas.not-resident");
        }

        await Assert.That(device.LiveResources).IsEqualTo(0);
    }

    [Test]
    public async Task SeparateInteractionParticipantsReproduceTheCoordinatedRender()
    {
        const string Pull = "cupboard.pull.v1";
        var actor = Spawn(Single("cupboard_actor"), "actor");
        var cabinet = Spawn(Single("cupboard_cabinet"), "cabinet");
        var together = Spawn(Single("cupboard_together"), "together");
        using var stage = new Stage(
            new Camera(90, 0, 50) { Target = new Vector3(0, 0.8f, 0.4f) }, 256, 192,
            [Packages.Get("cupboard_actor"), Packages.Get("cupboard_cabinet"), Packages.Get("cupboard_together")]);
        var shared = new SharedTimeline(0);
        await Assert.That(actor.TryJoin(0, Pull, "actor", Vector3.Zero, shared, 0)).IsTrue();
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, shared, 0)).IsTrue();

        var sequence = new List<RgbaImage>();
        foreach (var time in new[] { 0, 0.75, 1.25, 2.4 })
        {
            var separate = stage.Draw(time, actor, cabinet);
            var reference = stage.Draw(time, together);
            await Assert.That(Oracle.Covered(reference)).IsGreaterThan(1000);
            await Assert.That(Oracle.Differences(reference, separate)).IsEqualTo(0);
            sequence.Add(separate);
        }

        Evidence.Save("interaction", [.. sequence]);
    }
}

[NotInParallel("native")]
public sealed class RecolorRenderingTests
{
    private const int Size = 256;
    private static readonly (byte R, byte G, byte B) Shirt = (0x33, 0x66, 0xCC);
    private static readonly (byte R, byte G, byte B) Trousers = (0xCC, 0x88, 0x33);

    private static Camera View(float azimuth) => new(azimuth, 20, 80) { Target = new Vector3(0, 0.9f, 0) };

    private static (PaletteSet Palettes, int Id) Tints(SpriteRenderer renderer)
    {
        var palettes = renderer.CreatePalettes(1);
        var id = palettes.Add();
        foreach (var identity in renderer.Atlas.Materials.Identities)
        {
            var (r, g, b) = identity.EndsWith("#fabric", StringComparison.Ordinal) ? Shirt : Trousers;
            palettes.Set(id, renderer.Atlas.Materials.Resolve(identity), r, g, b);
        }

        return (palettes, id);
    }

    /// <summary>The published contract computed on the CPU: sRGB to linear, multiply, back.</summary>
    private static (byte, byte, byte)? Tint(SpriteInstance instance, SpriteImage sprite, int u, int v)
    {
        var id = sprite.RecolorSample(u, v);
        if (id == 0 || instance.Palette == 0)
        {
            return null;
        }

        static double Linear(int c) => c / 255.0 <= 0.04045 ? c / 255.0 / 12.92 : Math.Pow((c / 255.0 + 0.055) / 1.055, 2.4);
        static byte Encode(double c) => (byte)Math.Round(255 * (c <= 0.0031308 ? c * 12.92 : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055));
        var tint = instance.Package.Materials[id - 1].EndsWith("#fabric", StringComparison.Ordinal) ? Shirt : Trousers;
        var color = sprite.Color![u, v];
        return (Encode(Linear(color.R) * Linear(tint.R)), Encode(Linear(color.G) * Linear(tint.G)), Encode(Linear(color.B) * Linear(tint.B)));
    }

    [Test]
    public async Task TintingMatchesThePaintedRenderAndLeavesEveryOtherPixelExact()
    {
        var plain = Packages.Get("tint_plain");
        var painted = Packages.Get("tint_painted");
        using var device = GraphicsDevice.Create(Gpu.Backend);
        using var renderer = new SpriteRenderer(device, [plain, painted]);
        using var target = renderer.CreateTarget(Size, Size);
        var (palettes, palette) = Tints(renderer);
        var sheet = new List<RgbaImage>();
        var (tintedPixels, untintedPixels, worst) = (0, 0, 0);
        foreach (var direction in new[] { 0, 1 })
        {
            var camera = View(direction == 0 ? 0 : 40);
            for (var orientation = 0; orientation < plain.OrientationCount; orientation++)
            {
                for (var frame = 0; frame < plain.FrameCount; frame++)
                {
                    var instance = new SpriteInstance("f", plain, Vector3.Zero) { Frame = frame, Orientation = orientation, Direction = direction };
                    RgbaImage Draw(SpriteInstance what)
                    {
                        renderer.Render(target, [what], camera, palettes: palettes);
                        return renderer.ReadPixels(target);
                    }

                    var baked = Draw(instance);
                    var tinted = Draw(instance with { Palette = palette });
                    var reference = Draw(instance with { Package = painted });

                    await Assert.That(Oracle.Differences(Oracle.Compose([instance], camera, Size, Size), baked)).IsEqualTo(0);
                    var expected = Oracle.Compose([instance with { Palette = palette }], camera, Size, Size, Tint);
                    await Assert.That(Oracle.Worst(expected, tinted)).IsLessThanOrEqualTo(1);
                    worst = Math.Max(worst, Oracle.Worst(reference, tinted));
                    for (var i = 0; i < baked.Pixels.Length; i += 4)
                    {
                        // Alpha never changes, and a pixel the CPU contract leaves alone is exact.
                        await Assert.That(tinted.Pixels[i + 3] == baked.Pixels[i + 3]).IsTrue();
                        if (expected.Pixels.AsSpan(i, 3).SequenceEqual(baked.Pixels.AsSpan(i, 3)))
                        {
                            untintedPixels += baked.Pixels[i + 3] == 0 ? 0 : 1;
                            await Assert.That(tinted.Pixels.AsSpan(i, 3).SequenceEqual(baked.Pixels.AsSpan(i, 3))).IsTrue();
                        }
                        else
                        {
                            tintedPixels++;
                        }
                    }

                    if (frame == 0 && orientation == 0)
                    {
                        sheet.AddRange([baked, tinted, reference]);
                    }
                }
            }
        }

        await Assert.That(worst).IsLessThanOrEqualTo(1);
        await Assert.That(tintedPixels).IsGreaterThan(5000);
        await Assert.That(untintedPixels).IsGreaterThan(1000);
        Evidence.Save("tinting", [.. sheet]);
    }

    [Test]
    public async Task PalettesArePerInstanceOccludersStayExactAndUpdatesAddNoResources()
    {
        var plain = Packages.Get("tint_plain");
        var swatch = Packages.Get("tint_swatch");
        var painted = Packages.Get("tint_painted");
        using var device = GraphicsDevice.Create(Gpu.Backend);
        {
            using var renderer = new SpriteRenderer(device, [plain, swatch, painted]);
            using var target = renderer.CreateTarget(Size, Size);
            var (palettes, palette) = Tints(renderer);
            var other = palettes.Add();
            var camera = View(0);

            // A tinted figure, the same figure untinted behind it, a swatch whose local material id
            // differs for the same declaration, and an ordinary occluder in front.
            SpriteInstance[] scene =
            [
                new("tinted", plain, new Vector3(-0.3f, 0, 0)) { Palette = palette },
                new("baked", plain, new Vector3(0.2f, 0, -0.4f)),
                new("swatch", swatch, new Vector3(0.6f, 0, 0.1f)) { Palette = palette },
                new("occluder", painted, new Vector3(-0.1f, 0, 0.4f)),
            ];
            var stats = renderer.Render(target, scene, camera, palettes: palettes);
            var actual = renderer.ReadPixels(target);
            await Assert.That(stats.DrawCalls).IsEqualTo(1);
            await Assert.That(Oracle.Worst(Oracle.Compose(scene, camera, Size, Size, Tint), actual)).IsLessThanOrEqualTo(1);
            var baked = Oracle.Compose(scene, camera, Size, Size);
            await Assert.That(Oracle.Differences(baked, actual)).IsGreaterThan(500);

            var live = device.LiveResources;
            var bytes = renderer.Atlas.TextureBytes;
            var fabric = renderer.Atlas.Materials.Resolve(swatch.Materials[0]);
            for (var i = 0; i < 30; i++)
            {
                palettes.Set(palette, fabric, (byte)(i * 8), 0, 0);
                renderer.Render(target, scene, camera, palettes: palettes);
            }

            var updated = renderer.ReadPixels(target);
            await Assert.That(Oracle.Differences(actual, updated)).IsGreaterThan(100);
            await Assert.That(device.LiveResources).IsEqualTo(live);
            await Assert.That(renderer.Atlas.TextureBytes).IsEqualTo(bytes);
            await Assert.That(renderer.Atlas.RecolorImageCount).IsLessThan(renderer.Atlas.ImageCount);

            // Clearing every tint returns the produced bytes; so does a frame without palettes.
            foreach (var identity in renderer.Atlas.Materials.Identities)
            {
                palettes.Clear(palette, renderer.Atlas.Materials.Resolve(identity));
            }

            renderer.Render(target, scene, camera, palettes: palettes);
            await Assert.That(Oracle.Differences(baked, renderer.ReadPixels(target))).IsEqualTo(0);
            SpriteInstance[] none = [.. scene.Select(s => s with { Palette = 0 })];
            renderer.Render(target, none, camera);
            await Assert.That(Oracle.Differences(baked, renderer.ReadPixels(target))).IsEqualTo(0);

            await Assert.That(Code(() => renderer.Render(target, scene, camera))).IsEqualTo("recolor.palette.range");
            await Assert.That(Code(() => palettes.Set(0, fabric, 1, 2, 3))).IsEqualTo("recolor.palette.range");
            await Assert.That(Code(() => renderer.Atlas.Materials.Resolve("nobody"))).IsEqualTo("recolor.material.unknown");
            var foreign = new PaletteSet(AtlasLayout.Pack([swatch]).Materials);
            await Assert.That(Code(() => renderer.Render(target, none, camera, palettes: foreign))).IsEqualTo("recolor.palette.table");
            await Assert.That(other).IsEqualTo(2);
        }

        await Assert.That(device.LiveResources).IsEqualTo(0);

        static string Code(Action action) => Assert.Throws<MultimediaException>(action).Code;
    }
}
