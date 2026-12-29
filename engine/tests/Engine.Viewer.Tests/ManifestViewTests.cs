using System.Numerics;
using System.Text.Json;
using Engine.Multimedia;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Viewer.Tests;

/// <summary>Writes an analytic schema-3 package: one layer of an opaque diamond or block, chosen by the test.</summary>
internal static class ControlledPackage
{
    public const float PixelsPerUnit = 31.112698372208094f;
    public const float Elevation = 39.52119635864218f;

    public static void Write(
        string directory, int halfWidth, int height, int offsetY, float depth, byte shade,
        float elevation = Elevation, float pixelsPerUnit = PixelsPerUnit)
    {
        Directory.CreateDirectory(directory);
        var width = halfWidth * 2;
        var color = new byte[width * height * 4];
        var depths = new byte[color.Length];
        var quantized = (int)MathF.Floor(((depth + 16) / 32 * 65535) + 0.5f);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                // A rhombus: neighbours on the half-metre lattice share edges without overlap.
                var dx = MathF.Abs(x + 0.5f - halfWidth) / halfWidth;
                var dy = MathF.Abs(y + 0.5f - (height / 2f)) / (height / 2f);
                if (dx + dy > 1)
                {
                    continue;
                }

                var at = ((y * width) + x) * 4;
                (color[at], color[at + 1], color[at + 2], color[at + 3]) = ((byte)(shade + x), (byte)(shade + y), shade, 255);
                (depths[at], depths[at + 1], depths[at + 3]) = ((byte)(quantized / 256), (byte)(quantized % 256), 255);
            }
        }

        File.WriteAllBytes(Path.Combine(directory, "color.png"), PngCodec.Encode(new RgbaImage(width, height, color)));
        File.WriteAllBytes(Path.Combine(directory, "depth.png"), PngCodec.Encode(new RgbaImage(width, height, depths)));
        var manifest = new
        {
            schemaVersion = 3,
            profile = new
            {
                projection = "orthographic",
                pixelsPerUnit,
                elevationDegrees = elevation,
                depthMin = -16,
                depthMax = 16,
                channels = new[] { "color", "depth" },
                ambient = 1,
                lightingSpace = "world",
                lights = Array.Empty<object>(),
            },
            target = new { kind = "asset" },
            durationSeconds = (double?)null,
            loop = false,
            events = Array.Empty<object>(),
            instances = new[] { new { id = "c", compatibilitySets = Array.Empty<string>(), clip = (object?)null, sync = Array.Empty<object>() } },
            recolor = (object?)null,
            directions = new[] { new { index = 0, name = "v", azimuthDegrees = 315 } },
            orientations = new[] { new { index = 0, name = "identity", rotationDegrees = new[] { 0, 0, 0 } } },
            frames = new[] { new { index = 0, timeSeconds = 0, durationSeconds = (double?)null } },
            layers = new[] { new { id = "l", instanceId = "c", priority = 0 } },
            sprites = new[]
            {
                new
                {
                    layerId = "l", frameIndex = 0, orientationIndex = 0, directionIndex = 0,
                    colorPath = "color.png", depthPath = "depth.png", recolorPath = (string?)null,
                    width, height, offset = new[] { -halfWidth, offsetY },
                },
            },
        };
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(manifest));
    }

    /// <summary>A version 1 terrain manifest placing the named packages at centimetre positions.</summary>
    public static string Scene(string root, IReadOnlyList<string> packages, IReadOnlyList<(string Package, int X, int Y, int Z)> placements)
    {
        var path = Path.Combine(root, "scene.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            definitions = packages.Select(p => new { id = p, packages = new Dictionary<string, string> { ["hv05"] = p } }),
            placements = placements.Select((p, i) => new { id = $"p{i}", definition = p.Package, x = p.X, y = p.Y, z = p.Z, yaw = 0 }),
            contexts = new[] { "ground" },
            materials = Array.Empty<object>(),
            restrictions = Array.Empty<object>(),
            connections = Array.Empty<object>(),
        }));
        return path;
    }
}

/// <summary>The camera of a loaded manifest comes from its packages. No GPU.</summary>
public sealed class ManifestCameraTests
{
    [Test]
    public async Task ElevationScaleAndAzimuthComeFromThePackages()
    {
        using var root = new TemporaryDirectory();
        ControlledPackage.Write(Path.Combine(root.Path, "tile"), 44, 56, -28, 0, 40);
        var scene = TerrainScene.Load(ControlledPackage.Scene(root.Path, ["tile"], [("tile", 0, 0, 0)]), "hv05");

        await Assert.That(scene.View.ElevationDegrees).IsEqualTo(ControlledPackage.Elevation);
        await Assert.That(scene.View.AzimuthDegrees).IsEqualTo(315f);
        await Assert.That(scene.View.PixelsPerUnit).IsEqualTo(ControlledPackage.PixelsPerUnit);
    }

