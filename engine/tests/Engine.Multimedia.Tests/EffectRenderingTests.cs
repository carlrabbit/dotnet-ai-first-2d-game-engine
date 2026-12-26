using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;
using static Engine.Multimedia.Tests.SyntheticEffects;

namespace Engine.Multimedia.Tests;

[NotInParallel("native")]
public sealed class EffectRenderingTests
{
    private const int Size = 64;

    /// <summary>An opaque square whose stored code is zero: exactly four units below its origin.</summary>
    private static SpritePackage Floor(byte r, byte g, byte b, int size = 32) =>
        SyntheticPackage.Build(new TestLayer("floor", 0, -size / 2, -size / 2, size, size, (_, _) => new TestPixel(r, g, b, 0)));

    private static EffectInstance At(long id, EffectVisual visual, float x = 0, float depth = 0, float z = 0) =>
        new(id, visual, new Vector3(x, depth, z));

    private static (byte, byte, byte, byte) Center(RgbaImage image) => image[image.Width / 2, image.Height / 2];

    private static void Evidence(string name, RgbaImage image) =>
        FrameCapture.Save(image, Path.Combine(Fixtures.Root, "..", "..", "..", "artifacts", "greenfield", "m057", "frames", Gpu.Backend ?? "default", name + ".png"));

    [Test]
    public async Task HalfWhiteOverBlackBlendsInLinearLightAndFaintAlphaSurvives()
    {
        var half = Square(8, 255, 255, 255, 128);
        var faint = Square(8, 255, 255, 255, 32);
        var full = Square(8, 255, 255, 255, 255);
        var black = Floor(0, 0, 0);
        using var stage = new EffectStage(Size, Size, [black], half, faint, full);
        SpriteInstance[] floor = [new("floor", black, Vector3.Zero)];

        var blended = stage.Draw(floor, [At(1, half)]);
        await Assert.That(Math.Abs(Center(blended).Item1 - 188)).IsLessThanOrEqualTo(1);
        await Assert.That(Center(blended).Item4).IsEqualTo((byte)255);
        await Assert.That(stage.Stats.DrawCalls).IsEqualTo(3);
        await Reference.Matches(stage.Expected(floor, [At(1, half)]), blended, 1);

        // Alpha 32 is below the opaque coverage threshold and still contributes.
        var thin = stage.Draw(floor, [At(1, faint)]);
        await Assert.That((int)Center(thin).Item1).IsGreaterThan(90);
        await Reference.Matches(stage.Expected(floor, [At(1, faint)]), thin, 1);

        // Instance opacity multiplies the image alpha.
        var scaled = stage.Draw(floor, [At(1, full) with { Opacity = 128f / 255 }]);
        await Assert.That(Oracle.Worst(blended, scaled)).IsLessThanOrEqualTo(1);
        Evidence("half-white-over-black", blended);
    }

    [Test]
    public async Task OrderIsFarToNearThenAscendingIdWhateverTheSubmissionOrder()
    {
        var red = Square(16, 255, 0, 0, 160);
        var blue = Square(16, 0, 0, 255, 160);
        var grey = Floor(90, 90, 90, 48);
        using var stage = new EffectStage(Size, Size, [grey], red, blue);
        SpriteInstance[] floor = [new("floor", grey, Vector3.Zero)];

        // Blue is nearer although its id is smaller.
        EffectInstance[] apart = [At(2, red, -0.5f, depth: -1), At(1, blue, 0.5f, depth: 1)];
        var actual = stage.Draw(floor, apart);
        await Assert.That(Oracle.Differences(actual, stage.Draw(floor, [apart[1], apart[0]]))).IsEqualTo(0);
        await Reference.Matches(stage.Expected(floor, apart), actual, 2);
        await Assert.That((int)Center(actual).Item3).IsGreaterThan((int)Center(actual).Item1);

        // Equal depth: the larger id is blended last.
        EffectInstance[] tied = [At(1, red, -0.5f), At(2, blue, 0.5f)];
        var blueOnTop = stage.Draw(floor, tied);
        await Assert.That(Oracle.Differences(blueOnTop, stage.Draw(floor, [tied[1], tied[0]]))).IsEqualTo(0);
        await Reference.Matches(stage.Expected(floor, tied), blueOnTop, 2);
        var redOnTop = stage.Draw(floor, [tied[0] with { Id = 3 }, tied[1]]);
        await Assert.That((int)Center(blueOnTop).Item3).IsGreaterThan((int)Center(blueOnTop).Item1);
        await Assert.That((int)Center(redOnTop).Item1).IsGreaterThan((int)Center(redOnTop).Item3);
    }

