using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>
/// Warmed, unobserved activity starts, steps, wakeups, forks, notifications, cancellations and cleanup
/// allocate nothing and keep their queue storage. The whole process is counted, so these run alone; the
/// smallest of several rounds discards unrelated background allocation.
/// </summary>
[NotInParallel]
public sealed class ActivityAllocationTests
{
    private const int Rounds = 6;

    [Test]
    public async Task WarmedActivityProgressionAllocatesNothing()
    {
        var workload = new ActivityWorkload(400, 200);
        void Round()
        {
            for (var i = 0; i < ActivityWorkload.Buckets; i++)
            {
                workload.Step();
            }
        }

        Round();
        Round();
        Round();
        var storage = workload.Storage;
        var completed = workload.Completed;
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(ActivityWorkload.Buckets);
        await Assert.That(workload.Storage).IsEqualTo(storage);
        // Each step restarts two builder pairs and two farmers, and one pair and one farmer were cancelled,
        // so one pair and one farmer completed.
        await Assert.That(workload.Completed - completed).IsEqualTo(Rounds * ActivityWorkload.Buckets * 3L);
    }
}