    [Test]
    [Arguments(35f, ControlledPackage.PixelsPerUnit, "scene.incompatible.elevation")]
    [Arguments(ControlledPackage.Elevation, 40f, "scene.incompatible.scale")]
    public async Task PackagesOfOneSceneMustShareACamera(float elevation, float pixelsPerUnit, string code)
    {
        using var root = new TemporaryDirectory();
        ControlledPackage.Write(Path.Combine(root.Path, "tile"), 44, 56, -28, 0, 40);
        ControlledPackage.Write(Path.Combine(root.Path, "other"), 44, 56, -28, 0, 90, elevation, pixelsPerUnit);
        var manifest = ControlledPackage.Scene(root.Path, ["tile", "other"], [("tile", 0, 0, 0)]);

        var error = await Assert.That(() => TerrainScene.Load(manifest, "hv05")).Throws<MultimediaException>();
        await Assert.That(error!.Code).IsEqualTo(code);
    }

    [Test]
    public async Task EmptyContentNeedsAnExplicitViewUnlessTheProfileFixesOne()
    {
        using var root = new TemporaryDirectory();
        var manifest = ControlledPackage.Scene(root.Path, [], []);

        await Assert.That(() => TerrainScene.Load(manifest, "hv05")).Throws<MultimediaException>();
        await Assert.That(TerrainScene.Load(manifest, "iso").View.ElevationDegrees).IsEqualTo(35f);
        var view = new Camera(315, ControlledPackage.Elevation, ControlledPackage.PixelsPerUnit);
        await Assert.That(TerrainScene.Load(manifest, "hv05", emptyView: view).View).IsEqualTo(view);
    }
}

/// <summary>The registered path adds nothing to a warmed frame's allocations. No GPU.</summary>
public sealed class RegisteredFrameTests
{
    [Test]
    public async Task WarmedRegisteredFramesDoNotAllocate()
    {
        using var root = new TemporaryDirectory();
        ControlledPackage.Write(Path.Combine(root.Path, "tile"), 44, 56, -28, 0, 40);
        var placements = Enumerable.Range(0, 400).Select(i => ("tile", (i % 20) * 200, 0, (i / 20) * 200)).ToList();
        var scene = TerrainScene.Load(ControlledPackage.Scene(root.Path, ["tile"], placements), "hv05");
        var frame = new FramePreparer(AtlasLayout.Pack(scene.Packages));

        // The host's cameras are built first: only the frame itself is measured.
        var cameras = Enumerable.Range(0, 200)
            .Select(i => scene.View with { Target = new Vector3(10 + (i * 0.013f), 0, 10), Zoom = 1.3f })
            .ToArray();
        long Run()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 200; i++)
            {
                frame.Begin(cameras[i], 641, 481);
                scene.Field.AddTo(frame);
                frame.Complete();
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Run();
        var allocated = Run();

        await Assert.That(frame.QuadCount).IsGreaterThan(50);
        await Assert.That(allocated).IsEqualTo(0);
    }
}

/// <summary>Registration of lattice aligned modules against the producer's composition rule. Needs a GPU.</summary>
[NotInParallel]
public sealed class RegistrationTests
{
    [Test]
    public async Task LatticeModulesRegisterExactlyAcrossPansViewportsAndZooms()
    {
        using var root = new TemporaryDirectory();

        // A 2 m ground module spans 88 x 56 pixels; a small raised block stands in front in depth.
        ControlledPackage.Write(Path.Combine(root.Path, "tile"), 44, 56, -28, 0, 40);
        ControlledPackage.Write(Path.Combine(root.Path, "block"), 11, 26, -20, -0.6f, 150);
        var placements = new List<(string, int, int, int)>();
        for (var x = -4; x <= 2; x += 2)
        {
            for (var z = -4; z <= 2; z += 2)
            {
                placements.Add(("tile", x * 100, 0, z * 100));
            }
        }

        // Half metre joins in all three axes and negative coordinates.
        placements.Add(("block", -150, 50, -50));
        placements.Add(("block", 50, 0, 150));
        placements.Add(("block", -100, 100, 100));
        var manifest = ControlledPackage.Scene(root.Path, ["tile", "block"], placements);

        var report = RegistrationRun.Run(manifest, "hv05", Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND"), null);

        await Assert.That(report.OffLattice).IsEqualTo(0);
        await Assert.That(report.Views).IsEqualTo(120);
        await Assert.That(report.CullingDifferences).IsEqualTo(0);
        await Assert.That(report.Holes).IsEqualTo(0);
        await Assert.That(report.Excess).IsEqualTo(0);
        await Assert.That(report.Unexplained).IsEqualTo(0);
        await Assert.That(report.Ineligible).IsEqualTo(0);
        await Assert.That(report.Color).IsEqualTo(0);

        // An object off the lattice is left where it is: not snapped, so only its own pixels may differ
        // from the producer's integer rule, and it neither opens holes nor changes culling.
        placements.Add(("block", 113, 0, -87));
        var free = RegistrationRun.Run(
            ControlledPackage.Scene(root.Path, ["tile", "block"], placements),
            "hv05",
            Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND"),
            null);
        await Assert.That(free.OffLattice).IsEqualTo(1);
        await Assert.That(free.CullingDifferences).IsEqualTo(0);
        await Assert.That(free.Ineligible).IsGreaterThan(0);
        await Assert.That(free.Holes + free.Excess + free.Color).IsEqualTo(0);
    }
}

/// <summary>What the registration check accepts as a tie, on distinct colors at controlled depths. No GPU.</summary>
public sealed class RegistrationClassificationTests
{
    private static readonly RegistrationView View = new(200, 200, 1, Vector3.Zero);