    [Test]
    public async Task OpaqueOccludesFartherEffectsAndWinsEqualDepth()
    {
        var mark = Square(4, 255, 200, 0, 200);
        var green = Floor(20, 120, 40);
        using var stage = new EffectStage(Size, Size, [green], mark);
        SpriteInstance[] floor = [new("floor", green, Vector3.Zero)];
        var plain = stage.Draw(floor, []);

        // Behind and coplanar (the floor lies at -4) are hidden wherever the floor covers them.
        var hidden = stage.Draw(floor, [At(1, mark, -1, depth: -5), At(2, mark, 1, depth: -4)]);
        await Assert.That(Oracle.Differences(plain, hidden)).IsEqualTo(0);
        await Assert.That(stage.Stats.EffectQuads).IsEqualTo(2);

        EffectInstance[] mixed =
        [
            At(1, mark, -1, depth: -5), At(2, mark, 1, depth: -4), At(3, mark, 0, depth: -3.99f, z: 1),
            At(4, mark, 0, depth: -5, z: 3), At(5, mark, -3, depth: 3),
        ];
        var actual = stage.Draw(floor, mixed);
        await Reference.Matches(stage.Expected(floor, mixed), actual, 1);
        await Assert.That(Oracle.Differences(plain, actual)).IsGreaterThan(30);
        Evidence("occlusion", actual);
    }

    [Test]
    public async Task FarAndNearEffectsDoNotChangeTheOpaqueDepthMapping()
    {
        // Two surfaces one stored code apart, which a stretched depth interval would merge.
        var low = SyntheticPackage.Build(new TestLayer("a-low", 1, -8, -8, 16, 16, (_, _) => new TestPixel(200, 0, 0, 30000)));
        var high = SyntheticPackage.Build(new TestLayer("b-high", 0, -8, -8, 16, 16, (_, _) => new TestPixel(0, 200, 0, 30001)));
        var mark = Square(8, 255, 255, 255, 128);
        using var stage = new EffectStage(Size, Size, [low, high], mark);
        SpriteInstance[] opaque = [new("low", low, Vector3.Zero), new("high", high, Vector3.Zero)];
        var plain = stage.Draw(opaque, []);
        var interval = stage.Frame.Interval;
        await Assert.That(Center(plain)).IsEqualTo(((byte)0, (byte)200, (byte)0, (byte)255));

        EffectInstance[] effects = [At(1, mark, -3, depth: -100000), At(2, mark, 0, depth: -100000), At(3, mark, 3, depth: 100000)];
        var actual = stage.Draw(opaque, effects);
        await Assert.That(stage.Frame.Interval).IsEqualTo(interval);
        await Reference.Matches(stage.Expected(opaque, effects), actual, 1);
        await Assert.That(Center(actual)).IsEqualTo(Center(plain));
    }

    [Test]
    public async Task ClearColorAndPartialDestinationAlphaComposeAsStraightAlpha()
    {
        var strong = Square(8, 255, 0, 0, 255);
        var weak = Square(8, 0, 255, 0, 64);
        var trace = Square(8, 0, 0, 255, 1);
        var floor = Floor(200, 100, 50, 16);
        using var stage = new EffectStage(Size, Size, [floor], strong, weak, trace);
        SpriteInstance[] opaque = [new("floor", floor, Vector3.Zero)];
        EffectInstance[] effects = [At(1, strong, -3), At(2, weak, -1), At(3, weak, 3), At(4, trace, 0, z: 3), At(5, weak, 3, z: 0.5f)];

        foreach (var clear in new[]
                 {
                     new Vector4(0.2f, 0.6f, 0.9f, 0.5f), new Vector4(0.9f, 0.1f, 0.3f, 1), new Vector4(0, 0, 0, 0), new Vector4(1, 0, 0, 0),
                 })
        {
            var plain = stage.Draw(opaque, [], clear);
            var actual = stage.Draw(opaque, effects, clear);
            await Reference.Matches(Reference.Compose(plain, stage.Depths(opaque), stage.Camera, effects), actual, 2);

            // A pixel no effect covers keeps its bytes, including color hidden under zero alpha.
            await Assert.That(actual.Pixels.AsSpan(0, 4).SequenceEqual(plain.Pixels.AsSpan(0, 4))).IsTrue();
            Evidence(FormattableString.Invariant($"clear-{clear.W}-{clear.X}"), actual);
        }
    }

