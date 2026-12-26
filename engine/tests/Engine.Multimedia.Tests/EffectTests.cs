using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;
using static Engine.Multimedia.Tests.SyntheticEffects;

namespace Engine.Multimedia.Tests;

/// <summary>Effect preparation without a GPU.</summary>
public sealed class EffectTests
{
    private static readonly Camera Top = new(0, 90, 8);

    private static FramePreparer Preparer(params EffectVisual[] visuals) =>
        new(AtlasLayout.Pack([]), EffectAtlas.Pack(visuals));

    private static string Code(Action action) => Assert.Throws<MultimediaException>(action).Code;

    [Test]
    public async Task VisualsValidateTheirInputAndCopyIt()
    {
        var raster = Raster(2, 2, (_, _) => (1, 2, 3, 4));
        EffectImage[] one = [new(0, 0, raster)];
        EffectVisual Make(string name = "x", float ppu = 8, float elevation = 90, float[]? views = null, EffectImage[]? images = null, int orientations = 1) =>
            EffectVisual.Create(name, ppu, elevation, views ?? [0], Static(), images ?? one, orientations);

        foreach (var bad in new Action[]
                 {
                     () => Make(name: " "), () => Make(ppu: 0), () => Make(ppu: float.NaN), () => Make(elevation: 91),
                     () => Make(views: []), () => Make(views: [float.PositiveInfinity]), () => Make(views: [0, 360], images: [one[0], one[0]]),
                     () => Make(orientations: 0), () => Make(images: []), () => Make(images: [new(0, 0, new RgbaImage(2, 2, new byte[3]))]),
                     () => Make(images: [new(0, 0, new RgbaImage(0, 0, []))]), () => Make(images: [new(int.MinValue, 0, raster)]),
                 })
        {
            await Assert.That(Code(bad)).IsEqualTo("effect.invalid");
        }

        var visual = Make();
        raster.Pixels[3] = 200;
        await Assert.That(visual.Image(0, 0, 0).Pixels!.Pixels[3]).IsEqualTo((byte)4);

        // Fully transparent and empty frames are valid and take no atlas space.
        var nothing = Make(images: [new(0, 0, Raster(4, 4, (_, _) => (255, 255, 255, 0)))]);
        var atlas = EffectAtlas.Pack([nothing, Make(images: [EffectImage.Empty])]);
        await Assert.That(atlas.PageCount).IsEqualTo(0);
        await Assert.That(atlas.TextureBytes).IsEqualTo(0);
        await Assert.That(Code(() => EffectAtlas.Pack([Square(32, 1, 1, 1, 1)], maxPageSize: 16))).IsEqualTo("atlas.too-large");
    }

