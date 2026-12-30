using Engine.Simulation.Benchmarks;

namespace Engine.Gameplay.Tests;

/// <summary>
/// Warmed, unobserved lookup, composed commands, routine refusals and temporal synthesis with periodic drain
/// allocate nothing and keep their storage. The whole process is counted, so these run alone; the smallest of
/// several rounds discards unrelated background allocation.
/// </summary>
[NotInParallel]
public sealed class AllocationTests
{
    private const int Rounds = 6;
    private const int Steps = 200;

    [Test]
    public async Task WarmedCompositionAllocatesNothingAndKeepsItsStorage()
    {
        var workload = new CapabilityWorkload(200);
        var game = workload.Game;
        var synthesis = game.Synthesis;
        var depot = game.SpawnMachine(500, 500);
        var machine = game.SpawnMachine(500, 500);
        void Round()
        {
            for (var i = 0; i < Steps; i++)
            {
                workload.Step();
                var there = game.Clock.Execute(synthesis.Restocking, new Restock(depot, machine, 10, 1));
                var back = game.Clock.Execute(synthesis.Restocking, new Restock(machine, depot, 10, 1));
                var late = game.Clock.Execute(synthesis.Restocking, new Restock(depot, machine, 10, 5_000));
                if (!there.IsCommitted || !back.IsCommitted || late.Succeeded() ||
                    !game.Clock.Execute(synthesis.Estimate, machine).CanStart)
                {
                    throw new InvalidOperationException("The workload did not behave as described.");
                }
            }
        }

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

        await Assert.That(least).IsLessThan(Steps);
        await Assert.That(workload.Storage).IsEqualTo(storage);
        await Assert.That(workload.Completed - completed).IsEqualTo(Rounds * Steps * 2L);
    }
}