    [Test]
    public async Task InvisibleContributionsLeaveEveryByteUnchanged()
    {
        var ghost = Square(16, 255, 0, 0, 0);
        var solid = Square(16, 255, 255, 255, 255);
        var holed = Still(new EffectImage(-8, -8, Raster(16, 16, (x, _) => x < 8 ? ((byte)255, (byte)0, (byte)255, (byte)0) : ((byte)0, (byte)0, (byte)0, (byte)255))));
        var floor = Floor(13, 77, 201);
        using var stage = new EffectStage(Size, Size, [floor], ghost, solid, holed);
        SpriteInstance[] opaque = [new("floor", floor, Vector3.Zero)];
        var clear = new Vector4(0.3f, 0.5f, 0.7f, 0.25f);
        var plain = stage.Draw(opaque, [], clear);

        // Nothing visible is submitted at all: the frame takes the opaque path.
        var skipped = stage.Draw(opaque, [At(1, ghost), At(2, solid) with { Opacity = 0 }, At(3, ghost, 2)], clear);
        await Assert.That(Oracle.Differences(plain, skipped)).IsEqualTo(0);
        await Assert.That(stage.Stats.Effects).IsEqualTo(3);
        await Assert.That(stage.Stats.EffectQuads).IsEqualTo(0);
        await Assert.That(stage.Stats.DrawCalls).IsEqualTo(1);

        // Transparent texels of a drawn quad carry color and change nothing.
        var half = stage.Draw(opaque, [At(1, holed)], clear);
        await Assert.That(half[Size / 2 - 4, Size / 2]).IsEqualTo(plain[Size / 2 - 4, Size / 2]);
        await Assert.That(half[Size / 2 + 4, Size / 2]).IsEqualTo(((byte)0, (byte)0, (byte)0, (byte)255));
    }

    [Test]
    public async Task RegistrationViewOrientationFrameScaleAndYawSelectTheCrop()
    {
        // Twelve asymmetric crops, each with its own size, offset and color.
        var images = new List<EffectImage>();
        for (var i = 0; i < 12; i++)
        {
            var n = i;
            images.Add(new EffectImage(-3 + (i % 3), -5 + (i % 4), Raster(5 + (i % 3), 4 + (i % 5), (x, y) =>
                (x == 0 && y == 0) ? ((byte)255, (byte)255, (byte)255, (byte)255) : ((byte)(20 * n), (byte)(40 * x), (byte)(40 * y), (byte)200))));
        }

        var visual = EffectVisual.Create("crops", 8, 90, [0, 90], Looping(3, 0.1), images, orientationCount: 2);
        var floor = Floor(60, 60, 60, 48);
        using var stage = new EffectStage(128, 128, [floor], visual);
        stage.Camera = Oracle.TopDown(zoom: 2);
        SpriteInstance[] opaque = [new("floor", floor, Vector3.Zero)];
        var effects = new List<EffectInstance>();
        for (var i = 0; i < 12; i++)
        {
            effects.Add(new EffectInstance(i, visual, new Vector3(-2.5f + (i % 4 * 1.5f), 0, -2 + (i / 4 * 1.75f)))
            {
                Direction = i / 6,
                Orientation = i / 3 % 2,
                Frame = visual.Timeline.FrameAt(i * 0.1 + 0.05),
                Scale = i % 2 == 0 ? 1 : 2,
                YawDegrees = i % 4 * 90,
                Opacity = i % 3 == 0 ? 0.5f : 1,
            });
        }

        var actual = stage.Draw(opaque, effects);
        await Reference.Matches(stage.Expected(opaque, effects), actual, 2);
        Evidence("registration", actual);

        // Without an explicit view the camera azimuth selects it, and time selects the frame.
        var implicitView = stage.Draw(opaque, [At(1, visual) with { Frame = visual.Timeline.FrameAt(0.25) }]);
        var explicitView = stage.Draw(opaque, [At(1, visual) with { Frame = 2, Direction = 0 }]);
        await Assert.That(Oracle.Differences(implicitView, explicitView)).IsEqualTo(0);
        await Assert.That(Oracle.Differences(implicitView, stage.Draw(opaque, [At(1, visual) with { Frame = 1 }]))).IsGreaterThan(0);
    }

