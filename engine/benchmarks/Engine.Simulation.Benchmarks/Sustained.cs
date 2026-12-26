using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Repeated ticks for a fixed duration. A tick is: a parallel batch of four metabolism partitions, a sparse
/// read, a crop growth pass, then an operation of 200 atomic trades that follows them. Batch latency is the
/// wall time of the whole tick and includes any GC pause inside it; GC pause time is reported separately
/// from the runtime's counter.
/// </summary>
internal static class Sustained
{
    private const int Entities = 100_000;
    private const int Partitions = 4;
    private const int Cells = 10_000;
    private const int Trades = 200;
    private const int Actors = 1_000;
    private const double WarmupSeconds = 5;

    public static int Run(string[] args)
    {
        var seconds = 30.0;
        string? output = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--seconds")
            {
                seconds = double.Parse(args[i + 1], CultureInfo.InvariantCulture);
            }
            else if (args[i] == "--out")
            {
                output = args[i + 1];
            }
        }

        var report = new
        {
            build =
#if DEBUG
                "Debug",
#else
                "Release",
#endif
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            logicalProcessors = Environment.ProcessorCount,
            serverGc = GCSettings.IsServerGC,
            gcLatencyMode = GCSettings.LatencyMode.ToString(),
            workload = new { entities = Entities, partitions = Partitions, cells = Cells, tradesPerTick = Trades, actors = Actors },
            warmupSeconds = WarmupSeconds,
            runs = new[] { Measure(Observation.None, seconds), Measure(Observation.OneSubject, seconds), Measure(Observation.EveryEnergyChange, seconds) },
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, json);
        }

        return 0;
    }

    private static object Measure(Observation observation, double seconds)
    {
        var world = new SimulationWorld();
        var (store, ids) = Workload.Populate(world, Entities);
        var wounds = world.RegisterComponent<Wound>("wound");
        world.Setup(context =>
        {
            for (var i = 0; i < ids.Length; i += Workload.WoundedEvery)
            {
                context.Write(wounds).Add(ids[i], new Wound(1));
            }

            return 0;
        });
        var crops = world.RegisterStore("crops", new GridLayout(100, Cells / 100), 0);
        var market = new Market(world, Actors);

        using var batch = new ExecutionBatch();
        var parts = KeyRange.Partition(Entities, Partitions)
            .Select(range => (BatchNode)batch.Add(Workload.Metabolize(store, range), 0))
            .ToList();
        var query = batch.Add(
            Operation.Define<int, long>("wounded", AccessSet.Of(Access.Read(store), Access.Read(wounds)), (context, _) =>
            {
                var states = context.Read(store);
                var sum = 0L;
                foreach (var id in context.Read(wounds))
                {
                    sum += states.Get(id).Ticks;
                }

                return sum;
            }),
            0,
            [.. parts]);
        var grow = batch.Add(
            Operation.Define<int, int>("grow", AccessSet.Of(Access.Write(crops)), (context, _) =>
                context.Write(crops).Update(0, static (CellAddress _, ref int stage, int _) => stage++)),
            0);
        var trades = batch.Add(market.ManyScopes, Trades, query, grow);

        using var evidence = Workload.Observe(world, store, ids, observation);
        var ticks = 0;
        var observedRecords = 0L;
        var samples = new double[2_000_000];

        void Tick()
        {
            var result = world.Run(batch, ExecutionStamp.AtTick(ticks));
            result.ThrowIfFailed();
            Workload.Verify(trades.Result == Trades, "every trade committed");
            ticks++;
            if (evidence is not null)
            {
                observedRecords += evidence.Count;
                evidence.Clear();
            }
        }

        var warmup = Stopwatch.StartNew();
        while (warmup.Elapsed.TotalSeconds < WarmupSeconds)
        {
            Tick();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var warmupTicks = ticks;
        observedRecords = 0;
        var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var paused = GC.GetTotalPauseDuration();
        var measured = 0;
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalSeconds < seconds && measured < samples.Length)
        {
            var start = Stopwatch.GetTimestamp();
            Tick();
            samples[measured++] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var duration = elapsed.Elapsed.TotalSeconds;
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var pause = GC.GetTotalPauseDuration() - paused;
        var gen0 = GC.CollectionCount(0) - collections[0];
        var gen1 = GC.CollectionCount(1) - collections[1];
        var gen2 = GC.CollectionCount(2) - collections[2];

        // The work really happened: every tick reached the ends of the population, and trades conserve goods.
        Workload.Verify(Workload.TicksOf(world, store, ids[0]) == ticks, "first entity ticked");
        Workload.Verify(Workload.TicksOf(world, store, ids[^1]) == ticks, "last entity ticked");
        Workload.Verify(grow.Result == Cells, "crops grew");
        var apples = world.Setup(context =>
        {
            var purses = context.Read(market.Purses);
            var sum = 0L;
            foreach (var id in purses)
            {
                sum += purses.Get(id).Apples;
            }

            return sum;
        });
        Workload.Verify(apples == 1_000_000L * Actors, "apples are conserved");
        var expectedRecords = observation switch
        {
            Observation.None => 0L,
            Observation.OneSubject => measured,
            _ => (long)measured * Entities,
        };
        Workload.Verify(observedRecords == expectedRecords, "retention was exact");

        Array.Sort(samples, 0, measured);
        double Percentile(double p) => Math.Round(samples[Math.Max(0, (int)Math.Ceiling(p * measured) - 1)], 3);
        return new
        {
            observation = observation.ToString(),
            retention = "exact; counted and cleared after every tick",
            elapsedSeconds = Math.Round(duration, 3),
            warmupTicks,
            ticks = measured,
            ticksPerSecond = Math.Round(measured / duration, 1),
            batchMilliseconds = new { p50 = Percentile(0.50), p95 = Percentile(0.95), p99 = Percentile(0.99), max = Math.Round(samples[measured - 1], 3) },
            allocatedBytes = allocated,
            allocatedBytesPerTick = allocated / measured,
            allocatedMegabytesPerSecond = Math.Round(allocated / duration / 1_000_000, 3),
            gcCollections = new { gen0, gen1, gen2, note = "a higher generation collection is also counted in the lower ones" },
            gcPauseMilliseconds = Math.Round(pause.TotalMilliseconds, 3),
            gcPausePercentOfElapsed = Math.Round(pause.TotalSeconds / duration * 100, 3),
            observedRecords,
            managedHeapBytesAtEnd = GC.GetTotalMemory(forceFullCollection: false),
        };
    }
}
