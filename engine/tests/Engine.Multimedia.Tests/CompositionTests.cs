using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

/// <summary>Analytic expectations against real GPU readback.</summary>
[NotInParallel("native")]
public sealed class CompositionTests
{
    private static readonly (byte, byte, byte, byte) Red = (255, 0, 0, 255);
    private static readonly (byte, byte, byte, byte) Green = (0, 255, 0, 255);
    private static readonly (byte, byte, byte, byte) Blue = (0, 0, 255, 255);
    private static readonly (byte, byte, byte, byte) Clear = (0, 0, 0, 0);

    private static TestLayer Strip(string id, int priority, byte r, byte g, byte b, Func<int, float> depth, float min = -4, float max = 4) =>
        new(id, priority, 0, 0, 8, 1, (x, _) => new TestPixel(r, g, b, SyntheticPackage.Q(depth(x), min, max)));

    [Test]
    public async Task OverlapWinnerChangesAcrossThePixelsIndependentOfInstanceOrder()
    {
        // Red rises from -1.75 to 1.75, green falls: red is nearer exactly for x >= 4.
        var red = SyntheticPackage.Build(Strip("a/red", 0, 255, 0, 0, x => -1.75f + (0.5f * x)));
        var green = SyntheticPackage.Build(Strip("b/green", 5, 0, 255, 0, x => 1.75f - (0.5f * x)));
        SpriteInstance[] forward = [new("r", red, Vector3.Zero), new("g", green, Vector3.Zero)];

        var first = Gpu.Render(forward, Oracle.TopDown(), 16, 8);
        var reversed = Gpu.Render([.. forward.Reverse()], Oracle.TopDown(), 16, 8);

        for (var x = 0; x < 8; x++)
        {
            await Assert.That(first[8 + x, 4]).IsEqualTo(x < 4 ? Green : Red);
        }

        await Assert.That(first[7, 4]).IsEqualTo(Clear);
        await Assert.That(Oracle.Differences(first, reversed)).IsEqualTo(0);
    }

    [Test]
    public async Task DistinctDepthRangesCompareDecodedDepthAndPriorityNeverBiasesUnequalDepth()
    {
        // The same stored q means different depths: 0.5 in [-4, 4] against 2 in [-16, 16].
        var q = SyntheticPackage.Q(0.5f);
        var narrow = SyntheticPackage.Build(new TestLayer("narrow", 9, 0, 0, 4, 1, (_, _) => new TestPixel(255, 0, 0, q)));
        var wide = SyntheticPackage.Build(-16, 16, 90, new TestLayer("wide", 0, 0, 0, 4, 1, (_, _) => new TestPixel(0, 255, 0, q)));

        var image = Gpu.Render([new("n", narrow, Vector3.Zero), new("w", wide, Vector3.Zero)], Oracle.TopDown(), 8, 4);

        await Assert.That(image[4, 2]).IsEqualTo(Green);
    }

    [Test]
    public async Task EqualDepthGoesToPriorityThenLayerIdThenInstanceId()
    {
        TestLayer Flat(string id, int priority, byte r, byte g, byte b) => Strip(id, priority, r, g, b, _ => 0.25f);
        var high = SyntheticPackage.Build(Flat("z/high", 2, 255, 0, 0));
        var low = SyntheticPackage.Build(Flat("a/low", 1, 0, 255, 0));
        var alpha = SyntheticPackage.Build(Flat("alpha", 1, 0, 0, 255));
        var beta = SyntheticPackage.Build(Flat("beta", 1, 0, 255, 0));

        var priority = Gpu.Render([new("1", low, Vector3.Zero), new("2", high, Vector3.Zero)], Oracle.TopDown(), 16, 8);
        var name = Gpu.Render([new("1", beta, Vector3.Zero), new("2", alpha, Vector3.Zero)], Oracle.TopDown(), 16, 8);
        var reversedName = Gpu.Render([new("2", alpha, Vector3.Zero), new("1", beta, Vector3.Zero)], Oracle.TopDown(), 16, 8);
        // One package placed twice, 4 px apart, colored by texel column: ids decide the overlap.
        var columns = SyntheticPackage.Build(new TestLayer("columns", 0, 0, 0, 8, 1, (x, _) => new TestPixel((byte)(x * 30), 0, 0, 40000)));
        var stable = Gpu.Render(
            [new("b-right", columns, new Vector3(0.5f, 0, 0)), new("a-left", columns, Vector3.Zero)],
            Oracle.TopDown(), 32, 8);

        await Assert.That(priority[9, 4]).IsEqualTo(Red);
        await Assert.That(name[9, 4]).IsEqualTo(Blue);
        await Assert.That(reversedName[9, 4]).IsEqualTo(Blue);
        await Assert.That(Oracle.Covered(stable)).IsEqualTo(12);
        await Assert.That(stable[20, 4].R).IsEqualTo((byte)120);
        await Assert.That(stable[24, 4].R).IsEqualTo((byte)120);
    }