    [Test]
    public async Task InvalidSubmissionsRejectTheFrameUntilTheNextBegin()
    {
        var visual = Square(4, 255, 255, 255, 255);
        var oblique = EffectVisual.Create("oblique", 8, 30, [0], Static(), [visual.Image(0, 0, 0)]);
        var side = EffectVisual.Create("side", 8, 90, [90], Static(), [visual.Image(0, 0, 0)]);
        var frame = Preparer(visual, oblique, side);
        var good = new EffectInstance(1, visual, Vector3.Zero);
        (EffectInstance Effect, string Code)[] bad =
        [
            (good with { Scale = 0 }, "scene.scale"),
            (good with { Scale = float.NaN }, "scene.scale"),
            (good with { Scale = float.MaxValue }, "scene.transform"),
            (good with { Opacity = -0.1f }, "scene.opacity"),
            (good with { Opacity = 1.1f }, "scene.opacity"),
            (good with { Opacity = float.NaN }, "scene.opacity"),
            (good with { Position = new Vector3(float.NaN, 0, 0) }, "scene.transform"),
            (good with { Position = new Vector3(float.MaxValue, 0, 0) }, "scene.transform"),
            (good with { YawDegrees = float.PositiveInfinity }, "scene.transform"),
            (good with { Frame = 1 }, "asset.selection.range"),
            (good with { Frame = -1 }, "asset.selection.range"),
            (good with { Orientation = 1 }, "asset.selection.range"),
            (good with { Direction = 1 }, "asset.selection.range"),
            (good with { Visual = oblique }, "scene.incompatible.elevation"),
            (good with { Visual = side }, "scene.incompatible.view"),
            (good with { Visual = Square(4, 1, 1, 1, 1) }, "atlas.not-resident"),
        ];
        foreach (var (effect, code) in bad)
        {
            frame.Begin(Top, 64, 64);
            await Assert.That(Code(() => frame.AddEffect(effect))).IsEqualTo(code);
            await Assert.That(Code(() => frame.AddEffect(good))).IsEqualTo("scene.frame.rejected");
            await Assert.That(Code(frame.Complete)).IsEqualTo("scene.frame.rejected");
            await Assert.That(Code(() => _ = frame.EffectQuads.Length)).IsEqualTo("scene.frame.rejected");
        }

        frame.Begin(new Camera(0, 90, 16), 64, 64);
        await Assert.That(Code(() => frame.AddEffect(good))).IsEqualTo("scene.incompatible.scale");
        frame.Begin(new Camera(0, 30, 8), 64, 64);
        await Assert.That(Code(() => frame.AddEffect(good with { Visual = oblique, YawDegrees = 90 }))).IsEqualTo("scene.incompatible.yaw");
        var without = new FramePreparer(AtlasLayout.Pack([]));
        without.Begin(Top, 64, 64);
        await Assert.That(Code(() => without.AddEffect(good))).IsEqualTo("atlas.not-resident");

        frame.Begin(Top, 64, 64);
        frame.AddEffect(good);
        frame.Complete();
        await Assert.That(Code(() => frame.AddEffect(good with { Id = 2 }))).IsEqualTo("scene.frame.state");
    }

    [Test]
    public async Task QuadsAreOrderedFarToNearThenByIdAndDepthsStayInRange()
    {
        var visual = Square(4, 255, 255, 255, 255);
        var frame = Preparer(visual);
        frame.Begin(Top, 64, 64);
        foreach (var (id, depth) in new[] { (5L, 2f), (9L, -3f), (long.MaxValue, 0f), (1L, 0f), (long.MinValue, 1e18f), (3L, -1e18f) })
        {
            frame.AddEffect(new EffectInstance(id, visual, new Vector3(0, depth, 0)));
        }

        frame.Complete();
        var ids = Enumerable.Range(0, frame.EffectQuadCount).Select(frame.EffectId).ToArray();
        await Assert.That(ids).IsEquivalentTo(new[] { 3L, 9L, 1L, long.MaxValue, 5L, long.MinValue }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var depths = frame.EffectQuads.ToArray().Select(q => q.Params.Y).ToArray();
        await Assert.That(depths.All(z => z is > 0 and <= 1)).IsTrue();
    }

    [Test]
    [Arguments(1000)]
    [Arguments(10000)]
    [NotInParallel("native")]
    public async Task WarmedMixedPreparationAllocatesNothing(int count)
    {
        var floor = SyntheticPackage.Build(new TestLayer("floor", 0, -2, -2, 4, 4, (_, _) => new TestPixel(1, 2, 3, 0)));
        var visual = Square(4, 255, 255, 255, 128);
        var atlas = AtlasLayout.Pack([floor]);
        var frame = new FramePreparer(atlas, EffectAtlas.Pack([visual]));
        var opaque = Enumerable.Range(0, 1000).Select(i => new SpriteInstance($"o{i:D4}", floor, new Vector3(i % 40, 0, i / 40))).ToArray();

        void Step(int step)
        {
            frame.Begin(Top, 640, 480);
            foreach (var instance in opaque)
            {
                frame.Add(instance);
            }

            var live = count - (step % 3 * count / 10);
            for (var i = 0; i < live; i++)
            {
                frame.AddEffect(new EffectInstance(i, visual, new Vector3(i % 50, (step + i) % 17, i % 30)));
            }

            frame.Complete();
        }

        for (var i = 0; i < 30; i++)
        {
            Step(i);
        }

        var capacity = frame.EffectCapacity;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 30; i < 130; i++)
        {
            Step(i);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(allocated).IsEqualTo(0);
        await Assert.That(frame.EffectCapacity).IsEqualTo(capacity);
        await Assert.That(frame.QuadCount).IsEqualTo(1000);
    }
}
