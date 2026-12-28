using Engine.Simulation;
using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>
/// The warmed composition allocates nothing per occurrence and keeps its records and capacities. The whole
/// process is counted, so these run alone; the smallest of several rounds discards unrelated background
/// allocation.
/// </summary>
[NotInParallel]
public sealed class PerceptionAllocationTests
{
    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task WarmedSensingAndAcquisitionAllocateNothingAndKeepTheirSizes(ExecutionMode mode)
    {
        var workload = new PerceptionWorkload(mode);
        var before = workload.Retention();
        var detected = workload.World.SurvivorScratch.Sum(s => s.Detected);
        var least = long.MaxValue;
        for (var round = 0; round < 5; round++)
        {
            var start = GC.GetTotalAllocatedBytes(precise: true);
            workload.Run(PerceptionWorkload.Period);
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - start);
        }

        // One period is over two hundred operations: less than one byte each.
        await Assert.That(least).IsLessThan(200);
        await Assert.That(workload.Retention()).IsEqualTo(before);
        await Assert.That(workload.World.SurvivorScratch.Sum(s => s.Detected) - detected).IsGreaterThan(1000);
    }
}
