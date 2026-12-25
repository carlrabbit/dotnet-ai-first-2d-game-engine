using System.Numerics;
using Engine.Multimedia.Audio;
using Engine.Multimedia.Native;
using Engine.Multimedia.Rendering;
using SDL3;

namespace Engine.Multimedia.Tests;

/// <summary>Memory mixing through SDL_mixer with PCM whose output is known exactly.</summary>
[NotInParallel("native")]
public sealed class AudioTests
{
    private static float[] Constant(float value, int frames) => [.. Enumerable.Repeat(value, frames * 2)];

    private static bool AllNear(float[] samples, float expected) => samples.All(s => MathF.Abs(s - expected) < 1e-6f);

    [Test]
    public async Task OverlappingTracksGainAndStopProduceTheExpectedSampleWindows()
    {
        float[] alone, both, halved, mastered, stopped, finished;
        using (var audio = AudioEngine.CreateOffline())
        {
            var quarter = audio.LoadPcm(Constant(0.25f, 1000), 2, 48000);
            var half = audio.LoadPcm(Constant(0.5f, 600), 2, 48000);
            var a = audio.CreateTrack();
            var b = audio.CreateTrack();
            a.Play(quarter);
            alone = audio.Render(100);
            b.Play(half);
            both = audio.Render(100);
            b.SetGain(0.5f);
            halved = audio.Render(100);
            audio.SetMasterGain(0.5f);
            mastered = audio.Render(100);
            a.Stop();
            stopped = audio.Render(100);
            audio.Render(500);
            finished = audio.Render(100);
        }

        await Assert.That(alone.Length).IsEqualTo(200);
        await Assert.That(AllNear(alone, 0.25f)).IsTrue();
        await Assert.That(AllNear(both, 0.75f)).IsTrue();
        await Assert.That(AllNear(halved, 0.5f)).IsTrue();
        await Assert.That(AllNear(mastered, 0.25f)).IsTrue();
        await Assert.That(AllNear(stopped, 0.125f)).IsTrue();
        await Assert.That(AllNear(finished, 0f)).IsTrue();
    }

    [Test]
    public async Task ARampKeepsItsSampleOrderAndTheSoundIsReusable()
    {
        var ramp = Enumerable.Range(0, 128).SelectMany(i => new[] { i / 256f, -i / 256f }).ToArray();
        float[] first, second, again;
        using (var audio = AudioEngine.CreateOffline())
        {
            var sound = audio.LoadPcm(ramp, 2, 48000);
            var track = audio.CreateTrack();
            track.Play(sound);
            first = audio.Render(64);
            second = audio.Render(64);
            track.Play(sound);
            again = audio.Render(64);
        }

        await Assert.That(first.SequenceEqual(ramp[..128])).IsTrue();
        await Assert.That(second.SequenceEqual(ramp[128..])).IsTrue();
        await Assert.That(again.SequenceEqual(ramp[..128])).IsTrue();
    }

