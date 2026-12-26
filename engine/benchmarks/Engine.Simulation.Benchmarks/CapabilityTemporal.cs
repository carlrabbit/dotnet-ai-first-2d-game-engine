using System.Diagnostics;
using System.Globalization;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Direct warmed measurement of <see cref="CapabilityWorkload"/>: process wide allocation (workers included),
/// operation counts and retained storage. Elapsed time is diagnostic only.
/// </summary>
internal static class CapabilityTemporal
{
    private const int Population = 10_000;
    private const int Warmup = 400;
    private const int Steps = 5_000;

    public static int Run()
    {
        var start = GC.GetTotalAllocatedBytes(precise: true);
        var workload = new CapabilityWorkload(Population);
        var setup = GC.GetTotalAllocatedBytes(precise: true) - start;
        for (var i = 0; i < Warmup; i++)
        {
            workload.Step();
        }

        var retainedBefore = GC.GetTotalMemory(forceFullCollection: true);
        var storageBefore = workload.Storage;
        var counts = (workload.Completed, workload.Started, workload.Cancelled, workload.Refused);
        var clockBefore = workload.Game.Clock.Now;
        var watch = Stopwatch.StartNew();
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Steps; i++)
        {
            workload.Step();
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        watch.Stop();
        var simulated = workload.Game.Clock.Now - clockBefore;
        var retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        var storageAfter = workload.Storage;
        GC.KeepAlive(workload);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            population: {Population} synthesizers, {Population} characters holding lit torches
            advancements: {Steps} after {Warmup} warm up, {simulated.Microseconds / 1_000_000} simulated seconds
            completions: {workload.Completed - counts.Completed}
            starts: {workload.Started - counts.Started}
            cancels: {workload.Cancelled - counts.Cancelled}
            busy refusals: {workload.Refused - counts.Refused}
            drain occurrences: {simulated.Microseconds / 1_000_000} over {Population} held lights
            setup allocated bytes: {setup}
            measured allocated bytes: {allocated}
            retained managed bytes before/after: {retainedBefore} / {retainedAfter}
            completion queue before: {storageBefore}
            completion queue after: {storageAfter}
            elapsed (diagnostic): {watch.Elapsed.TotalSeconds:F1} s
            """));
        return storageBefore == storageAfter && allocated < Steps ? 0 : 1;
    }
}
