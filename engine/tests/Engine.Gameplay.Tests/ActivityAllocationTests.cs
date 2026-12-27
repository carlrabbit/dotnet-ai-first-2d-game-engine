using Engine.Gameplay.Activities;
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

    /// <summary>The workload's waits have a fallback; this is the path of a wait woken by notification only.</summary>
    [Test]
    public async Task WarmedNotificationOnlyReevaluationAllocatesNothing()
    {
        const int Wakes = 100;
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.gate", b => b.WaitFor(l.GateOpen())));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();
        var waiter = lab.State(gate).Listener;
        var dispatched = 0;
        void Round()
        {
            for (var i = 0; i < Wakes; i++)
            {
                lab.Clock.Execute(lab.Nudge, waiter);
                dispatched += lab.Run().Dispatched;
            }
        }

        Round();
        Round();
        var storage = lab.Group.Storage;
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Wakes);
        await Assert.That(dispatched).IsEqualTo((Rounds + 2) * Wakes);
        await Assert.That(lab.Group.Storage).IsEqualTo(storage);
    }
}
