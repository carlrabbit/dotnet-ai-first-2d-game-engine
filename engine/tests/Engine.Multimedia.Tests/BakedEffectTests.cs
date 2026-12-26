using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

/// <summary>The committed producer bake, read by the test itself, independently of the loader.</summary>
internal static class ProducedSmoke
{
    public static string Directory => Path.Combine(Fixtures.Root, "effects", "smoke_baked");

    public static JsonObject Manifest() => JsonNode.Parse(File.ReadAllText(Path.Combine(Directory, "manifest.json")))!.AsObject();

    public static (int Width, int Height, int X, int Y, string[] Paths) Sequence(JsonObject manifest, int view, int orientation)
    {
        var sequence = manifest["sequences"]!.AsArray().Single(s =>
            (int)s!["directionIndex"]! == view && (int)s["orientationIndex"]! == orientation)!;
        return (
            (int)sequence["width"]!,
            (int)sequence["height"]!,
            (int)sequence["offset"]![0]!,
            (int)sequence["offset"]![1]!,
            [.. sequence["framePaths"]!.AsArray().Select(p => (string)p!)]);
    }

    public static RgbaImage Pixels(string relative) => PngCodec.Decode(File.ReadAllBytes(Path.Combine(Directory, relative)));

    /// <summary>A visual made from the produced files and offsets alone, one static entry per frame.</summary>
    public static EffectVisual Independent(int view, int orientation)
    {
        var manifest = Manifest();
        var sequence = Sequence(manifest, view, orientation);
        var profile = manifest["profile"]!;
        return EffectVisual.Create(
            "independent",
            (float)profile["pixelsPerUnit"]!,
            (float)profile["elevation"]!,
            [(float)profile["views"]![view]!["azimuth"]!],
            SyntheticEffects.Looping(sequence.Paths.Length, 1),
            [.. sequence.Paths.Select(p => new EffectImage(sequence.X, sequence.Y, Pixels(p)))]);
    }
}

public sealed class BakedEffectLoadTests
{
    private static string Code(Action action) => Assert.Throws<MultimediaException>(action).Code;

    [Test]
    public async Task ProducedPackageLoadsWithItsProfileRegistrationAndPixels()
    {
        var package = BakedEffectPackage.Load(ProducedSmoke.Directory);
        var manifest = ProducedSmoke.Manifest();
        var visual = package.Visual;

        await Assert.That(package.Target).EndsWith("#smoke_plume");
        await Assert.That(package.Seed).IsEqualTo(20L);
        await Assert.That(package.Context).IsNull();
        await Assert.That(visual.PixelsPerUnit).IsEqualTo(100f);
        await Assert.That(visual.ElevationDegrees).IsEqualTo(20f);
        await Assert.That(package.Views.Select(v => v.Name)).IsEquivalentTo(["front", "oblique"]);
        await Assert.That(visual.ViewAzimuths).IsEquivalentTo([0f, 35f]);
        await Assert.That(package.Orientations.Select(o => o.Name)).IsEquivalentTo(["identity", "tilted"]);
        await Assert.That(package.SourceFrameCount).IsEqualTo(66);
        await Assert.That(visual.FrameCount).IsEqualTo(67);

        var partial = 0;
        var empty = 0;
        for (var view = 0; view < 2; view++)
        {
            for (var orientation = 0; orientation < 2; orientation++)
            {
                var sequence = ProducedSmoke.Sequence(manifest, view, orientation);
                for (var frame = 0; frame < package.SourceFrameCount; frame++)
                {
                    var produced = ProducedSmoke.Pixels(sequence.Paths[frame]);
                    var loaded = visual.Image(view, orientation, frame);
                    var alpha = produced.Pixels.Where((_, i) => i % 4 == 3).ToArray();
                    if (alpha.All(a => a == 0))
                    {
                        empty++;
                        await Assert.That(loaded.Pixels).IsNull();
                        continue;
                    }

                    partial += alpha.Count(a => a is > 0 and < 255);
                    await Assert.That((loaded.OffsetX, loaded.OffsetY)).IsEqualTo((sequence.X, sequence.Y));
                    await Assert.That((loaded.Pixels!.Width, loaded.Pixels.Height)).IsEqualTo((sequence.Width, sequence.Height));
                    await Assert.That(loaded.Pixels.Pixels.AsSpan().SequenceEqual(produced.Pixels)).IsTrue();
                }
            }
        }

        // The producer's first and last samples are empty; everything it draws is translucent.
        await Assert.That(empty).IsGreaterThanOrEqualTo(8);
        await Assert.That(partial).IsGreaterThan(10000);
    }