    [Test]
    public async Task HolesShowWhatIsBehindAndNegativeCropOffsetsRegisterAboutTheOrigin()
    {
        var front = SyntheticPackage.Build(new TestLayer("front", 0, -2, -2, 4, 4, (x, y) =>
            x is 1 or 2 && y is 1 or 2 ? null : new TestPixel(255, 0, 0, SyntheticPackage.Q(2))));
        var back = SyntheticPackage.Build(new TestLayer("back", 0, -1, -1, 2, 2, (_, _) => new TestPixel(0, 0, 255, SyntheticPackage.Q(-2))));

        var image = Gpu.Render([new("f", front, Vector3.Zero), new("b", back, Vector3.Zero)], Oracle.TopDown(), 16, 16);

        await Assert.That(image[6, 6]).IsEqualTo(Red);
        await Assert.That(image[9, 9]).IsEqualTo(Red);
        await Assert.That(image[5, 6]).IsEqualTo(Clear);
        await Assert.That(image[7, 7]).IsEqualTo(Blue);
        await Assert.That(image[8, 8]).IsEqualTo(Blue);
        await Assert.That(Oracle.Covered(image)).IsEqualTo(16);
    }

    [Test]
    public async Task ObliqueDepthAddsTheInstanceOriginAlongTheViewAxisWithElevationAndTarget()
    {
        TestLayer Patch(string id, byte r, byte g, float depth) =>
            new(id, 0, -8, -8, 16, 16, (_, _) => new TestPixel(r, g, 0, SyntheticPackage.Q(depth)));
        var red = SyntheticPackage.Build(-4, 4, 35, Patch("red", 255, 0, 0));
        var green = SyntheticPackage.Build(-4, 4, 35, Patch("green", 0, 255, 0.4f));
        var camera = new Camera(0, 35, 8) { Target = new Vector3(3, 1, -2) };

        // Lifting the red origin by 1 m moves it 0.574 toward the camera: more than green's 0.4.
        var lifted = Gpu.Render([new("g", green, camera.Target), new("r", red, camera.Target + new Vector3(0, 1, 0))], camera, 32, 32);
        var level = Gpu.Render([new("g", green, camera.Target), new("r", red, camera.Target)], camera, 32, 32);
        var origin = camera.WorldToScreen(camera.Target + new Vector3(0, 1, 0), 32, 32);

        // Green covers rows 8..23 and lifted red rows 1..16, so row 12 is contested in both images.
        await Assert.That(level[16, 12]).IsEqualTo(Green);
        await Assert.That(lifted[16, 12]).IsEqualTo(Red);
        await Assert.That(lifted[16, 20]).IsEqualTo(Green);
        await Assert.That(origin.Y).IsBetween(9.4f, 9.5f);
    }

    [Test]
    public async Task TopDownYawRotatesBothRegisteredChannelsAboutTheOrigin()
    {
        // An L shape to the right of the origin, plus a marker whose depth beats a flat backdrop.
        var shape = SyntheticPackage.Build(new TestLayer("shape", 0, 0, -1, 4, 2, (x, y) =>
            y == 0 && x != 3 ? null : new TestPixel(255, 0, 0, SyntheticPackage.Q(x == 3 ? 2 : -2))));
        var backdrop = SyntheticPackage.Build(new TestLayer("backdrop", 0, -8, -8, 16, 16, (_, _) => new TestPixel(0, 0, 255, SyntheticPackage.Q(0))));
        (int X, int Y)[] unrotated = [(3, -1), (0, 0), (1, 0), (2, 0), (3, 0)];

        foreach (var yaw in new[] { 0, 90, 180, 270 })
        {
            var image = Gpu.Render(
                [new("s", shape, Vector3.Zero) { YawDegrees = yaw }, new("b", backdrop, Vector3.Zero)],
                Oracle.TopDown(), 16, 16);

            var expected = unrotated.Where(p => p.X == 3).Select(p =>
            {
                // Rotate the pixel center counter-clockwise on screen (y down) about the origin.
                var (x, y) = (p.X + 0.5, p.Y + 0.5);
                var (sin, cos) = Math.SinCos(yaw * Math.PI / 180);
                return (X: (int)Math.Floor((cos * x) + (sin * y)) + 8, Y: (int)Math.Floor((-sin * x) + (cos * y)) + 8);
            }).ToHashSet();
            var actual = Enumerable.Range(0, 256).Select(i => (X: i % 16, Y: i / 16)).Where(p => image[p.X, p.Y] == Red).ToHashSet();

            await Assert.That(actual.SetEquals(expected)).IsTrue();
        }
    }

