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
                atlas = new { renderer.Atlas.PageSize, renderer.Atlas.PageCount, renderer.Atlas.ImageCount, textureBytes = renderer.Atlas.TextureBytes },
                residencyMs = residencyTime.TotalMilliseconds,
                cpuPrepareMs = Summary(stats.Select(s => s.Prepare.TotalMilliseconds)),
                cpuSubmitMs = Summary(stats.Select(s => s.Submit.TotalMilliseconds)),
                submitToFenceMs = Summary(stats.Select(s => s.Completion!.Value.TotalMilliseconds)),
                readbackMs = Summary(readback),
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