    [Test]
    public async Task FourOverlappingContributionsStayWithinTwoLevels()
    {
        var random = new Random(57);
        (byte, byte, byte, byte) Noise() => ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        var visuals = Enumerable.Range(0, 4)
            .Select(_ => Still(new EffectImage(-32, -32, Raster(64, 64, (_, _) => Noise()))))
            .ToArray();
        var floor = SyntheticPackage.Build(new TestLayer("floor", 0, -32, -16, 64, 48, (x, y) =>
            new TestPixel((byte)(x * 4), (byte)(y * 5), (byte)(x + y), 0)));
        using var stage = new EffectStage(Size, Size, [floor], visuals);
        SpriteInstance[] opaque = [new("floor", floor, Vector3.Zero)];
        var effects = visuals.Select((v, i) => At(i, v, depth: i * 0.5f)).ToArray();

        foreach (var clear in new[] { default, new Vector4(0.8f, 0.4f, 0.1f, 0.6f) })
        {
            await Reference.Matches(stage.Expected(opaque, effects, clear), stage.Draw(opaque, effects, clear), 2);
        }
    }

    [Test]
    public async Task EffectOnlyEmptyAndOpaqueFramesLeaveNoStaleState()
    {
        var mark = Square(8, 255, 128, 0, 180);
        var floor = Floor(10, 20, 30);
        using var stage = new EffectStage(Size, Size, [floor], mark);
        SpriteInstance[] opaque = [new("floor", floor, Vector3.Zero)];
        var clear = new Vector4(0.1f, 0.2f, 0.3f, 1);
        var first = stage.Draw(opaque, [], clear);
        var mixed = stage.Draw(opaque, [At(1, mark, depth: 1)], clear);

        var only = stage.Draw([], [At(1, mark, depth: -50)], clear);
        await Reference.Matches(Reference.Compose(stage.Draw([], [], clear), stage.Depths([]), stage.Camera, [At(1, mark, depth: -50)]), only, 1);
        only = stage.Draw([], [At(1, mark, depth: -50)], clear);
        await Assert.That(stage.Stats.Quads).IsEqualTo(0);
        await Assert.That(stage.Stats.DrawCalls).IsEqualTo(2);
        await Assert.That((int)Center(only).Item1).IsGreaterThan(100);

        var empty = stage.Draw([], [], clear);
        await Assert.That(stage.Stats.DrawCalls).IsEqualTo(0);
        await Assert.That(Oracle.Covered(empty)).IsEqualTo(Size * Size);
        await Assert.That(Center(empty)).IsEqualTo(empty[0, 0]);
        await Assert.That(Oracle.Differences(first, stage.Draw(opaque, [], clear))).IsEqualTo(0);
        await Assert.That(Oracle.Differences(mixed, stage.Draw(opaque, [At(1, mark, depth: 1)], clear))).IsEqualTo(0);

        // A rejected frame cannot be submitted; the next one renders normally.
        stage.Frame.Begin(stage.Camera, Size, Size);
        stage.Frame.AddEffect(At(1, mark));
        await Assert.That(Code(() => stage.Frame.AddEffect(At(1, mark)))).IsEqualTo("scene.instance.duplicate");
        await Assert.That(Code(() => stage.Renderer.Render(stage.Target, stage.Frame))).IsEqualTo("scene.frame.rejected");
        await Assert.That(Oracle.Differences(mixed, stage.Draw(opaque, [At(1, mark, depth: 1)], clear))).IsEqualTo(0);
    }