    [Test]
    public async Task ArbitraryYawSamplesTheTexelUnderTheInverseRotatedPixelCenter()
    {
        var card = SyntheticPackage.Build(new TestLayer("card", 0, -5, -3, 11, 7, (x, y) =>
            new TestPixel((byte)(x * 20), (byte)(y * 30), 200, SyntheticPackage.Q(0))));
        var (sin, cos) = Math.SinCos(30 * Math.PI / 180);

        var image = Gpu.Render([new("c", card, Vector3.Zero) { YawDegrees = 30, Scale = 2 }], Oracle.TopDown(), 48, 48);

        var wrong = 0;
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 48; x++)
            {
                // Undo screen placement, the counter-clockwise (y down) rotation and the scale.
                var (dx, dy) = (x + 0.5 - 24, y + 0.5 - 24);
                var u = (int)Math.Floor((((cos * dx) - (sin * dy)) / 2) + 5);
                var v = (int)Math.Floor((((sin * dx) + (cos * dy)) / 2) + 3);
                var expected = u is >= 0 and < 11 && v is >= 0 and < 7 ? ((byte)(u * 20), (byte)(v * 30), (byte)200, (byte)255) : Clear;
                wrong += image[x, y] == expected ? 0 : 1;
            }
        }

        await Assert.That(wrong).IsEqualTo(0);
    }

    [Test]
    public async Task ObliqueInverseMappingRoundTripsAtNontrivialPanAndZoom()
    {
        var camera = new Camera(315, 35, 32) { Target = new Vector3(4.5f, 1.5f, -2), Zoom = 2.75f };
        var world = new Vector3(-3.25f, 0.75f, 8.5f);

        var screen = camera.WorldToScreen(world, 640, 480);
        var ground = camera.ScreenToGround(screen, 640, 480, height: 0.75f);
        var onPlane = camera.ScreenToViewPlane(screen, 640, 480);

        await Assert.That(Vector3.Distance(ground, world)).IsLessThan(1e-3f);
        await Assert.That(Vector2.Distance(camera.WorldToScreen(onPlane, 640, 480), screen)).IsLessThan(1e-2f);
        await Assert.That(MathF.Abs(camera.DepthOf(onPlane))).IsLessThan(1e-4f);
    }

    [Test]
    public async Task UniformScaleScalesPixelsAndDepthAboutTheOrigin()
    {
        var dot = SyntheticPackage.Build(new TestLayer("dot", 0, -1, -1, 2, 2, (_, _) => new TestPixel(255, 0, 0, SyntheticPackage.Q(1))));
        var wall = SyntheticPackage.Build(new TestLayer("wall", 0, -8, -8, 16, 16, (_, _) => new TestPixel(0, 0, 255, SyntheticPackage.Q(1.5f))));

        var small = Gpu.Render([new("d", dot, Vector3.Zero), new("w", wall, Vector3.Zero)], Oracle.TopDown(), 16, 16);
        var big = Gpu.Render([new("d", dot, Vector3.Zero) { Scale = 2 }, new("w", wall, Vector3.Zero)], Oracle.TopDown(), 16, 16);

        await Assert.That(small[8, 8]).IsEqualTo(Blue);
        await Assert.That(Enumerable.Range(0, 256).Count(i => big[i % 16, i / 16] == Red)).IsEqualTo(16);
        await Assert.That(big[6, 6]).IsEqualTo(Red);
    }

    [Test]
    public async Task FractionalPlacementSamplesTheNearestTexelUnderEachPixelCenter()
    {
        var checker = SyntheticPackage.Build(new TestLayer("checker", 0, -3, -3, 6, 6, (x, y) =>
            new TestPixel((byte)(x * 40), (byte)(y * 40), 7, SyntheticPackage.Q((x * 0.1f) - (y * 0.05f)))));
        var other = SyntheticPackage.Build(new TestLayer("other", 0, -3, -3, 6, 6, (x, y) =>
            (x + y) % 3 == 0 ? null : new TestPixel(9, (byte)(x * 30), (byte)(y * 30), SyntheticPackage.Q(0.3f - (x * 0.1f)))));
        SpriteInstance[] instances = [new("c", checker, new Vector3(0.0375f, 0, -0.0875f)), new("o", other, new Vector3(0.2875f, 0, 0.1625f))];

        foreach (var zoom in new[] { 1f, 3f })
        {
            var camera = Oracle.TopDown(zoom);
            var actual = Gpu.Render(instances, camera, 64, 48);

            await Assert.That(Oracle.Differences(Oracle.Compose(instances, camera, 64, 48), actual)).IsEqualTo(0);
        }
    }

    [Test]
    public async Task CameraPanAndZoomPlaceAPixelWhereTheInverseMappingSays()
    {
        var dot = SyntheticPackage.Build(new TestLayer("dot", 0, 0, 0, 1, 1, (_, _) => new TestPixel(255, 0, 0, SyntheticPackage.Q(0))));
        var camera = Oracle.TopDown(zoom: 5, target: new Vector3(7.25f, 0, -3.5f));
        var screen = new Vector2(21, 37);
        var world = camera.ScreenToGround(screen, 64, 48);

        var image = Gpu.Render([new("d", dot, world)], camera, 64, 48);

        await Assert.That(image[21, 37]).IsEqualTo(Red);
        await Assert.That(image[25, 41]).IsEqualTo(Red);
        await Assert.That(image[26, 37]).IsEqualTo(Clear);
        await Assert.That(image[20, 37]).IsEqualTo(Clear);
        await Assert.That(Oracle.Covered(image)).IsEqualTo(25);
        await Assert.That(Vector2.Distance(camera.WorldToScreen(world, 64, 48), screen)).IsLessThan(1e-3f);
    }
}
