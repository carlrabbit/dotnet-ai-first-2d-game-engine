using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>Warmed claim queries, compound admissions and reductions, and acquire with release allocate nothing.</summary>
[NotInParallel]
public sealed class ClaimAllocationTests
{
    [Test]
    [Arguments(1, 1)]
    [Arguments(100, 16)]
    public async Task Warmed_claim_work_allocates_nothing(int fanIn, int pools)
    {
        var workload = new ClaimWorkload(fanIn, pools);
        var step = 0;
        void Round()
        {
            for (var i = 0; i < 200; i++)
            {
                workload.Claimed();
                workload.Replace(1 + (++step & 1));
                workload.Churn();
            }
        }

        Round();
        Round();
        var least = long.MaxValue;
        for (var round = 0; round < 6; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsEqualTo(0);
    }
}