    [Test]
    public async Task OpaqueCompositionAndRecolorKeepTheirBytesBesideEffects()
    {
        var plain = Packages.Get("tint_plain");
        var mark = Square(16, 255, 255, 255, 100);
        var camera = new Camera(0, 20, 80) { Target = new Vector3(0, 0.9f, 0) };
        var visual = EffectVisual.Create("oblique", 80, 20, [0], Static(), [mark.Image(0, 0, 0)]);
        using var device = GraphicsDevice.Create(Gpu.Backend);
        using var bare = new SpriteRenderer(device, [plain]);
        using var renderer = new SpriteRenderer(device, [plain], new RendererOptions { Effects = [visual] });
        using var target = renderer.CreateTarget(256, 256);
        static PaletteSet Tinted(SpriteRenderer owner)
        {
            var set = owner.CreatePalettes();
            set.Set(set.Add(), owner.Atlas.Materials.Resolve(owner.Atlas.Materials.Identities[0]), 200, 40, 90);
            return set;
        }

        var palettes = Tinted(renderer);
        SpriteInstance[] scene = [new("f", plain, Vector3.Zero) { Palette = 1 }];

        bare.Render(target, scene, camera, palettes: Tinted(bare));
        var reference = bare.ReadPixels(target);
        renderer.Render(target, scene, camera, palettes: palettes);
        await Assert.That(Oracle.Differences(reference, renderer.ReadPixels(target))).IsEqualTo(0);
        await Assert.That(target.TransparencyBytes).IsEqualTo(0);

        var frame = new FramePreparer(renderer.Atlas, renderer.Effects);
        frame.Begin(camera, 256, 256, palettes);
        frame.Add(scene[0]);
        frame.AddEffect(new EffectInstance(1, visual, camera.Target + (camera.Basis.TowardCamera * 3)));
        frame.Complete();
        renderer.Render(target, frame);
        var mixed = renderer.ReadPixels(target);
        await Assert.That(target.TransparencyBytes).IsEqualTo(256L * 256 * 12);
        var changedOutside = 0;
        var changedInside = 0;
        for (var y = 0; y < 256; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                if (mixed[x, y] != reference[x, y])
                {
                    if (x is >= 120 and < 136 && y is >= 120 and < 136)
                    {
                        changedInside++;
                    }
                    else
                    {
                        changedOutside++;
                    }
                }
            }
        }

