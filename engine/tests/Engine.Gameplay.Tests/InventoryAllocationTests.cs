using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>
/// Warmed, unobserved lookup, transfer, balanced entry churn, containment moves and capacity refusals allocate
/// nothing and keep their storage. The whole process is counted, so these run alone; the smallest of several
/// rounds discards unrelated background allocation.
/// </summary>
[NotInParallel]
public sealed class InventoryAllocationTests
{
    private const int Rounds = 6;
    private const int Steps = 200;

    [Test]
    public async Task WarmedStockAndContainmentAllocateNothingAndKeepTheirStorage()
    {
        var workload = new InventoryWorkload(definitions: 100, entries: 200, depth: 4, descendants: 8);
        var step = 0;
        void Round()
        {
            for (var i = 0; i < Steps; i++)
            {
                workload.Step(step++);
            }
        }

        Round();
        Round();
        var storage = workload.Storage();
        var carried = workload.Carried();
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Steps);
        await Assert.That(workload.Storage()).IsEqualTo(storage);
        await Assert.That(workload.Carried()).IsEqualTo(carried);
    }

    [Test]
    public async Task RepeatedConversionsKeepTheLivePopulationAndCapacity()
    {
        var workload = new InventoryWorkload(definitions: 16, entries: 32);
        for (var i = 0; i < Steps; i++)
        {
            workload.Convert();
        }

        var storage = workload.Storage();
        var carried = workload.Carried();
        for (var i = 0; i < Rounds * Steps; i++)
        {
            workload.Convert();
        }

        await Assert.That(workload.Storage()).IsEqualTo(storage);
        await Assert.That(workload.Carried()).IsEqualTo(carried);
    }
}
