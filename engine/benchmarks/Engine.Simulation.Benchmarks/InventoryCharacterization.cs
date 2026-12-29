using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Direct warmed measurement of <see cref="InventoryWorkload"/>: process wide allocation, the records one
/// command changes (its work), live and reserved storage and retention, over pairs of populations that differ
/// in one dimension. Elapsed time is diagnostic only.
/// </summary>
internal static class InventoryCharacterization
{
    private const int Warmup = 500;
    private const int Calls = 5_000;
    private const int Rounds = 3;
    private const int MixedSteps = 2_000;
    private const int ObservedChurns = 1_000;
    private const int RetainedChurns = 100;

    private static readonly Shape[] Shapes =
    [
        new("base", 100, 1_000, 1, 0),
        new("definitions-10000", 10_000, 1_000, 1, 0),
        new("entries-10000", 100, 10_000, 1, 0),
        new("depth-8", 100, 1_000, 8, 0),
        new("depth-32", 100, 1_000, 32, 0),
        new("descendants-1000", 100, 1_000, 1, 1_000),
    ];

    public static int Run(string[] args)
    {
        var runs = Shapes.Select(Measure).ToArray();
        var report = new
        {
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            logicalProcessors = Environment.ProcessorCount,
            serverGc = GCSettings.IsServerGC,
            warmupSteps = Warmup,
            callsPerOperation = Calls,
            mixedOperationsPerRound = MixedSteps * (InventoryWorkload.StepOperations + InventoryWorkload.ConvertOperations),
            rounds = Rounds,
            gcCondition = "retained bytes are GC.GetTotalMemory after a forced full blocking collection",
            runs,
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (args is ["--out", var output])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, json);
        }

        return runs.All(r => r.holds) ? 0 : 1;
    }

    private static Result Measure(Shape shape)
    {
        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var workload = new InventoryWorkload(shape.definitions, shape.entries, shape.depth, shape.descendants);
        var setupAllocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        var populated = GC.GetTotalMemory(forceFullCollection: true) - heapBefore;

        var step = 0;
        for (var i = 0; i < Warmup; i++)
        {
            workload.Step(step++);
            workload.Convert();
        }

        var seed = 0;
        var operations = new[]
        {
            Time("stock lookup", 1, () => workload.Lookup(seed++)),
            Time("stock transfer", 2, workload.Transfer),
            Time("stock entry remove and add", 2, workload.Churn),
            Time("containment move", 2, workload.Carry),
            Time("capacity refusal", 1, workload.Refuse),
            Time("split, merge, materialize, aggregate", InventoryWorkload.ConvertOperations, workload.Convert),
        };

        var work = new Work(
            Records(workload, workload.Transfer) / 2,
            Records(workload, workload.Churn) / 2,
            Records(workload, workload.Carry) / 2,
            Records(workload, workload.Convert));

        // Sustained mixed window: the same live population round after round.
        var storage = workload.Storage();
        var carried = workload.Carried();
        var rounds = new Round[Rounds];
        for (var r = 0; r < Rounds; r++)
        {
            var collections = GC.CollectionCount(0);
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < MixedSteps; i++)
            {
                workload.Step(step++);
                workload.Convert();
            }

            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
            collections = GC.CollectionCount(0) - collections;
            rounds[r] = new Round(
                allocated, collections, GC.GetTotalMemory(forceFullCollection: true) - heapBefore, workload.Storage());
        }

        var stable = workload.Storage() == storage && workload.Carried() == carried;
        var (observed, evidence, evidenceBytes) = Observed(workload);
        GC.KeepAlive(workload);

        // The unobserved operations on existing entities are the ones that must not allocate per call.
        var quiet = operations.Take(5).All(o => o.allocatedBytes < Calls);
        return new Result(
            shape, setupAllocated, populated, storage, operations, work, rounds, observed, evidence, evidenceBytes,
            stable && quiet);
    }

    private static Operation Time(string name, int commands, Action call)
    {
        for (var i = 0; i < 200; i++)
        {
            call();
        }

        var watch = Stopwatch.StartNew();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Calls; i++)
        {
            call();
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        watch.Stop();
        return new Operation(
            name,
            (long)Calls * commands,
            allocated,
            Math.Round(watch.Elapsed.TotalMilliseconds * 1000 / ((long)Calls * commands), 3));
    }

    // Every changed record of one call: the work a command does, independent of timing.
    private static int Records(InventoryWorkload workload, Action call)
    {
        using var subscription = workload.Simulation.Subscribe(new MutationFilter());
        call();
        return subscription.Count;
    }

    private static (long Allocated, int Records, long Bytes) Observed(InventoryWorkload workload)
    {
        using var subscription = workload.Simulation.Subscribe(new MutationFilter());
        for (var i = 0; i < 200; i++)
        {
            workload.Churn();
            subscription.Clear();
        }

        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < ObservedChurns; i++)
        {
            workload.Churn();
            subscription.Clear();
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

        // Evidence that is not drained is retained by the subscription until it is.
        var heap = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < RetainedChurns; i++)
        {
            workload.Churn();
        }

        return (allocated, subscription.Count, GC.GetTotalMemory(forceFullCollection: true) - heap);
    }

    private sealed record Shape(string name, int definitions, int entries, int depth, int descendants);

    private sealed record Operation(string name, long commands, long allocatedBytes, double microsecondsPerCommandDiagnostic);

    private sealed record Work(
        int recordsPerTransfer, int recordsPerEntryRemoveAndAdd, int recordsPerMove, int recordsPerConversionRound);

    private sealed record Round(long allocatedBytes, int gen0Collections, long retainedBytes, InventoryStorage storage);

    private sealed record Result(
        Shape shape,
        long setupAllocatedBytes,
        long retainedBytesPopulated,
        InventoryStorage storageBefore,
        Operation[] operations,
        Work work,
        Round[] mixedRounds,
        long observedChurnAllocatedBytes,
        int retainedEvidenceRecords,
        long retainedEvidenceBytes,
        bool holds);
}
