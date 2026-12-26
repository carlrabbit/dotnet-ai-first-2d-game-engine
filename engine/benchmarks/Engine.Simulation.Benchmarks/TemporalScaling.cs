using System.Text.Json;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Allocation and retention against the pending population: the mixed shape of <see cref="TemporalSustained"/>
/// for a fixed number of advancements at 1,000, 10,000 and 100,000 pending requests. Counts the whole process
/// and takes no timings.
/// </summary>
internal static class TemporalScaling
{
    private const int PerMillisecond = 10;
    private const int Entities = 10_000;
    private const int Warmup = 2_000;
    private const int Advancements = 5_000;

    public static int Run(string[] args)
    {
        var runs = new List<object>();
        foreach (var pending in new[] { 1_000, 10_000, 100_000 })
        {
            foreach (var mode in new[] { ExecutionMode.Serial, ExecutionMode.Parallel })
            {
                runs.Add(Measure(pending, mode));
            }
        }

        var report = new { warmupAdvancements = Warmup, entities = Entities, jobsPlacedPerMillisecond = PerMillisecond, runs };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (args is ["--out", var output])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, json);
        }

        return 0;
    }

    private static object Measure(int pending, ExecutionMode mode)
    {
        var workload = new TemporalWorkload(pending, PerMillisecond, Entities, periodic: true, churn: true);

        void Step()
        {
            workload.Churn();
            workload.Step(mode);
        }

        for (var i = 0; i < Warmup; i++)
        {
            Step();
        }

        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var storageBefore = workload.Clock.Storage(workload.Jobs!);
        var (jobs, ticks) = (workload.JobsRun, workload.TicksRun);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Advancements; i++)
        {
            Step();
        }

        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var heapAfter = GC.GetTotalMemory(forceFullCollection: true);
        var storageAfter = workload.Clock.Storage(workload.Jobs!);
        Workload.Verify(storageAfter.Pending == pending, "the population is steady");
        Workload.Verify(workload.TicksRun - ticks == 4L * Advancements, "every periodic partition ran every millisecond");
        GC.KeepAlive(workload);
        return new
        {
            pending,
            mode = mode.ToString(),
            advancements = Advancements,
            requestsExecuted = workload.JobsRun - jobs,
            periodicExecutions = workload.TicksRun - ticks,
            changeScopes = Advancements,
            allocatedBytes = allocated,
            retainedManagedBytes = new { afterWarmup = heapBefore, atEnd = heapAfter },
            queue = new { afterWarmup = storageBefore, atEnd = storageAfter },
        };
    }
}
