using System.Diagnostics;
using System.Globalization;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Direct warmed measurement of <see cref="ActivityWorkload"/>: process wide allocation (workers included),
/// operation counts and retained storage. Elapsed time is diagnostic only.
/// </summary>
internal static class ActivityTemporal
{
    private const int Builders = 5_000;
    private const int Farmers = 5_000;
    private const int Warmup = 400;
    private const int Steps = 1_000;

    public static int Run()
    {
        var start = GC.GetTotalAllocatedBytes(precise: true);
        var workload = new ActivityWorkload(Builders, Farmers);
        var setup = GC.GetTotalAllocatedBytes(precise: true) - start;
        for (var i = 0; i < Warmup; i++)
        {
            workload.Step();
        }

        var retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        var storageBefore = workload.Storage;
        var counts = (workload.Started, workload.Completed, workload.Cancelled, workload.Dispatched, workload.Stale);
        var watch = Stopwatch.StartNew();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Steps; i++)
        {
            workload.Step();
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        watch.Stop();
        var retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        var storageAfter = workload.Storage;
        GC.KeepAlive(workload);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            population: {Builders} builders on {Builders / 2} sites, {Farmers} farmers with a machine each
            advancements: {Steps} of 40 ms after {Warmup} warm up
            activities started: {workload.Started - counts.Started}
            completed: {workload.Completed - counts.Completed}
            cancelled: {workload.Cancelled - counts.Cancelled}
            scheduled work dispatched: {workload.Dispatched - counts.Dispatched}
            refused or stale dispatches: {workload.Stale - counts.Stale}
            setup allocated bytes: {setup}
            measured allocated bytes: {allocated}
            retained managed bytes before/after: {retainedBefore} / {retainedAfter}
            queues before (construction, synthesis, completions): {storageBefore}
            queues after  (construction, synthesis, completions): {storageAfter}
            elapsed (diagnostic): {watch.Elapsed.TotalSeconds:F1} s
            """));
        return allocated < Steps ? 0 : 1;
    }
}
