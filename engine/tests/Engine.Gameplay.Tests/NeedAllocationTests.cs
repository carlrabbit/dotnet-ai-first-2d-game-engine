using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>
/// Dormant needs cost nothing but the clock, and warmed reads, estimates and composed mutations allocate
/// nothing and keep their population. The whole process is counted, so these run alone; the smallest of
/// several rounds discards unrelated background allocation.
/// </summary>
[NotInParallel]
public sealed class NeedAllocationTests
{
    private const int Rounds = 6;
    private const int Steps = 20;

    [Test]
    public async Task DormantNeedsDoNoWorkAndRecordNoMutation()
    {
        var workload = new NeedWorkload(200);
        using var evidence = workload.World.Clock.World.Subscribe(new MutationFilter { Outcomes = true });

        var dispatched = workload.Advance(SimulationDuration.FromSeconds(10_000));
        workload.VerifyUntouched();

        await Assert.That((dispatched, workload.Storage.Pending)).IsEqualTo((0, 0));
        await Assert.That(evidence.Drain()).IsEmpty();
    }

    [Test]
    public async Task WarmedNeedOperationsAllocateNothingAndKeepTheirPopulation()
    {
        var workload = new NeedWorkload(200);
        void Round()
        {
            for (var i = 0; i < Steps; i++)
            {
                workload.Step();
            }
        }

        Round();
        Round();
        var members = workload.Members();
        var commands = workload.Commands;
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Steps);
        await Assert.That(workload.Members()).IsEqualTo(members);
        await Assert.That(members).IsEqualTo((200, 200, 200, 0));
        await Assert.That(workload.Commands - commands).IsEqualTo(Rounds * Steps * 352L);
    }
}