    [Test]
    public async Task AWaveFileLoadsOnceAndMixesItsExactSamplesOnTwoTracks()
    {
        // A minimal IEEE-float stereo WAV written by hand.
        var samples = Enumerable.Range(0, 64).SelectMany(i => new[] { i / 256f, i / 512f }).ToArray();
        var path = Path.Combine(Directory.CreateTempSubdirectory("m054-wav-").FullName, "ramp.wav");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write("RIFF"u8);
            writer.Write(36 + (samples.Length * 4));
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)3);
            writer.Write((short)2);
            writer.Write(48000);
            writer.Write(48000 * 8);
            writer.Write((short)8);
            writer.Write((short)32);
            writer.Write("data"u8);
            writer.Write(samples.Length * 4);
            foreach (var sample in samples)
            {
                writer.Write(sample);
            }
        }

        float[] mixed;
        using (var audio = AudioEngine.CreateOffline())
        {
            var sound = audio.LoadFile(path);
            audio.CreateTrack().Play(sound);
            audio.CreateTrack().Play(sound);
            mixed = audio.Render(64);
        }

        await Assert.That(mixed.SequenceEqual(samples.Select(s => s * 2))).IsTrue();
    }

    [Test]
    public async Task ReleasingASoundStopsItsTracksAndLeavesTheOthersPlaying()
    {
        float[] both, after, reused;
        bool stopped, detached;
        int sounds;
        using (var audio = AudioEngine.CreateOffline())
        {
            var quarter = audio.LoadPcm(Constant(0.125f, 1000), 2, 48000);
            var half = audio.LoadPcm(Constant(0.25f, 1000), 2, 48000);
            var first = audio.CreateTrack();
            var second = audio.CreateTrack();
            var third = audio.CreateTrack();
            first.Play(quarter);
            second.Play(half);
            third.Play(half);
            both = audio.Render(64);
            half.Dispose();
            half.Dispose();
            after = audio.Render(64);
            stopped = !second.IsPlaying && !third.IsPlaying && first.IsPlaying;
            detached = second.Sound is null && third.Sound is null && ReferenceEquals(first.Sound, quarter);
            Assert.Throws<ObjectDisposedException>(() => second.Play(half));
            sounds = audio.LiveSounds;

            // A track that lost its sound takes another one.
            second.Play(quarter);
            reused = audio.Render(64);
        }

        await Assert.That(AllNear(both, 0.625f)).IsTrue();
        await Assert.That(AllNear(after, 0.125f)).IsTrue();
        await Assert.That(AllNear(reused, 0.25f)).IsTrue();
        await Assert.That(stopped).IsTrue();
        await Assert.That(detached).IsTrue();
        await Assert.That(sounds).IsEqualTo(1);
    }

    [Test]
    public async Task ReleasingATrackSilencesItAndKeepsTheSoundForReuse()
    {
        float[] after, again;
        int tracks, sounds;
        using (var audio = AudioEngine.CreateOffline())
        {
            var sound = audio.LoadPcm(Constant(0.25f, 1000), 2, 48000);
            var track = audio.CreateTrack();
            track.Play(sound);
            audio.Render(16);
            track.Dispose();
            track.Dispose();
            after = audio.Render(64);
            Assert.Throws<ObjectDisposedException>(() => track.Play(sound));
            Assert.Throws<ObjectDisposedException>(track.Stop);
            (tracks, sounds) = (audio.LiveTracks, audio.LiveSounds);
            audio.CreateTrack().Play(sound);
            again = audio.Render(64);
        }

        await Assert.That(AllNear(after, 0f)).IsTrue();
        await Assert.That(AllNear(again, 0.25f)).IsTrue();
        await Assert.That((tracks, sounds)).IsEqualTo((0, 1));
    }

    [Test]
    public async Task ForeignSoundsAreRefusedAndLateDisposalIsHarmless()
    {
        var first = AudioEngine.CreateOffline();
        var second = AudioEngine.CreateOffline();
        var foreign = second.LoadPcm(Constant(0.5f, 64), 2, 48000);
        var own = first.LoadPcm(Constant(0.25f, 64), 2, 48000);
        var track = first.CreateTrack();

        var error = Assert.Throws<MultimediaException>(() => track.Play(foreign));
        var assigned = track.Sound;
        first.Dispose();
        track.Dispose();
        own.Dispose();
        foreign.Dispose();
        var remaining = second.LiveSounds;
        second.Dispose();
        foreign.Dispose();

        await Assert.That(error.Code).IsEqualTo("audio.ownership");
        await Assert.That(assigned).IsNull();
        await Assert.That((own.IsDisposed, track.IsDisposed, foreign.IsDisposed)).IsEqualTo((true, true, true));
        await Assert.That(remaining).IsEqualTo(0);
    }

    [Test]
    public async Task ReleasedSoundsAndTracksDoNotAccumulateNativeAllocations()
    {
        int before, after, sounds, tracks;
        using (var audio = AudioEngine.CreateOffline())
        {
            void Cycle()
            {
                using var sound = audio.LoadPcm(Constant(0.1f, 256), 2, 48000);
                using var track = audio.CreateTrack();
                track.Play(sound);
                audio.Render(32);
            }

            for (var i = 0; i < 10; i++)
            {
                Cycle();
            }

            before = SDL.GetNumAllocations();
            for (var i = 0; i < 200; i++)
            {
                Cycle();
            }

            after = SDL.GetNumAllocations();
            (sounds, tracks) = (audio.LiveSounds, audio.LiveTracks);
        }

        // Retaining even one allocation per cycle would add 200.
        await Assert.That(after - before).IsLessThan(20);
        await Assert.That((sounds, tracks)).IsEqualTo((0, 0));
    }

    [Test]
    public async Task RepeatedEnginesCleanUpAndDisposedResourcesRefuseUse()
    {
        var live = SdlRuntime.LiveCount;
        for (var i = 0; i < 20; i++)
        {
            var audio = AudioEngine.CreateOffline();
            var sound = audio.LoadPcm(Constant(0.1f, 16), 2, 48000);
            var track = audio.CreateTrack();
            audio.Dispose();
            audio.Dispose();
            Assert.Throws<ObjectDisposedException>(() => track.Play(sound));
        }

        using var engine = AudioEngine.CreateOffline();
        var missing = Assert.Throws<MultimediaException>(() => engine.LoadFile("does-not-exist.wav"));
        var badPcm = Assert.Throws<MultimediaException>(() => engine.LoadPcm(new float[3], 2, 48000));

        await Assert.That(missing.Code).IsEqualTo("audio.load");
        await Assert.That(badPcm.Code).IsEqualTo("audio.pcm");
        await Assert.That(SdlRuntime.LiveCount).IsEqualTo(live + 1);
    }
}

[NotInParallel("native")]
public sealed class GraphicsLifecycleTests
{
    [Test]
    public async Task RepeatedCreationRendersIdenticallyAndReleasesEveryResource()
    {
        var package = Fixtures.Load("humanoid_overhead");
        var camera = new Camera(0, 90, 32);
        var images = new List<byte[]>();
        var leftovers = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            using var device = GraphicsDevice.Create(Gpu.Backend);
            using (var renderer = new SpriteRenderer(device, [package]))
            using (var target = renderer.CreateTarget(64, 64))
            {
                renderer.Render(target, [new("a", package, Vector3.Zero)], camera);
                images.Add(renderer.ReadPixels(target).Pixels);
            }

            leftovers.Add(device.LiveResources);
        }