        await Assert.That(changedOutside).IsEqualTo(0);
        await Assert.That(changedInside).IsEqualTo(256);
    }

    [Test]
    public async Task AMixedFramePresentsItsTargetAndEveryResourceIsReleased()
    {
        var mark = Square(32, 255, 255, 255, 128);
        var floor = Floor(0, 0, 0);
        using var device = GraphicsDevice.Create(Gpu.Backend);
        {
            using var renderer = new SpriteRenderer(device, [floor], new RendererOptions { Effects = [mark] });
            using var target = renderer.CreateTarget(128, 128);
            using var window = new GameWindow(device, "Engine effect test", 128, 128);
            var frame = new FramePreparer(renderer.Atlas, renderer.Effects);
            var camera = Oracle.TopDown();
            var ground = new SpriteInstance("floor", floor, Vector3.Zero);
            FrameStats Draw(int count, GameWindow? into = null)
            {
                frame.Begin(camera, 128, 128);
                frame.Add(ground);
                for (var i = 0; i < count; i++)
                {
                    frame.AddEffect(At(i, mark, i % 7 * 0.25f));
                }

                frame.Complete();
                return renderer.Render(target, frame, window: into, waitForCompletion: true);
            }

            Draw(1);
            var offscreen = renderer.ReadPixels(target);
            var shown = Draw(1, window);
            await Assert.That(shown.Presented).IsTrue();
            await Assert.That(Oracle.Differences(offscreen, renderer.ReadPixels(target))).IsEqualTo(0);

            // Capacity grows once; smaller and repeated frames create nothing.
            Draw(1000);
            var live = device.LiveResources;
            var resources = renderer.Resources;
            foreach (var count in new[] { 1, 900, 0, 1000, 37, 513 })
            {
                var stats = Draw(count);
                await Assert.That(stats.EffectQuads).IsEqualTo(count);
                await Assert.That(stats.EffectBytes).IsEqualTo(count * 64);
            }

            await Assert.That(device.LiveResources).IsEqualTo(live);
            await Assert.That(renderer.Resources).IsEqualTo(resources);
            await Assert.That(resources.EffectBufferBytes).IsEqualTo(1024 * 64);
            await Assert.That(resources.EffectTextureBytes).IsEqualTo(renderer.Effects.TextureBytes);

            // Presenting mixed frames allocates nothing once warm.
            for (var i = 0; i < 20; i++)
            {
                Draw(1000, window);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 60; i++)
            {
                Draw(1000 - (i % 3 * 100), window);
            }

            var presenting = GC.GetAllocatedBytesForCurrentThread() - before;

            using var other = new SpriteRenderer(device, [floor], new RendererOptions { Effects = [mark] });
            var foreign = new FramePreparer(renderer.Atlas, other.Effects);
            foreign.Begin(Oracle.TopDown(), 128, 128);
            foreign.AddEffect(At(1, mark));
            foreign.Complete();
            await Assert.That(Code(() => renderer.Render(target, foreign))).IsEqualTo("atlas.not-resident");

            var gone = renderer.CreateTarget(128, 128);
            gone.Dispose();
            await Assert.That(() => renderer.Render(gone, frame)).Throws<ObjectDisposedException>();
            await Assert.That(presenting).IsEqualTo(0);
        }

        await Assert.That(device.LiveResources).IsEqualTo(0);
    }

    [Test]
    [Arguments("effect.vert")]
    [Arguments("effect.frag")]
    [Arguments("composite.vert")]
    [Arguments("composite.frag")]
    public async Task AFailedTransparencyShaderLeavesNothingBehind(string broken)
    {
        var mark = Square(8, 1, 2, 3, 4);
        using var device = GraphicsDevice.Create(Gpu.Backend);
        var format = device.Diagnostics.ShaderFormat == "DXIL" ? "dxil" : "spv";
        byte[] Built(string stage)
        {
            var name = stage.Contains('.') ? $"shaders/{stage}.{format}" : $"shaders/sprite.{stage}.{format}";
            using var stream = typeof(SpriteRenderer).Assembly.GetManifestResourceStream(name)!;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        var options = new RendererOptions
        {
            Effects = [mark],
            ShaderSource = (stage, _) => stage == broken ? [1, 2, 3, 4] : Built(stage),
        };
        await Assert.That(Code(() => new SpriteRenderer(device, [], options))).IsEqualTo("gpu.resource");
        await Assert.That(device.LiveResources).IsEqualTo(0);
    }

    [Test]
    public async Task WarmedPreparationAndSubmissionOfMovingEffectsAllocateNothing()
    {
        var drop = Square(4, 200, 220, 255, 140);
        var floor = Floor(30, 60, 30);
        using var stage = new EffectStage(Size, Size, [floor], drop);
        var opaque = new SpriteInstance("floor", floor, Vector3.Zero);

        void Step(int step)
        {
            // The caller's whole workload: move drops, vary the count, submit values.
            var count = 1000 - (step % 7 * 100);
            stage.Frame.Begin(stage.Camera, Size, Size);
            stage.Frame.Add(opaque);
            for (var i = 0; i < count; i++)
            {
                var height = 3 - ((step * 0.1f + i * 0.013f) % 6);
                stage.Frame.AddEffect(new EffectInstance(i, drop, new Vector3((i % 64 * 0.12f) - 4, height, (i / 64 * 0.5f) - 4)));
            }

            stage.Frame.Complete();
            stage.Renderer.Render(stage.Target, stage.Frame, waitForCompletion: true);
        }

        for (var i = 0; i < 60; i++)
        {
            Step(i);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 60; i < 360; i++)
        {
            Step(i);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
    }

    private static string Code(Action action) => Assert.Throws<MultimediaException>(action).Code;

    private static string Code(Func<object> action) => Assert.Throws<MultimediaException>(() => _ = action()).Code;
}
