using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Engine.Gameplay.Examples;
using Engine.Gameplay.Perception;
using Engine.Simulation.Producer;

namespace Engine.Simulation.Benchmarks;

/// <summary>Counts, retention and warmed allocation of perception and static physical content. Times are diagnostic.</summary>
internal static class PerceptionCharacterization
{
    private const int MeasuredPeriods = 5;

    public static int Run(string[] args)
    {
        var report = new Dictionary<string, object>
        {
            ["environment"] = new
            {
                Environment.OSVersion.VersionString,
                Environment.ProcessorCount,
                runtime = Environment.Version.ToString(),
            },
            ["serial"] = Scenario(ExecutionMode.Serial),
            ["parallel"] = Scenario(ExecutionMode.Parallel),
            ["mutations"] = Mutations(),
            ["static10k"] = Static(10_000),
            ["static100k"] = Static(100_000),
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        var at = Array.IndexOf(args, "--out");
        if (at >= 0 && at + 1 < args.Length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[at + 1]))!);
            File.WriteAllText(args[at + 1], json);
        }

        Console.WriteLine(json);
        return 0;
    }

    private static object Scenario(ExecutionMode mode)
    {
        var workload = new PerceptionWorkload(mode);
        var world = workload.World;
        var scratch = world.SurvivorScratch.Concat(world.HordeScratch).Append(world.ScoutScratch).ToArray();
        foreach (var item in scratch)
        {
            item.ResetCounters();
        }

        var before = workload.Retention();
        var acquisitions = world.Acquisitions.ToArray();
        GC.Collect();
        var heap = GC.GetTotalMemory(true);
        var collections = GC.CollectionCount(0);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < MeasuredPeriods; i++)
        {
            workload.Run(PerceptionWorkload.Period);
        }

        clock.Stop();
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var seconds = MeasuredPeriods * PerceptionWorkload.Period.Microseconds / 1_000_000;
        return new
        {
            world.Scale,
            simulatedSeconds = seconds,
            milliseconds = clock.Elapsed.TotalMilliseconds,
            allocatedBytes = allocated,
            gen0 = GC.CollectionCount(0) - collections,
            heapGrowthBytes = GC.GetTotalMemory(true) - heap,
            candidateQueries = scratch.Sum(s => s.Queries),
            bodiesExamined = scratch.Sum(s => s.Examined),
            obstructionTests = scratch.Sum(s => s.SightTests),
            detections = scratch.Sum(s => s.Detected),
            indexCellsVisited = scratch.Sum(s => s.Segments.CellsVisited),
            staticNodesVisited = scratch.Sum(s => s.Segments.NodesVisited),
            uniqueCandidates = scratch.Sum(s => s.Segments.Candidates),
            maskTests = scratch.Sum(s => s.Segments.ShapeTests),
            fullScans = scratch.Sum(s => s.Segments.Scans),
            acquisitions = Enum.GetValues<Acquisition>().ToDictionary(a => a.ToString(), a => world.Acquisitions[(int)a] - acquisitions[(int)a]),
            retentionBefore = Describe(before),
            retentionAfter = Describe(workload.Retention()),
            deduplicationBytes = scratch.Sum(s => s.Segments.ReservedBytes),
            staticField = new { world.Statics.Count, vision = world.Statics.Contributions(0), world.Statics.RetainedBytes },
            sharedRecordsIfCopiedPerClone = (long)workload.Retention().Shared * world.Scale.Clones,
        };
    }

    private static object Describe((int Shared, int Personal, int PersonalCapacity, int Members, int Buffers, int Detections, int Candidates) r) => new
    {
        sharedRecords = r.Shared,
        personalRecords = r.Personal,
        personalCapacity = r.PersonalCapacity,
        memberships = r.Members,
        bufferCapacity = r.Buffers,
        detectionCapacity = r.Detections,
        candidateCapacity = r.Candidates,
    };

    /// <summary>A separately observed window, since retaining records allocates.</summary>
    private static object Mutations()
    {
        var workload = new PerceptionWorkload();
        using var evidence = workload.World.World.Subscribe(new MutationFilter());
        workload.Run(PerceptionWorkload.Period);
        var records = evidence.Drain();
        return new
        {
            simulatedSeconds = 8,
            records = records.Length,
            commits = records.Select(r => r.CommitId).Distinct().Count(),
            byStore = records.GroupBy(r => r.Store?.Name ?? r.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count()),
        };
    }

    /// <summary>A square of visual modules, one in ten of which also has a physical contribution.</summary>
    private static object Static(int visuals)
    {
        var fixtures = Fixtures();
        var root = Directory.CreateTempSubdirectory("perception").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(fixtures, "assets", "cliff_top"), "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(root, "assets", "cliff_top", Path.GetRelativePath(Path.Combine(fixtures, "assets", "cliff_top"), file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            var side = (int)Math.Ceiling(Math.Sqrt(visuals));
            var manifest = Path.Combine(root, "scene.json");
            File.WriteAllText(manifest, Manifest(visuals, side));

            GC.Collect();
            var heap = GC.GetTotalMemory(true);
            var clock = Stopwatch.StartNew();
            var content = TerrainContent.Load(manifest);
            var contentMs = clock.Elapsed.TotalMilliseconds;
            var contentBytes = GC.GetTotalMemory(true) - heap;
            heap = GC.GetTotalMemory(true);
            clock.Restart();
            var field = TerrainPhysicalLoader.Load(content, ["vision", "movement"]);
            var fieldMs = clock.Elapsed.TotalMilliseconds;
            var fieldHeap = GC.GetTotalMemory(true) - heap;

            var scratch = new SegmentScratch();
            var candidates = new StaticCandidates();
            var extent = side * 100;
            long blocked = 0, areaCandidates = 0;
            void Queries()
            {
                var random = new Random(5);
                for (var i = 0; i < 10_000; i++)
                {
                    var from = new WorldPosition(random.Next(extent), 50, random.Next(extent));
                    var to = new WorldPosition(from.X + random.Next(-1500, 1500), 50, from.Z + random.Next(-1500, 1500));
                    blocked += field.IsObstructed(from, to, 0, scratch) ? 1 : 0;
                    field.Query(new SpatialArea(from.X - 500, from.Z - 500, from.X + 500, from.Z + 500), 1, candidates);
                    areaCandidates += candidates.Count;
                }
            }

            Queries();
            scratch.ResetCounters();
            (blocked, areaCandidates) = (0, 0);
            var capacity = candidates.Capacity;
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            clock.Restart();
            Queries();
            var queryMs = clock.Elapsed.TotalMilliseconds;
            allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            GC.KeepAlive(content);
            return new
            {
                visualPlacements = content.Placements.Count,
                physicalPlacements = field.Count,
                contentMilliseconds = contentMs,
                contentRetainedBytes = contentBytes,
                physicalMilliseconds = fieldMs,
                physicalHeapBytes = fieldHeap,
                fieldAccountedBytes = field.RetainedBytes,
                segmentQueries = 10_000,
                blocked,
                nodesVisited = scratch.NodesVisited,
                uniqueCandidates = scratch.Candidates,
                maskTests = scratch.ShapeTests,
                areaQueries = 10_000,
                areaCandidates,
                queryMilliseconds = queryMs,
                queryAllocatedBytes = allocated,
                candidateCapacityBefore = capacity,
                candidateCapacityAfter = candidates.Capacity,
            };
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Manifest(int visuals, int side)
    {
        var text = new StringBuilder("""{"schemaVersion":3,"contexts":["ground"],"materials":[],"restrictions":[],"connections":[],"navigationDomains":[],""");
        text.Append("""
            "definitions":[{"id":"cliff","packages":{"top":"assets/cliff_top"}}],
            "physicalDefinitions":[{"id":"face","package":"assets/cliff_top","timeIndex":0,"orientationIndex":0,"bakedYaw":0,
             "roles":{"vision":{"map":"solid","minY":0,"maxY":0.9},"movement":{"map":"solid","minY":0,"maxY":0.9}}}],
            "placements":[
            """);
        for (var i = 0; i < visuals; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "" : ",")}{{\"id\":\"v{i}\",\"definition\":\"cliff\",\"x\":{i % side * 100},\"y\":0,\"z\":{i / side * 100},\"yaw\":0}}");
        }

        text.Append("],\"physicalPlacements\":[");
        var random = new Random(1);
        for (var i = 0; i < visuals / 10; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"{(i == 0 ? "" : ",")}{{\"id\":\"p{i}\",\"definition\":\"face\",\"x\":{random.Next(side * 100)},\"y\":0,\"z\":{random.Next(side * 100)},\"yaw\":{random.Next(360)}}}");
        }

        return text.Append("]}").ToString();
    }

    private static string Fixtures()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "tests", "fixtures", "terrain");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/terrain was not found");
    }
}
