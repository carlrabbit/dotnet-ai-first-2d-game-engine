using System.Diagnostics;
using System.Globalization;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Direct warmed measurement of <see cref="NeedWorkload"/>: a dormant window where only time passes, then an
/// active window of reads, estimates and composed mutations. Process wide allocation (workers included),
/// operation counts and retained storage. Elapsed time is diagnostic only.
/// </summary>
internal static class NeedTemporal
{
    private const int Population = 10_000;
    private const int Warmup = 200;
    private const int Steps = 1_000;

    /// <param name="args">Optionally <c>--window N</c> for longer comparison windows.</param>
    public static int Run(string[] args)
    {
        var window = args is ["--window", var n] ? int.Parse(n, CultureInfo.InvariantCulture) : Steps;
        var start = GC.GetTotalAllocatedBytes(precise: true);
        var workload = new NeedWorkload(Population);
        var setup = GC.GetTotalAllocatedBytes(precise: true) - start;
        var second = SimulationDuration.FromSeconds(1);

        for (var i = 0; i < Warmup; i++)
        {
            workload.Advance(second);
        }

        workload.VerifyUntouched();
        var dormantRetained = GC.GetTotalMemory(forceFullCollection: true);
        var dispatched = 0;
        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < window; i++)
        {
            dispatched += workload.Advance(second);
        }

        var dormantAllocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var dormantRetainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        workload.VerifyUntouched();
        var dormantStorage = workload.Storage;

        for (var i = 0; i < Warmup; i++)
        {
            workload.Step();
        }

        var members = workload.Members();
        var entities = workload.World.Clock.World.EntityCount;
        var storage = workload.Storage;
        var counts = (workload.Reads, workload.Estimates, workload.Commands);
        var retained = GC.GetTotalMemory(forceFullCollection: true);
        var watch = Stopwatch.StartNew();
        before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < window; i++)
        {
            workload.Step();
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        watch.Stop();
        var retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        var membersAfter = workload.Members();
        var entitiesAfter = workload.World.Clock.World.EntityCount;
        var storageAfter = workload.Storage;
        GC.KeepAlive(workload);

        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""
            population: {Population} characters with three needs
            setup allocated bytes: {setup}
            dormant: {window} advancements of 1 s after {Warmup} warm up; need-driven work dispatched: {dispatched}
            dormant allocated bytes: {dormantAllocated}
            dormant retained managed bytes before/after: {dormantRetained} / {dormantRetainedAfter}
            dormant queue: {dormantStorage}; all {3 * Population} readings equal to the closed forms
            active: {window} batches of {NeedWorkload.Batch} characters after {Warmup} warm up
            reads: {workload.Reads - counts.Reads}
            estimates: {workload.Estimates - counts.Estimates}
            committed commands: {workload.Commands - counts.Commands}
            active allocated bytes: {allocated}
            active retained managed bytes before/after: {retained} / {retainedAfter}
            entities before/after: {entities} / {entitiesAfter}
            members (hunger, exercise, social, held) before/after: {members} / {membersAfter}
            queue before/after: {storage} / {storageAfter}
            active elapsed (diagnostic): {watch.Elapsed.TotalSeconds:F1} s
            """));
        return dispatched == 0 && members == membersAfter && entities == entitiesAfter && storage == storageAfter &&
            dormantAllocated < window && allocated < window ? 0 : 1;
    }
}