    [Test]
    public async Task FramesAreSelectedOnTheProducedDurationsAndTheOneShotKeepsItsTerminalHold()
    {
        var package = BakedEffectPackage.Load(ProducedSmoke.Directory);
        var durations = ProducedSmoke.Manifest()["frames"]!.AsArray().Select(f => (double)f!["durationSeconds"]!).ToArray();
        var timeline = package.Visual.Timeline;

        await Assert.That(timeline.Loop).IsFalse();
        await Assert.That(Math.Abs(timeline.DurationSeconds - package.PlaySeconds)).IsLessThan(1e-9);
        await Assert.That(Math.Abs(package.PlaySeconds - 5.4833)).IsLessThan(1e-9);

        var start = 0.0;
        for (var i = 0; i < durations.Length; i++)
        {
            await Assert.That(timeline.FrameAt(start + 1e-6)).IsEqualTo(i);
            await Assert.That(timeline.FrameAt(start + durations[i] - 1e-6)).IsEqualTo(i);
            start += durations[i];
        }

        // Past the end the closing entry holds the last produced image.
        await Assert.That(timeline.FrameAt(start)).IsEqualTo(durations.Length);
        await Assert.That(timeline.FrameAt(1000)).IsEqualTo(durations.Length);
        await Assert.That(package.Visual.Image(0, 0, durations.Length)).IsEqualTo(package.Visual.Image(0, 0, durations.Length - 1));
    }

