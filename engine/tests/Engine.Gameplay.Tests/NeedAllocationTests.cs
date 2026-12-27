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
    public async Task WarmedMembershipRebasingAndRefusedResultsAllocateNothing()
    {
        var world = new NeedsWorld();
        var brokenWorld = new SimulationWorld();
        var clock = brokenWorld.Coordinate();
        var broken = new Need<double, int, int>(brokenWorld, new NeedTests.BrokenNeed());
        var refusing = clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(broken.Store).Add(id, 0.25);
            return id;
        });
        var subject = world.SpawnCharacter(hunger: null);
        // A baseline in the past, so that every rebase writes.
        var state = new HungerState(world.Appetites.IdOf("steady"), 5, 1, default);
        world.Advance(100);
        var unexpected = 0;
        void Round()
        {
            for (var i = 0; i < Steps; i++)
            {
                unexpected += world.Clock.Execute(world.Hunger.Attach, new NeedAttachment<HungerState>(subject, state)).IsCommitted ? 0 : 1;
                unexpected += world.Clock.Execute(world.Hunger.Rebase, subject).IsCommitted ? 0 : 1;
                unexpected += world.Clock.Execute(world.Hunger.Detach, subject).IsCommitted ? 0 : 1;
                unexpected += clock.Execute(broken.Satisfy, new NeedSatisfaction<int>(refusing, 1)).Reason == NeedRejection.Result ? 0 : 1;
                unexpected += clock.Execute(broken.Change, new NeedChange<int>(refusing, 2)).Reason == NeedRejection.Result ? 0 : 1;
            }
        }

        Round();
        Round();
        var least = long.MaxValue;
        for (var round = 0; round < Rounds; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Steps);
        await Assert.That(unexpected).IsEqualTo(0);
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
