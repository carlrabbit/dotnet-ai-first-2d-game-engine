using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Multimedia.Native;
using Engine.Multimedia.Rendering;

namespace Engine.Benchmarks;

/// <summary>
/// Sustained effect frames on a real device: managed allocation of the whole loop (caller, then
/// preparation, then submission), resource sizes, and native submission and fence timing.
/// </summary>
public static class EffectMeasurement
{
    private const int Width = 1280;
    private const int Height = 720;
    private const int Warmup = 240;
    private const int Frames = 600;

    public static void Run(string? output, string? backend)
    {
        var results = new List<object>();
        GraphicsDiagnostics? gpu = null;
        foreach (var (name, drops, opaque) in new[]
                 {
                     ("rain-1000", 1000, "oblique-4"),
                     ("rain-10000", 10000, "oblique-4"),
                     ("rain-1000-over-1000-opaque", 1000, "oblique-1000"),
                     ("rain-100000-characterization", 100000, "oblique-4"),
                 })
        {
            var workload = new EffectWorkload(drops, opaque);
            using var device = GraphicsDevice.Create(backend);
            gpu = device.Diagnostics;
            using var renderer = new SpriteRenderer(device, workload.Scene.Packages, new RendererOptions { Effects = workload.Rain.Visuals });
            using var target = renderer.CreateTarget(Width, Height);
            var frame = new FramePreparer(renderer.Atlas, renderer.Effects);
            for (var i = 0; i < Warmup; i++)
            {
                workload.Frame(frame, Width, Height);
                renderer.Render(target, frame, waitForCompletion: true);
            }

            var live = device.LiveResources;
            var capacity = frame.EffectCapacity;
            var stats = new List<FrameStats>(Frames);
            var prepare = new List<double>(Frames);
            long caller = 0;
            long submission = 0;
            var collections = GC.CollectionCount(0);
            for (var i = 0; i < Frames; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                var started = Stopwatch.GetTimestamp();
                workload.Frame(frame, Width, Height);
                var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var middle = GC.GetAllocatedBytesForCurrentThread();
                var result = renderer.Render(target, frame, waitForCompletion: true);
                var after = GC.GetAllocatedBytesForCurrentThread();
                caller += middle - before;
                submission += after - middle;
                prepare.Add(elapsed);
                stats.Add(result);
            }

            results.Add(new
            {
                workload = name,
                opaqueQuads = stats[0].Quads,
                effectQuads = new { min = stats.Min(s => s.EffectQuads), max = stats.Max(s => s.EffectQuads) },
                drawCalls = stats.Max(s => s.DrawCalls),
                opaqueInstanceBytes = stats[0].InstanceBytes,
                effectInstanceBytesMax = stats.Max(s => s.EffectBytes),
                effectCapacity = new { before = capacity, after = frame.EffectCapacity },
                liveGpuObjects = new { before = live, after = device.LiveResources },
                resources = renderer.Resources,
                targetTransparencyBytes = target.TransparencyBytes,
                managedBytes = new { callerAndPreparation = caller, submission, frames = Frames },
                gen0Collections = GC.CollectionCount(0) - collections,
                callerAndPreparationMs = Summary(prepare),
                nativeSubmitMs = Summary(stats.Select(s => s.Submit.TotalMilliseconds)),
                submitToFenceMs = Summary(stats.Select(s => s.Completion!.Value.TotalMilliseconds)),
            });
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
                target = new { Width, Height },
                warmupFrames = Warmup,
                measuredFrames = Frames,
                timing = "Shared machine, descriptive only. Completion is submit-to-fence wall time, not a GPU timestamp.",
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