    [Test]
    public async Task ProvenanceMatchesThePinAndTheCommittedBytes()
    {
        var provenance = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures.Root, "effects", "provenance.json")))!;
        var pin = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures.Root, "..", "..", "dependencies", "sprite-bench.json")))!;
        await Assert.That((string)provenance["revision"]!).IsEqualTo((string)pin["revision"]!);
        await Assert.That((int)pin["bakedEffectSchemaVersion"]!).IsEqualTo(BakedEffectPackage.SchemaVersion);
        await Assert.That((int)pin["packageSchemaVersion"]!).IsEqualTo(SpritePackage.SchemaVersion);

        foreach (var invocation in provenance["invocations"]!.AsArray())
        {
            var root = Path.Combine(Fixtures.Root, "effects", (string)invocation!["package"]!);
            var lines = System.IO.Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => $"{Path.GetRelativePath(root, f).Replace('\\', '/')}:{Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)))}")
                .Order(StringComparer.Ordinal)
                .ToArray();
            await Assert.That(lines.Length).IsEqualTo((int)invocation["files"]!);
            await Assert.That(Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n', lines)))))
                .IsEqualTo((string)invocation["contentSha256"]!);
        }
    }

    [Test]
    public async Task LoopsWrapWithoutADuplicateAndZeroLengthAndEmptyBakesPlay()
    {
        using var loop = new WrittenBake(frames: 4, loop: true);
        var looping = BakedEffectPackage.Load(loop.Directory).Visual;
        await Assert.That(looping.FrameCount).IsEqualTo(4);
        await Assert.That(looping.Timeline.Loop).IsTrue();
        await Assert.That(looping.Timeline.FrameAt(0.35)).IsEqualTo(3);
        await Assert.That(looping.Timeline.FrameAt(0.4)).IsEqualTo(0);
        await Assert.That(looping.Timeline.FrameAt(0.55)).IsEqualTo(1);

        // An effect that emits nothing: one terminal sample on a transparent 1x1 canvas, still timed.
        using var nothing = new WrittenBake(frames: 1, loop: false, transparent: true);
        var empty = BakedEffectPackage.Load(nothing.Directory).Visual;
        await Assert.That(empty.FrameCount).IsEqualTo(2);
        await Assert.That(Math.Abs(empty.Timeline.DurationSeconds - 0.1)).IsLessThan(1e-9);
        await Assert.That(empty.Image(0, 0, 0).Pixels).IsNull();
    }

    [Test]
    public async Task MalformedOrForeignPackagesAreRejectedWithTheirCause()
    {
        string Broken(Action<JsonObject> change, bool loop = false)
        {
            using var bake = new WrittenBake(frames: 3, loop, change: change);
            return Code(() => BakedEffectPackage.Load(bake.Directory));
        }

        JsonNode Frame(JsonObject m, int i) => m["frames"]![i]!;
        JsonObject Sequence(JsonObject m, int i = 0) => m["sequences"]![i]!.AsObject();

        await Assert.That(Broken(m => m["schemaVersion"] = 2)).IsEqualTo("asset.schema.unsupported");
        await Assert.That(Broken(m => m["kind"] = "particle_effect")).IsEqualTo("asset.kind.unsupported");
        await Assert.That(Broken(m => m["conventions"]!["alpha"] = "premultiplied")).IsEqualTo("asset.convention.unsupported");
        await Assert.That(Broken(m => m["conventions"]!["color"] = "linear")).IsEqualTo("asset.convention.unsupported");
        await Assert.That(Broken(m => m["profile"]!["projection"] = "perspective")).IsEqualTo("asset.profile.projection");
        await Assert.That(Broken(m => m["profile"]!["pixelsPerUnit"] = 0)).IsEqualTo("asset.profile.values");
        await Assert.That(Broken(m => m.Remove("profile"))).IsEqualTo("asset.manifest.invalid");
        await Assert.That(Broken(m => m["animation"]!["playback"] = "bounce")).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => m["animation"]!["playSeconds"] = 0.4)).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => m["animation"]!["toSeconds"] = 0.3)).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => m["animation"]!["toSeconds"] = 0.2, loop: true)).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => Frame(m, 1)["index"] = 2)).IsEqualTo("asset.reference.index");
        await Assert.That(Broken(m => Frame(m, 1)["timeSeconds"] = 0.15)).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => Frame(m, 1)["durationSeconds"] = 0)).IsEqualTo("asset.timeline");
        await Assert.That(Broken(m => m["sequences"]!.AsArray().RemoveAt(1))).IsEqualTo("asset.tuple.closure");
        await Assert.That(Broken(m => Sequence(m, 1)["directionIndex"] = 0)).IsEqualTo("asset.tuple.duplicate");
        await Assert.That(Broken(m => Sequence(m)["orientationIndex"] = 1)).IsEqualTo("asset.reference.index");
        await Assert.That(Broken(m => Sequence(m)["framePaths"]!.AsArray().RemoveAt(0))).IsEqualTo("asset.tuple.closure");
        await Assert.That(Broken(m => Sequence(m)["framePaths"]![0] = "../0.png")).IsEqualTo("asset.path.unconfined");
        await Assert.That(Broken(m => Sequence(m)["framePaths"]![0] = "frames/none.png")).IsEqualTo("asset.reference.missing");
        await Assert.That(Broken(m => Sequence(m)["width"] = 3)).IsEqualTo("asset.sprite.dimensions");
        await Assert.That(Broken(m => Sequence(m)["offset"] = new JsonArray(1))).IsEqualTo("asset.sprite.offset");
        await Assert.That(Broken(m => Sequence(m)["offset"] = new JsonArray(0.5, 0))).IsEqualTo("asset.manifest.invalid");

        // A PNG that is not 8-bit RGBA, by its header color type.
        using var rgb = new WrittenBake(frames: 1, loop: false);
        var image = Path.Combine(rgb.Directory, "frames", "0.png");
        var bytes = File.ReadAllBytes(image);
        bytes[25] = 2;
        File.WriteAllBytes(image, bytes);
        await Assert.That(Code(() => BakedEffectPackage.Load(rgb.Directory))).IsEqualTo("asset.png.format");

        // Physical packages and baked effects do not load as each other.
        await Assert.That(Code(() => BakedEffectPackage.Load(Path.Combine(Fixtures.Root, "packages", "humanoid_oblique"))))
            .IsEqualTo("asset.schema.unsupported");
        await Assert.That(Code(() => SpritePackage.Load(ProducedSmoke.Directory))).IsEqualTo("asset.schema.unsupported");
        await Assert.That(Code(() => BakedEffectPackage.Load(Path.Combine(Fixtures.Root, "effects")))).IsEqualTo("asset.manifest.missing");
    }

    /// <summary>A small package in the producer's shape, with two views, for cases the fixture lacks.</summary>
    private sealed class WrittenBake : IDisposable
    {
        public WrittenBake(int frames, bool loop, bool transparent = false, Action<JsonObject>? change = null)
        {
            Directory = System.IO.Directory.CreateTempSubdirectory("m057-bake-").FullName;
            System.IO.Directory.CreateDirectory(Path.Combine(Directory, "frames"));
            var size = transparent ? 1 : 2;
            var pixels = new byte[size * size * 4];
            if (!transparent)
            {
                Array.Fill(pixels, (byte)128);
            }

            var paths = new string[frames];
            for (var i = 0; i < frames; i++)
            {
                paths[i] = $"frames/{i}.png";
                File.WriteAllBytes(Path.Combine(Directory, paths[i]), PngCodec.Encode(new RgbaImage(size, size, pixels)));
            }

            var to = loop ? frames * 0.1 : (frames - 1) * 0.1;
            var manifest = JsonSerializer.SerializeToNode(new
            {
                schemaVersion = 1,
                kind = "baked_particle_effect",
                target = "test#effect",
                definitionId = "test#effect",
                seed = 1,
                occurrenceId = "default",
                context = (object?)null,
                conventions = ProducedSmoke.Manifest()["conventions"],
                profile = new
                {
                    projection = "orthographic",
                    elevation = 20,
                    pixelsPerUnit = 100,
                    views = new[] { new { name = "front", azimuth = 0 }, new { name = "side", azimuth = 90 } },
                    orientations = new[] { new { name = "identity", rotation = new[] { 0, 0, 0 } } },
                },
                animation = new { fromSeconds = 0, toSeconds = to, fps = 10, playback = loop ? "loop" : "once", playSeconds = Enumerable.Repeat(0.1, frames).Sum() },
                frames = Enumerable.Range(0, frames).Select(i => new { index = i, timeSeconds = i == frames - 1 && !loop ? to : i * 0.1, durationSeconds = 0.1 }),
                sequences = new[] { 0, 1 }.Select(view => new
                {
                    orientationIndex = 0,
                    directionIndex = view,
                    width = size,
                    height = size,
                    offset = new[] { -1, -2 },
                    framePaths = paths,
                }),
            })!.AsObject();
            change?.Invoke(manifest);
            File.WriteAllText(Path.Combine(Directory, "manifest.json"), manifest.ToJsonString());
        }

        public string Directory { get; }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}