        await Assert.That(leftovers.All(n => n == 0)).IsTrue();
        await Assert.That(images.All(p => p.SequenceEqual(images[0]))).IsTrue();
        await Assert.That(SdlRuntime.LiveCount).IsEqualTo(0);
    }

    [Test]
    public async Task LoadedNativeVersionsMatchThePinnedPackages()
    {
        var versions = NativeVersions.Query();

        await Assert.That(versions.SdlNative).IsEqualTo("3.4.20");
        await Assert.That(versions.MixerNative).IsEqualTo("3.2.4");
        await Assert.That(versions.Binding).StartsWith("3.4.20");
    }

    [Test]
    public async Task CapturedImagesRoundTripExactlyAndOtherPngFormatsAreRefused()
    {
        var image = new Assets.RgbaImage(3, 2, [.. Enumerable.Range(0, 24).Select(i => (byte)(i * 11))]);
        var path = Path.Combine(Directory.CreateTempSubdirectory("m054-capture-").FullName, "seq", "x.png");
        FrameCapture.Save(image, path);
        var bytes = File.ReadAllBytes(path);
        var decoded = Assets.PngCodec.Decode(bytes);
        bytes[25] = 2;

        var error = Assert.Throws<MultimediaException>(() => Assets.PngCodec.Decode(bytes));

        await Assert.That(decoded.Pixels.SequenceEqual(image.Pixels)).IsTrue();
        await Assert.That(error.Code).IsEqualTo("asset.png.format");
    }

    [Test]
    public async Task PartialFailuresReportACodeAndReleaseWhatWasCreated()
    {
        var package = Fixtures.Load("humanoid_overhead");
        string shader, partial, backend;
        int afterShader, afterPartial;
        using (var device = GraphicsDevice.Create(Gpu.Backend))
        {
            shader = Assert.Throws<MultimediaException>(() => new SpriteRenderer(device, [package], new RendererOptions { ShaderSource = (_, _) => [1, 2, 3, 4] })).Code;
            afterShader = device.LiveResources;
            var calls = 0;
            partial = Assert.Throws<InvalidOperationException>(() => new SpriteRenderer(device, [package], new RendererOptions
            {
                // The vertex shader exists on the GPU when the fragment stage fails.
                ShaderSource = (stage, format) => ++calls == 1 ? Bytecode(stage, format) : throw new InvalidOperationException("injected"),
            })).Message;
            afterPartial = device.LiveResources;
        }

        backend = Assert.Throws<MultimediaException>(() => GraphicsDevice.Create("no-such-backend")).Code;
        using var recovered = GraphicsDevice.Create(Gpu.Backend);

        await Assert.That(shader).IsEqualTo("gpu.resource");
        await Assert.That(partial).IsEqualTo("injected");
        await Assert.That(afterShader).IsEqualTo(0);
        await Assert.That(afterPartial).IsEqualTo(0);
        await Assert.That(backend).IsEqualTo("gpu.device");
        await Assert.That(recovered.Diagnostics.Backend).IsNotEmpty();
    }

    [Test]
    public async Task InteractivePresentationAndOffscreenShareOnePathAndProduceTheSamePixels()
    {
        var meadow = Fixtures.Load("meadow_columns_top");
        var worker = Fixtures.Load("humanoid_overhead");
        var camera = new Camera(0, 90, 32) { Target = new Vector3(6, 0, 6), Zoom = 0.75f };
        SpriteInstance[] instances = [new("m", meadow, Vector3.Zero), new("w", worker, new Vector3(6, 3.5f, 6)) { YawDegrees = 30 }];
        byte[] offscreen, windowed;
        bool presented;
        int quads, draws, leftovers;
        using (var device = GraphicsDevice.Create(Gpu.Backend))
        {
            using (var renderer = new SpriteRenderer(device, [meadow, worker]))
            using (var target = renderer.CreateTarget(320, 240))
            {
                renderer.Render(target, instances, camera);
                offscreen = renderer.ReadPixels(target).Pixels;
                using var window = new GameWindow(device, "Engine test", 320, 240);
                var stats = renderer.Render(target, instances, camera, window: window);
                windowed = renderer.ReadPixels(target).Pixels;
                (presented, quads, draws) = (stats.Presented, stats.Quads, stats.DrawCalls);
            }

            leftovers = device.LiveResources;
        }

        await Assert.That(presented).IsTrue();
        await Assert.That(windowed.SequenceEqual(offscreen)).IsTrue();
        await Assert.That(quads).IsGreaterThan(144);
        await Assert.That(draws).IsEqualTo(1);
        await Assert.That(leftovers).IsEqualTo(0);
    }

    private static byte[] Bytecode(string stage, string format)
    {
        using var stream = typeof(SpriteRenderer).Assembly.GetManifestResourceStream($"shaders/sprite.{stage}.{format}")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
