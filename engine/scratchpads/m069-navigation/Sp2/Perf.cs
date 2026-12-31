using System.Diagnostics;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace M069.Scratchpad.Sp2;

/// <summary>Two blocks of walkers crossing each other in open ground. No observer, no trace.</summary>
internal sealed class Crowd
{
    private readonly NavWorld _world;
    private readonly EntityId[] _ids;
    private readonly bool _oneWay;

    public Crowd(int count, int spacing, string config, bool oneWay = false)
    {
        var side = (int)Math.Ceiling(Math.Sqrt(count / 2.0));
        var block = side * spacing;
        var width = (2 * block) + 30000;
        var height = block + 1000;
        _world = new NavWorld(
            new Manifest().Domain("land", "ground", Engine.Navigation.Tests.Manifest.Box(0, 0, width, height)),
            policies: [NavWorld.Walk(speed: 200) with { BlockedRetries = 1_000_000 }]);
        _ids = new EntityId[count];
        _oneWay = oneWay;
        var random = new Random(47);
        for (var i = 0; i < count; i++)
        {
            var east = i % 2 == 0;
            var cell = i / 2;
            var x = 14000 + (east ? 0 : block + 600) + ((cell % side) * spacing) + random.Next(-10, 11);
            var z = 500 + ((cell / side) * spacing) + random.Next(-10, 11);
            _ids[i] = _world.Actor(x, z, definition: "red");
            _world.Go(_ids[i], _world.At(x + (east || oneWay ? 12000 : -12000), z));
        }

        if (config != "F1")
        {
            Locomotion = new Locomotion();
            var mix = config == "mixed3"
                ? [Policy.A, Policy.C, Sp3.Policies.P, Sp3.Policies.D, Sp3.Policies.W, Sp3.Policies.F, Policy.HCL2, Sp3.Policies.HP]
                : new[] { Policy.A, Policy.B2All, Policy.C, Policy.L2, Policy.HB1L1 };
            for (var i = 0; i < count; i++)
            {
                Locomotion.Assign(_ids[i], i, config is "mixed" or "mixed3" ? mix[i % mix.Length] : Named(config));
            }

            _world.Movement.Locomotion = Locomotion;
        }
    }

    public Locomotion? Locomotion { get; }

    public static Policy Named(string name) => Policy.Main.Concat(Sp3.Policies.Main).First(p => p.Name == name);

    public void Tick()
    {
        var result = _world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(100));
        if (result.Rejected != 0)
        {
            throw new InvalidOperationException($"{result}");
        }
    }

    public (double X, double Moving) Positions() => _world.Edit(c =>
    {
        var movers = c.Read(_world.Movement.Movers);
        var bodies = c.Read(_world.Bodies);
        double sum = 0, moving = 0;
        for (var i = 0; i < _ids.Length; i++)
        {
            // Progress towards each block's own goal side.
            sum += bodies.Get(_ids[i]).Position.X * (i % 2 == 0 || _oneWay ? 1.0 : -1.0);
            moving += movers.Get(_ids[i]).Status == MovementStatus.Active ? 1 : 0;
        }

        return (sum / _ids.Length, moving / _ids.Length);
    });

    public void Trim() => _world.Movement.Trim();
}

internal static class Perf
{
    public static void Run(string output, string sha)
    {
        Directory.CreateDirectory(output);
        var lines = new List<string>();
        foreach (var count in new[] { 128, 512, 1024 })
        {
            foreach (var (spacing, oneWay) in new[] { (250, false), (90, false), (90, true) })
            {
                foreach (var config in new[] { "F1", "A", "B1", "B2-side-cont-noretreat", "C", "L1", "L2", "H-B1+L1", "H-C+L2", "mixed" })
                {
                    lines.Add(JsonSerializer.Serialize(Measure(count, spacing, oneWay, config, sha), Study.Json));
                    Console.WriteLine(lines[^1]);
                    File.WriteAllLines(Path.Combine(output, "cost.jsonl"), lines);
                }
            }
        }
    }

    private static object Measure(int count, int spacing, bool oneWay, string config, string sha)
    {
        var cold = GC.GetAllocatedBytesForCurrentThread();
        var crowd = new Crowd(count, spacing, config, oneWay);
        cold = GC.GetAllocatedBytesForCurrentThread() - cold;

        // Warm up through the meeting of the blocks.
        var warm = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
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
            var gen0 = GC.CollectionCount(0);
            var from = crowd.Positions();
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < 50; i++)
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
                bytesPerTick = bytes / 50,
                bytesPerSimulatedSecond = bytes / 5,
                gen0 = GC.CollectionCount(0) - gen0,
                millisecondsPerTick = Math.Round(clock.Elapsed.TotalMilliseconds / 50, 3),
                progressCmPerSecond = Math.Round((to.X - from.X) / 5, 1),
                activeShare = Math.Round(to.Moving, 2),
                neighboursPerDecision = Math.Round((after.Neighbours - work.Neighbours) / (double)decisions, 1),
                candidatesPerDecision = Math.Round((after.Candidates - work.Candidates) / (double)decisions, 2),
                searches = after.Searches - work.Searches,
                failures = after.Failures - work.Failures,
                expansions = after.Expansions - work.Expansions,
            });
        }

        var retained = GC.GetTotalMemory(true) - heap;
        var grid = crowd.Locomotion?.GridCapacity ?? 0;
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

/// <summary>
/// Twenty warmed ticks of 128 crossing walkers. The crowd is rebuilt for every iteration, so that each times the same
/// stretch of the same scene and never one that its walkers have left.
/// </summary>
[MemoryDiagnoser]
public class LocomotionBenchmarks
{
    private const int Ticks = 20;

    private Crowd _crowd = null!;

    [Params("F1", "A", "B1", "C", "L1", "L2", "H-B1+L1", "mixed")]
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
