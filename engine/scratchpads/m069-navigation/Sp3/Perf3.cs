using System.Diagnostics;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Crowd = M069.Scratchpad.Sp2.Crowd;
using Locomotion = M069.Scratchpad.Sp2.Locomotion;

/// <summary>
/// Sustained work under an ongoing crowd: the goals are 60 s away, so nobody has arrived in the 40 s that are run.
/// No observer, no trace.
/// </summary>
internal static class Perf3
{
    private const int Window = 100;

    public static void Run(string output, string sha)
    {
        Directory.CreateDirectory(output);
        var lines = new List<string>();
        foreach (var count in new[] { 128, 512, 1024 })
        {
            foreach (var (spacing, oneWay) in new[] { (250, false), (90, false), (90, true) })
            {
                foreach (var config in new[] { "F1", "A", "C", "P", "D", "W", "F", "L2", "L2+", "L2+ capped", "H-C+L2", "H-P+L2+", "mixed3" })
                {
                    lines.Add(JsonSerializer.Serialize(Measure(count, spacing, oneWay, config, sha), Study.Json));
                    File.WriteAllLines(Path.Combine(output, "cost.jsonl"), lines);
                }

                Console.WriteLine($"{count} {spacing} {(oneWay ? "one-way" : "opposing")}");
            }
        }
    }

    private static object Measure(int count, int spacing, bool oneWay, string config, string sha)
    {
        var capped = config == "L2+ capped";
        var cold = GC.GetAllocatedBytesForCurrentThread();
        var crowd = new Crowd(count, spacing, capped ? "L2+" : config, oneWay);
        if (capped)
        {
            (crowd.Locomotion!.AttemptsPerUpdate, crowd.Locomotion.ExpansionsPerUpdate) = (16, 8000);
        }

        cold = GC.GetAllocatedBytesForCurrentThread() - cold;
        var warm = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Window; i++)
        {
            crowd.Tick();
        }

        warm = GC.GetAllocatedBytesForCurrentThread() - warm;
        GC.Collect();
        var heap = GC.GetTotalMemory(true);
        var windows = new List<object>();
        for (var window = 0; window < 3; window++)
        {
            var work = Total(crowd.Locomotion);
            var (g0, g1, g2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            var from = crowd.Positions();
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < Window; i++)
            {
                crowd.Tick();
            }

            clock.Stop();
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var after = Total(crowd.Locomotion);
            var to = crowd.Positions();
            var decisions = Math.Max(1, after.Decisions - work.Decisions);
            windows.Add(new
            {
                bytesPerTick = bytes / Window,
                bytesPerSimulatedSecond = bytes / 10,
                gen0 = GC.CollectionCount(0) - g0,
                gen1 = GC.CollectionCount(1) - g1,
                gen2 = GC.CollectionCount(2) - g2,
                millisecondsPerTick = Math.Round(clock.Elapsed.TotalMilliseconds / Window, 3),
                progressCmPerSecond = Math.Round((to.X - from.X) / 10, 1),
                activeShare = Math.Round(to.Moving, 2),
                refusedShare = Math.Round((after.Refused - work.Refused) / (double)decisions, 3),
                neighboursPerDecision = Math.Round((after.Neighbours - work.Neighbours) / (double)decisions, 1),
                candidatesPerDecision = Math.Round((after.Candidates - work.Candidates) / (double)decisions, 2),
                checksPerDecision = Math.Round((after.Checks - work.Checks) / (double)decisions, 1),
                constraintsPerDecision = Math.Round((after.Constraints - work.Constraints) / (double)decisions, 2),
                searches = after.Searches - work.Searches,
                failures = after.Failures - work.Failures,
                expansions = after.Expansions - work.Expansions,
                deferred = after.Deferred - work.Deferred,
                exhausted = after.Exhausted - work.Exhausted,
            });
        }

        var retained = GC.GetTotalMemory(true) - heap;
        var grid = crowd.Locomotion?.GridCapacity ?? 0;
        var (mostAttempts, mostExpansions) = (crowd.Locomotion?.MostAttempts ?? 0, crowd.Locomotion?.MostExpansions ?? 0);
        crowd.Trim();
        GC.KeepAlive(crowd);
        return new
        {
            sourceRevision = sha,
            timestamp = DateTimeOffset.UtcNow,
            actors = count,
            spacing,
            flow = oneWay ? "one-way" : "opposing",
            config,
            coldSetupBytes = cold,
            warmupBytes = warm,
            retainedGrowthBytes = retained,
            gridCells = grid,
            mostSearchesInAnUpdate = mostAttempts,
            mostExpansionsInAnUpdate = mostExpansions,
            windows,
        };
    }

    private static Work Total(Locomotion? locomotion)
    {
        var total = new Work();
        foreach (var s in locomotion?.States ?? [])
        {
            total.Add(s.Work);
        }

        return total;
    }
}

/// <summary>Twenty warmed ticks of 128 walkers in an ongoing crowd, rebuilt for every iteration.</summary>
[MemoryDiagnoser]
public class Sp3Benchmarks
{
    private const int Ticks = 20;

    private Crowd _crowd = null!;

    [Params("A", "C", "P", "D", "W", "F", "L2+", "H-P+L2+")]
    public string Config { get; set; } = "";

    [Params(false, true)]
    public bool OneWay { get; set; }

    [IterationSetup]
    public void Setup()
    {
        _crowd = new Crowd(128, 90, Config, OneWay);
        for (var i = 0; i < 100; i++)
        {
            _crowd.Tick();
        }
    }

    [Benchmark(OperationsPerInvoke = Ticks)]
    public void Tick()
    {
        for (var i = 0; i < Ticks; i++)
        {
            _crowd.Tick();
        }
    }
}
