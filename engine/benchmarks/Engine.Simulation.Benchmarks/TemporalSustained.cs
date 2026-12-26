using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Repeated advancement of the mixed population for a fixed duration: per millisecond of semantic time four
/// periodic partitions over 10,000 entities, about nine due jobs that each commit and schedule a successor
/// (ten are placed per millisecond; the changes move some further out), and one atomic reschedule, cancel and
/// replacement, with 10,000 jobs pending throughout.
/// </summary>
internal static class TemporalSustained
{
    private const int Pending = 10_000;
    private const int PerMillisecond = 10;
    private const int Entities = 10_000;
    private const double WarmupSeconds = 5;

    public static int Run(string[] args)
    {
        var seconds = 60.0;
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
            workload = new { pending = Pending, jobsPlacedPerMillisecond = PerMillisecond, periodicPartitions = 4, entities = Entities, changeScopesPerAdvancement = 1 },
            warmupSeconds = WarmupSeconds,
            runs = new[] { Measure(ExecutionMode.Serial, seconds), Measure(ExecutionMode.Parallel, seconds) },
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

    private static object Measure(ExecutionMode mode, double seconds)
    {
        var workload = new TemporalWorkload(Pending, PerMillisecond, Entities, periodic: true, churn: true);
        var samples = new double[4_000_000];
        var advancements = 0L;

        void Step()
        {
            workload.Churn();
            workload.Step(mode);
            advancements++;
        }

        var warmup = Stopwatch.StartNew();
        while (warmup.Elapsed.TotalSeconds < WarmupSeconds)
        {
            Step();
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var storageBefore = workload.Clock.Storage(workload.Jobs!);
        var (jobs, ticks, warmupAdvancements) = (workload.JobsRun, workload.TicksRun, advancements);
        var collections = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        var paused = GC.GetTotalPauseDuration();
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var measured = 0;
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalSeconds < seconds && measured < samples.Length)
        {
            var start = Stopwatch.GetTimestamp();
            Step();
            samples[measured++] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
        }

        var duration = elapsed.Elapsed.TotalSeconds;
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var pause = GC.GetTotalPauseDuration() - paused;
        var gen0 = GC.CollectionCount(0) - collections[0];
        var gen1 = GC.CollectionCount(1) - collections[1];
        var gen2 = GC.CollectionCount(2) - collections[2];
        jobs = workload.JobsRun - jobs;
        ticks = workload.TicksRun - ticks;
        var heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        var storageAfter = workload.Clock.Storage(workload.Jobs!);
        Workload.Verify(storageAfter.Pending == Pending, "the population is steady");
        Workload.Verify(ticks == 4L * measured, "every periodic partition ran every millisecond");
        Workload.Verify(workload.Clock.Now.Ticks == advancements * 1_000, "one millisecond per advancement");

        Array.Sort(samples, 0, measured);
        double Percentile(double p) => Math.Round(samples[Math.Max(0, (int)Math.Ceiling(p * measured) - 1)], 1);
        return new
        {
            mode = mode.ToString(),
            elapsedSeconds = Math.Round(duration, 3),
            warmupAdvancements,
            advancements = measured,
            requestsExecuted = jobs,
            periodicExecutions = ticks,
            advancementMicroseconds = new { p50 = Percentile(0.50), p95 = Percentile(0.95), p99 = Percentile(0.99), max = Math.Round(samples[measured - 1], 1) },
            allocatedBytes = allocated,
            allocatedBytesPerAdvancement = Math.Round((double)allocated / measured, 4),
            allocatedBytesPerRequest = Math.Round((double)allocated / jobs, 4),
            gcCollections = new { gen0, gen1, gen2 },
            gcPauseMilliseconds = Math.Round(pause.TotalMilliseconds, 3),
            retainedManagedBytes = new { afterWarmup = heapBefore, atEnd = heapAfter },
            queue = new { afterWarmup = storageBefore, atEnd = storageAfter },
        };
    }
}