[NotInParallel("native")]
public sealed class BakedEffectRenderingTests
{
    /// <summary>
    /// The loaded package on the device, beside the opaque companion sprite, against the reference
    /// compositor fed with the produced files.
    /// </summary>
    [Test]
    public async Task ProducedEffectComposesWithItsCompanionSpriteLikeAnIndependentSourceOver()
    {
        var package = BakedEffectPackage.Load(ProducedSmoke.Directory);
        var figure = SpritePackage.Load(Path.Combine(Fixtures.Root, "effects", "smoke_stage"));
        await Assert.That(figure.Profile.PixelsPerUnit).IsEqualTo(package.Visual.PixelsPerUnit);
        await Assert.That(figure.Profile.ElevationDegrees).IsEqualTo(package.Visual.ElevationDegrees);

        var independent = new EffectVisual[4];
        for (var i = 0; i < 4; i++)
        {
            independent[i] = ProducedSmoke.Independent(i / 2, i % 2);
        }

        using var stage = new EffectStage(320, 320, [figure], [package.Visual, .. independent]);
        var clear = new Vector4(0.08f, 0.09f, 0.11f, 1);
        for (var view = 0; view < 2; view++)
        {
            var camera = new Camera(package.Views[view].AzimuthDegrees, 20, 100) { Target = new Vector3(0, 1, 0) };
            stage.Camera = camera;
            var basis = camera.Basis;
            var toward = Vector3.Normalize(basis.TowardCamera with { Y = 0 });
            var direction = Enumerable.Range(0, figure.Directions.Count)
                .Single(d => figure.Directions[d].AzimuthDegrees == camera.AzimuthDegrees);
            SpriteInstance[] opaque = [new("figure", figure, Vector3.Zero) { Direction = direction }];
            var plain = stage.Draw(opaque, [], clear);

            // One behind the figure, one in front of it, one tilted beside it.
            (long Id, Vector3 Position, int Orientation)[] placed =
            [
                (1, (basis.Right * 0.15f) - (toward * 0.5f), 0),
                (2, (basis.Right * -0.2f) + (toward * 0.5f), 0),
                (3, basis.Right * 0.8f, 1),
            ];

            foreach (var frame in new[] { 0, 7, 30, 52, package.SourceFrameCount - 1 })
            {
                EffectInstance[] effects = [.. placed.Select(p =>
                    new EffectInstance(p.Id, package.Visual, p.Position) { Frame = frame, Orientation = p.Orientation })];
                EffectInstance[] reference = [.. placed.Select(p =>
                    new EffectInstance(p.Id, independent[(view * 2) + p.Orientation], p.Position) { Frame = frame })];
                var actual = stage.Draw(opaque, effects, clear);
                await Reference.Matches(stage.Expected(opaque, reference, clear), actual, 2);

                if (frame is 30 or 52)
                {
                    await Assert.That(Oracle.Differences(plain, actual)).IsGreaterThan(2000);
                    FrameCapture.Save(actual, Path.Combine(
                        Fixtures.Root, "..", "..", "..", "artifacts", "greenfield", "m057", "frames", Gpu.Backend ?? "default", $"baked-smoke-{view}-{frame}.png"));
                }

                // The first and terminal samples are empty: the opaque frame is unchanged.
                if (frame == 0 || frame == package.SourceFrameCount - 1)
                {
                    await Assert.That(Oracle.Differences(plain, actual)).IsEqualTo(0);
                }
            }

            // The closing timeline entry draws the same image as the last produced frame.
            var held = stage.Draw(opaque, [new EffectInstance(1, package.Visual, placed[1].Position) { Frame = package.SourceFrameCount }], clear);
            await Assert.That(Oracle.Differences(plain, held)).IsEqualTo(0);
        }
    }
}
