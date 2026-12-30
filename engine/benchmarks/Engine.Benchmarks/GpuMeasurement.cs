using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Multimedia.Native;
using Engine.Multimedia.Rendering;

namespace Engine.Benchmarks;

/// <summary>
/// Frame-level measurement on a real device. SDL_GPU exposes no timestamp queries, so GPU cost is
/// reported as submit-to-fence completion time, including queueing and synchronization.
/// </summary>
public static class GpuMeasurement
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int Warmup = 60;
    private const int Frames = 300;

    public static void Run(string? output, string? backend)
    {
        var results = new List<object>();
        GraphicsDiagnostics? gpu = null;
        foreach (var name in Workload.Names)
        {
            var workload = Workload.Create(name);
            using var device = GraphicsDevice.Create(backend);
            gpu = device.Diagnostics;
            var residency = Stopwatch.GetTimestamp();
            using var renderer = new SpriteRenderer(device, workload.Packages);
            var residencyTime = Stopwatch.GetElapsedTime(residency);
            using var target = renderer.CreateTarget(Width, Height);
            for (var i = 0; i < Warmup; i++)
            {
                renderer.Render(target, workload.Instances, workload.Camera, waitForCompletion: true);
            }

            var stats = new List<FrameStats>(Frames);
            for (var i = 0; i < Frames; i++)
            {
                stats.Add(renderer.Render(target, workload.Instances, workload.Camera, waitForCompletion: true));
            }

            var readback = new List<double>(30);
            for (var i = 0; i < 30; i++)
            {
                var started = Stopwatch.GetTimestamp();
                renderer.ReadPixels(target);
                readback.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }

            results.Add(new
            {
                workload = name,
                instances = stats[0].Instances,
                quads = stats[0].Quads,
                drawCalls = stats[0].DrawCalls,
                instanceBytesPerFrame = stats[0].InstanceBytes,
                packages = workload.Packages.Select(p => new { p.Name, sourceBytes = p.SourceBytes, decodedBytes = p.DecodedBytes }),
                atlas = AtlasReport(renderer.Atlas),
                residencyMs = residencyTime.TotalMilliseconds,
                cpuPrepareMs = Summary(stats.Select(s => s.Prepare.TotalMilliseconds)),
                cpuSubmitMs = Summary(stats.Select(s => s.Submit.TotalMilliseconds)),
                submitToFenceMs = Summary(stats.Select(s => s.Completion!.Value.TotalMilliseconds)),
                readbackMs = Summary(readback),
            });
        }

        foreach (var (kind, count) in new[] { ("layered", 100), ("layered", 1000), ("layered", 5000), ("tinted", 100), ("tinted", 1000), ("tinted", 5000) })
        {
            using var device = GraphicsDevice.Create(backend);
            gpu = device.Diagnostics;
            results.Add(Characters(device, kind, count));
        }

        var report = JsonSerializer.Serialize(
            new
            {
                measuredAt = DateTimeOffset.Now,
                configuration =
#if DEBUG
                    "Debug",
#else
                    "Release",
#endif
                runtime = RuntimeInformation.FrameworkDescription,
                os = RuntimeInformation.OSDescription,
                processors = Environment.ProcessorCount,
                versions = NativeVersions.Query(),
                gpu,
                target = new { Width, Height, format = "R8G8B8A8_UNORM + D32_FLOAT" },
                warmupFrames = Warmup,
                measuredFrames = Frames,
                timing = "Completion is submit-to-fence wall time, not a GPU timestamp. Readback is separate.",
                results,
            },
            new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(report);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, report);
        }
    }

    /// <summary>Composed characters: caller-side preparation, then submission measured on its own.</summary>
    private static object Characters(GraphicsDevice device, string kind, int count)
    {
        var workload = CharacterWorkload.Create(kind, count);
        using var renderer = new SpriteRenderer(device, workload.Packages);
        using var target = renderer.CreateTarget(Width, Height);
        var palettes = renderer.CreatePalettes(17);
        for (var i = 0; i < 16; i++)
        {
            var id = palettes.Add();
            foreach (var identity in renderer.Atlas.Materials.Identities)
            {
                palettes.Set(id, renderer.Atlas.Materials.Resolve(identity), (byte)(id * 13), (byte)(id * 29), (byte)(id * 71));
            }
        }

        var frame = new FramePreparer(renderer.Atlas);
        var prepare = new List<double>(Frames);
        var stats = new List<FrameStats>(Frames);
        long managed = 0;
        for (var i = 0; i < Warmup + Frames; i++)
        {
            var started = Stopwatch.GetTimestamp();
            frame.Begin(workload.Camera, Width, Height, palettes);
            foreach (var character in workload.Characters)
            {
                character.AddTo(frame, i * 0.016);
            }

            frame.Complete();
            var prepared = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = renderer.Render(target, frame, waitForCompletion: true);
            if (i >= Warmup)
            {
                managed += GC.GetAllocatedBytesForCurrentThread() - before;
                prepare.Add(prepared);
                stats.Add(result);
            }
        }

        return new
        {
            workload = $"characters-{kind}-{count}",
            instances = stats[0].Instances,
            quads = stats[0].Quads,
            drawCalls = stats[0].DrawCalls,
            instanceBytesPerFrame = stats[0].InstanceBytes,
            atlas = AtlasReport(renderer.Atlas),
            cpuPrepareMs = Summary(prepare),
            cpuSubmitMs = Summary(stats.Select(s => s.Submit.TotalMilliseconds)),
            submitToFenceMs = Summary(stats.Select(s => s.Completion!.Value.TotalMilliseconds)),
            managedBytesPerSubmission = managed / Frames,
        };
    }

    private static object AtlasReport(AtlasLayout atlas) => new
    {
        atlas.PageSize,
        atlas.PageCount,
        atlas.ImageCount,
        atlas.RecolorPageSize,
        atlas.RecolorPageCount,
        atlas.RecolorImageCount,
        materialTextureBytes = atlas.RecolorTextureBytes,
        textureBytes = atlas.TextureBytes,
    };

    private static object Summary(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return new
        {
            median = Math.Round(sorted[sorted.Length / 2], 4),
            p95 = Math.Round(sorted[(int)(sorted.Length * 0.95)], 4),
            max = Math.Round(sorted[^1], 4),
        };
    }
}