    /// <summary>The frame a renderer would produce if it showed one package's sample wherever the two overlap.</summary>
    private static RegistrationResult Show(float nearDepth, float farDepth, byte shown)
    {
        using var root = new TemporaryDirectory();
        ControlledPackage.Write(Path.Combine(root.Path, "a"), 44, 56, -28, nearDepth, 40);
        ControlledPackage.Write(Path.Combine(root.Path, "b"), 44, 56, -28, farDepth, 150);
        var scene = TerrainScene.Load(
            ControlledPackage.Scene(root.Path, ["a", "b"], [("a", 0, 0, 0), ("b", 0, 0, 0)]), "hv05");
        var pixels = new byte[View.Width * View.Height * 4];
        for (var y = 0; y < 56; y++)
        {
            for (var x = 0; x < 88; x++)
            {
                var dx = MathF.Abs(x + 0.5f - 44) / 44;
                var dy = MathF.Abs(y + 0.5f - 28) / 28;
                if (dx + dy > 1)
                {
                    continue;
                }

                var at = ((((y - 28) + 100) * View.Width) + (x - 44) + 100) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(shown + x), (byte)(shown + y), shown, 255);
            }
        }

        return new RegistrationReference(scene).Compare(new RgbaImage(View.Width, View.Height, pixels), View);
    }

    [Test]
    public async Task OnlyAnotherSampleAtTheSameDepthIsATie()
    {
        var right = Show(0, -0.5f, 40);
        await Assert.That(right.Color).IsEqualTo(0);

        var tie = Show(0, 0, 150);
        await Assert.That(tie.Color).IsGreaterThan(0);
        await Assert.That(tie.Unexplained).IsEqualTo(0);

        // Two millimetres behind, and a color nothing has.
        var behind = Show(0, -0.002f, 150);
        await Assert.That(behind.Color).IsGreaterThan(0);
        await Assert.That(behind.Unexplained).IsEqualTo(behind.Color);
        var foreign = Show(0, 0, 90);
        await Assert.That(foreign.Unexplained).IsEqualTo(foreign.Color);
        await Assert.That(foreign.Color).IsGreaterThan(0);
    }
}

/// <summary>The headless acceptance route loads the manifest itself and reports each expectation.</summary>
public sealed class ManifestRouteTests
{
    [Test]
    public async Task ChecksAreEvaluatedAgainstTheLoadedManifest()
    {
        var through = (bool blocked, int y) => new CheckSegment(
            $"{blocked} at {y}", "vision", new WorldPoint(300, y, -200), new WorldPoint(300, y, -400), blocked);
        var walk = (string name, int x, string expect) => new CheckRoute(
            name, "w", new CheckPoint("ground", -400, -200), new CheckPoint("ground", x, -200), expect);
        var checks = new ManifestChecks(
            "top",
            ["vision", "movement"],
            [new CheckWalker("w", ["walkable"], [], 20)],
            [walk("inside", 0, "Success"), walk("outside", 1000, "InvalidGoal")],
            [through(true, 45), through(false, 200), through(false, 45)]);

        var report = ManifestRoute.Verify(Path.Combine(TerrainDemo.FindFixtures(), "physical.json"), checks);

        await Assert.That(report.Results.Count(r => !r.Passed)).IsEqualTo(1);
        await Assert.That(report.Results.Single(r => !r.Passed).Name).IsEqualTo("False at 45");
        await Assert.That(report.Passed).IsFalse();
    }
}

internal sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("m063-").FullName;

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
