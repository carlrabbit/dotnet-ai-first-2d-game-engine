using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Engine.Multimedia.Rendering;
using Engine.Simulation;
using Engine.Viewer;

namespace Engine.Benchmarks;

/// <summary>
/// Large repeated-module landscapes through real manifest ingestion and a real device: retained memory,
/// selection counts, GPU resources and bytes allocated per warmed frame, selection to submission. Times
/// are diagnostic only.
/// </summary>
public static class TerrainMeasurement
{
    private const int Width = 640;
    private const int Height = 480;
    private const int Warmup = 240;
    private const int Frames = 1200;

    public static void Run(string? output, string? backend)
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "tests", "fixtures", "terrain")))
        {
            at = at.Parent;
        }

        var assets = Path.Combine(at!.FullName, "tests", "fixtures", "terrain", "assets");
        var results = new List<object>();
        GraphicsDiagnostics? gpu = null;
        var root = Directory.CreateTempSubdirectory("terrain-measure-").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(root, "assets", Path.GetRelativePath(assets, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            // A discarded first pass keeps one-time runtime initialization out of the retained figures.
            var manifest = Manifest(root, 100);
            _ = TerrainScene.Load(manifest, "top");
            _ = TerrainScene.Load(manifest, "iso");
            foreach (var count in (int[])[10_000, 100_000])
            {
                manifest = Manifest(root, count);
                foreach (var profile in (string[])["top", "iso"])
                {
                    results.Add(Measure(manifest, count, profile, backend, out gpu));
                }
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        var report = JsonSerializer.Serialize(
            new
            {
                measuredAt = DateTimeOffset.Now,
                configuration = new
                {
                    runtime = RuntimeInformation.FrameworkDescription,
                    os = RuntimeInformation.OSDescription,
                    processors = Environment.ProcessorCount,
                    target = new { Width, Height },
                    warmupFrames = Warmup,
                    measuredFrames = Frames,
                },
                gpu,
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

    private static object Measure(string manifest, int count, string profile, string? backend, out GraphicsDiagnostics gpu)
    {
        // Retained means released with the object. A discarded load first sizes the pooled parser buffers,
        // which would otherwise be counted or be trimmed during the measurement.
        _ = Retained(() => TerrainScene.Load(manifest, profile));
        var contentBytes = Retained(() => TerrainContent.Load(manifest));
        var sceneBytes = Retained(() => TerrainScene.Load(manifest, profile));
        var started = Stopwatch.GetTimestamp();
        var scene = TerrainScene.Load(manifest, profile);
        var loadTime = Stopwatch.GetElapsedTime(started);

        using var device = GraphicsDevice.Create(backend);
        gpu = device.Diagnostics;
        using var renderer = new SpriteRenderer(device, scene.Packages);
        using var target = renderer.CreateTarget(Width, Height);
        var frame = new FramePreparer(renderer.Atlas);

        // One local view and a small pan around it; cameras are made once, as a game would keep one.
        var cameras = Enumerable.Range(0, 120)
            .Select(i => scene.View with { Target = new Vector3((i % 40) * 0.1f, 0, (i / 40) * 0.7f) })
            .ToArray();
        var wide = scene.View with { Zoom = 0.05f };

        var fresh = GC.GetAllocatedBytesForCurrentThread();
        SpriteFieldSelection selection = default;
        FrameStats stats = default;
        for (var i = 0; i < Warmup; i++)
        {
            Step(i);
        }

        var warmupBytes = GC.GetAllocatedBytesForCurrentThread() - fresh;
        var local = Stats(cameras[0]);
        int gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2);
        var thread = GC.GetAllocatedBytesForCurrentThread();
        var process = GC.GetTotalAllocatedBytes(precise: true);
        started = Stopwatch.GetTimestamp();
        for (var i = 0; i < Frames; i++)
        {
            Step(i);
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        var processBytes = GC.GetTotalAllocatedBytes(precise: true) - process;
        var threadBytes = GC.GetAllocatedBytesForCurrentThread() - thread;
        var collections = new[] { GC.CollectionCount(0) - gen0, GC.CollectionCount(1) - gen1, GC.CollectionCount(2) - gen2 };
        var resources = renderer.Resources;
        var live = device.LiveResources;

        // Characterization only: a view far wider than a local one.
        var overview = Stats(wide);

        GC.KeepAlive(scene);
        return new
        {
            profile,
            placements = count,
            manifestBytes = new FileInfo(manifest).Length,
            definitions = scene.Content.Definitions.Count,
            packages = scene.Packages.Count,
            loadMs = loadTime.TotalMilliseconds,
            retainedContentBytes = contentBytes,
            retainedSceneBytes = sceneBytes,
            warmupAllocatedBytes = warmupBytes,
            fieldCells = scene.Field.CellCount,
            localView = local,
            warmed = new
            {
                frames = Frames,
                processAllocatedBytes = processBytes,
                threadAllocatedBytes = threadBytes,
                gen012 = collections,
                meanFrameMs = elapsed.TotalMilliseconds / Frames,
            },
            gpuResources = new { resources.AtlasTextureBytes, resources.InstanceBufferBytes, resources.PaletteBufferBytes, liveObjects = live },
            zoomedOut = overview,
        };

        void Step(int i)
        {
            frame.Begin(cameras[i % cameras.Length], Width, Height);
            selection = scene.Field.AddTo(frame);
            frame.Complete();
            stats = renderer.Render(target, frame, waitForCompletion: false);
        }

        object Stats(Camera camera)
        {
            frame.Begin(camera, Width, Height);
            selection = scene.Field.AddTo(frame);
            frame.Complete();
            stats = renderer.Render(target, frame, waitForCompletion: true);
            return new { selection.Examined, selection.Submitted, stats.Quads, stats.DrawCalls, stats.InstanceBytes };
        }
    }

    private static object? _held;

    private static long Retained(Func<object> create)
    {
        Hold(create);
        var with = GC.GetTotalMemory(forceFullCollection: true);
        _held = null;
        return with - GC.GetTotalMemory(forceFullCollection: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Hold(Func<object> create) => _held = create();

    /// <summary>One module per square metre: mostly ground, a tenth rocks and stairs.</summary>
    private static string Manifest(string root, int count)
    {
        var side = (int)Math.Ceiling(Math.Sqrt(count));
        var names = new[] { "grass", "dirt", "cliff", "stairs" };
        var text = new StringBuilder("{\"schemaVersion\":1,\"definitions\":[");
        text.AppendJoin(',', names.Select(n => $"{{\"id\":\"{n}\",\"packages\":{{\"top\":\"assets/{n}_top\",\"iso\":\"assets/{n}_iso\"}}}}"));
        text.Append("],\"placements\":[");
        for (var i = 0; i < count; i++)
        {
            var name = names[i % 10 == 0 ? 2 + (i / 10 % 2) : i % 7 == 0 ? 1 : 0];
            var x = ((i % side) - (side / 2)) * 100;
            var z = ((i / side) - (side / 2)) * 100;
            text.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "" : ",")}{{\"id\":\"p{i}\",\"definition\":\"{name}\",\"x\":{x},\"y\":0,\"z\":{z},\"yaw\":0}}");
        }

        text.Append("],\"contexts\":[\"ground\"],\"materials\":[");
        var blocks = Enumerable.Range(0, (side + 9) / 10 * ((side + 9) / 10)).Select(i =>
            (X: ((i % ((side + 9) / 10)) * 1000) - (side / 2 * 100), Z: ((i / ((side + 9) / 10)) * 1000) - (side / 2 * 100))).ToArray();
        text.AppendJoin(',', blocks.Select(b => string.Create(CultureInfo.InvariantCulture, $"{{\"context\":\"ground\",\"material\":\"grass\",\"minX\":{b.X},\"minZ\":{b.Z},\"maxX\":{b.X + 1000},\"maxZ\":{b.Z + 1000}}}")));
        text.Append("],\"restrictions\":[");
        text.AppendJoin(',', blocks.Select(b => string.Create(CultureInfo.InvariantCulture, $"{{\"context\":\"ground\",\"minX\":{b.X},\"minZ\":{b.Z},\"maxX\":{b.X + 100},\"maxZ\":{b.Z + 100}}}")));
        text.Append("],\"connections\":[]}");
        var path = Path.Combine(root, $"scene{count}.json");
        File.WriteAllText(path, text.ToString());
        return path;
    }
}
