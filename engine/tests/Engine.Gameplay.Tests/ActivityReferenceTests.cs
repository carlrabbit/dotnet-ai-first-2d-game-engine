using Engine.Gameplay.Activities;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

public sealed class ActivityReferenceTests
{
    private static SimulationDuration Ms(long milliseconds) => SimulationDuration.FromMilliseconds(milliseconds);

    private static CommitResult Build(ActivityWorld world, EntityId worker, EntityId site) => world.Clock.Execute(
        world.Build.Start, new ActivityStart<BarricadeJob>(worker, new BarricadeJob(site, Seconds(1), false)));

    private static (EntityId Machine, EntityId Depot, EntityId Farmer) Farm(ActivityWorld world, long capacity = 1_000) =>
        (world.SpawnMachine(capacity, 0, capacity), world.SpawnDepot(100), world.SpawnFarmer());

    private static CommitResult Fertilize(ActivityWorld world, EntityId farmer, EntityId machine, EntityId depot) => world.Clock.Execute(
        world.Fertilize.Start,
        new ActivityStart<FertilizeJob>(farmer, new FertilizeJob(machine, depot, 10, 7, Seconds(1), default, SynthesisOutcome.None)));

    private static ActivityStatus Status(ActivityWorld world, EntityId actor) => world.Clock.Execute(world.Runtime.Status, actor);

    private static (long Material, long Product) Stock(ActivityWorld world, EntityId id) => world.Clock.Setup(context => (
        context.Read(world.Synthesis.Material).Get(id).Amount,
        context.Read(world.Synthesis.Product).TryGet(id, out var product) ? product.Amount : 0));

    private static Synthesizer Machine(ActivityWorld world, EntityId id) =>
        world.Clock.Setup(context => context.Read(world.Synthesis.Synthesizers).Get(id));

    private static bool HasReceipt(ActivityWorld world, EntityId machine) =>
        world.Clock.Setup(context => context.Read(world.Receipts.Store).Has(machine));

    [Test]
    public async Task BarricadeProgressSurvivesInterruptionAndPositionsAreClaimed()
    {
        var world = new ActivityWorld();
        var clock = world.Clock;
        var site = world.SpawnSite(10);
        var (first, second, third) = (world.SpawnWorker(), world.SpawnWorker(), world.SpawnWorker());
        BarricadeSite Site() => clock.Setup(context => context.Read(world.Barricades.Sites).Get(site));
        Build(world, first, site);
        Build(world, second, site);
        Build(world, third, site);
        clock.AdvanceBy(Ms(2_500));
        var crowded = (Status(world, third), clock.Execute(world.Runtime.Inspect, third)!.Reason, Site().Progress);

        clock.Execute(world.Runtime.Suspend, second);
        clock.AdvanceBy(Seconds(2));
        // The suspended builder keeps its position.
        Build(world, third, site);
        clock.AdvanceBy(Ms(0));
        var retained = (Status(world, third), Site().Second == second, Site().Progress);
        clock.Execute(world.Runtime.Cancel, second);
        clock.AdvanceBy(Ms(0));
        var released = (Status(world, second), Site().Second.IsNone, Site().Progress);
        Build(world, third, site);
        clock.AdvanceBy(Seconds(10));
        var built = Site();

        await Assert.That(crowded).IsEqualTo((ActivityStatus.Failed, ConstructionRejection.NoPosition, 4));
        await Assert.That(retained).IsEqualTo((ActivityStatus.Failed, true, 6));
        await Assert.That(released).IsEqualTo((ActivityStatus.Cancelled, true, 6));
        await Assert.That((built.Progress, built.First.IsNone, built.Second.IsNone)).IsEqualTo((10, true, true));
        await Assert.That((Status(world, first), Status(world, third))).IsEqualTo((ActivityStatus.Completed, ActivityStatus.Completed));
    }

    [Test]
    public async Task FertilizingWaitsForItsOwnRunAndPreparesMeanwhile()
    {
        var world = new ActivityWorld();
        var clock = world.Clock;
        var (machine, depot, farmer) = Farm(world);
        var rival = world.SpawnFarmer();
        Fertilize(world, farmer, machine, depot);
        Fertilize(world, rival, machine, depot);
        clock.AdvanceBy(Ms(1_500));
        var refused = clock.Execute(world.Runtime.Inspect, rival)!;
        clock.AdvanceBy(Ms(1_000));
        var prepared = (Stock(world, farmer), clock.Execute(world.Runtime.Inspect, farmer)!.Branches.Select(b => b.Phase).ToArray());
        clock.AdvanceBy(Ms(1_500) - SimulationDuration.FromMicroseconds(1));
        var running = Status(world, farmer);
        // The notification wakes it in the instant of completion, not at the fallback.
        clock.AdvanceBy(SimulationDuration.FromMicroseconds(1));

        await Assert.That((refused.Status, refused.Reason)).IsEqualTo((ActivityStatus.Failed, FertilizingRejection.Watched));
        await Assert.That(prepared.Item1).IsEqualTo((7L, 0L));
        await Assert.That(prepared.Item2.SequenceEqual([BranchPhase.Joining, BranchPhase.Condition, BranchPhase.Done])).IsTrue();
        await Assert.That((running, Status(world, farmer))).IsEqualTo((ActivityStatus.Running, ActivityStatus.Completed));
        await Assert.That((Stock(world, farmer), Stock(world, machine), HasReceipt(world, machine))).IsEqualTo(((7L, 5L), (10L, 0L), false));
        await Assert.That((Machine(world, machine).Completed, Stock(world, depot).Material)).IsEqualTo((1L, 73L));
    }

    [Test]
    public async Task CancellingTheCharacterLeavesTheMachineRunningAndACancelledRunFailsTheActivity()
    {
        var world = new ActivityWorld();
        var clock = world.Clock;
        var (machine, depot, farmer) = Farm(world);
        var (other, otherDepot, otherFarmer) = Farm(world);
        Fertilize(world, farmer, machine, depot);
        Fertilize(world, otherFarmer, other, otherDepot);
        clock.AdvanceBy(Ms(1_500));

        clock.Execute(world.Runtime.Cancel, farmer);
        clock.Execute(world.Synthesis.Cancel, other);
        clock.AdvanceBy(Ms(0));
        var interrupted = (Status(world, farmer), Machine(world, machine).IsBusy, HasReceipt(world, machine));
        var failed = clock.Execute(world.Runtime.Inspect, otherFarmer)!;
        clock.AdvanceBy(Seconds(10));

        await Assert.That(interrupted).IsEqualTo((ActivityStatus.Cancelled, true, false));
        await Assert.That((Machine(world, machine).Last, Stock(world, machine).Product, Stock(world, farmer)))
            .IsEqualTo((SynthesisOutcome.Completed, 5L, (0L, 0L)));
        await Assert.That((failed.Status, failed.Reason, failed.Obligations.Length)).IsEqualTo((ActivityStatus.Failed, FertilizingRejection.NotProduced, 0));
        // The unfinished sibling was cancelled with it.
        await Assert.That((Stock(world, otherFarmer), HasReceipt(world, other))).IsEqualTo(((0L, 0L), false));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ALaterRunOfTheMachineIsNotMistakenForTheIntendedOne(bool intendedIsBlocked)
    {
        var world = new ActivityWorld();
        var clock = world.Clock;
        var (machine, depot, farmer) = Farm(world, capacity: 100);
        var fertilizer = world.Resources.IdOf("fertilizer");
        Fertilize(world, farmer, machine, depot);
        clock.AdvanceBy(Ms(1_500));
        clock.Execute(world.Runtime.Suspend, farmer);
        if (intendedIsBlocked)
        {
            clock.Execute(world.Synthesis.ProduceProduct, new QuantityChange(machine, fertilizer, 98));
        }

        clock.AdvanceBy(Seconds(5));
        var intended = Machine(world, machine).Last;
        // Somebody else uses the machine again, with the opposite result.
        clock.Execute(world.Synthesis.TransferMaterial, new QuantityTransfer(depot, machine, 10));
        if (intendedIsBlocked)
        {
            var sink = world.SpawnFarmer();
            clock.Execute(world.Farm.TransferProduct, new QuantityTransfer(machine, sink, 98));
        }

        var started = clock.Execute(world.Synthesis.Start, machine);
        if (!intendedIsBlocked)
        {
            // The output fills while the later run is under way.
            clock.Execute(world.Synthesis.ProduceProduct, new QuantityChange(machine, fertilizer, 93));
        }

        clock.AdvanceBy(Seconds(5));
        var later = Machine(world, machine).Last;
        clock.Execute(world.Runtime.Resume, farmer);
        clock.AdvanceBy(Seconds(5));

        await Assert.That(started.IsCommitted).IsTrue();
        await Assert.That((intended, later)).IsEqualTo(intendedIsBlocked
            ? (SynthesisOutcome.OutputBlocked, SynthesisOutcome.Completed)
            : (SynthesisOutcome.Completed, SynthesisOutcome.OutputBlocked));
        await Assert.That(Status(world, farmer)).IsEqualTo(intendedIsBlocked ? ActivityStatus.Failed : ActivityStatus.Completed);
        await Assert.That(Stock(world, farmer).Product).IsEqualTo(intendedIsBlocked ? 0L : 5L);
    }

    [Test]
    public async Task GraphsAreDescribedDeterministicallyAndInspectionNamesTheirNodes()
    {
        var world = new ActivityWorld();
        var json = world.Runtime.Describe().ToJson();
        var described = world.Runtime.Describe().Activities.Single(a => a.Name == "farm.fertilize");
        var (machine, depot, farmer) = Farm(world);
        Fertilize(world, farmer, machine, depot);
        world.Clock.AdvanceBy(Ms(1_500));
        var inspected = world.Clock.Execute(world.Runtime.Inspect, farmer)!;
        var ids = described.Nodes.Select(n => n.Id).ToArray();
        var waiting = described.Nodes.Single(n => n.Id == inspected.Branches[1].Node);
        var job = (FertilizeJob)inspected.Bindings.Single(b => b.Store.Contains("FertilizeJob", StringComparison.Ordinal)).Value;

        await Assert.That(new ActivityWorld().Runtime.Describe().ToJson()).IsEqualTo(json);
        await Assert.That(ids.Distinct().Count()).IsEqualTo(ids.Length);
        await Assert.That(described.Nodes.All(n => (n.Next is null || ids.Contains(n.Next)) && n.Branches.All(ids.Contains))).IsTrue();
        await Assert.That((waiting.Kind, waiting.Cue, waiting.FallbackMicroseconds)).IsEqualTo(("wait-for", "synthesis.finished", Fertilizing.Fallback.Microseconds));
        await Assert.That(string.Join(' ', waiting.Operations.Select(o => o.Name))).IsEqualTo("synthesis.finished synthesis.watch synthesis.unwatch");
        await Assert.That((job.Machine, job.Process == Machine(world, machine).Pending)).IsEqualTo((machine, true));
        await Assert.That((inspected.Obligations.Single().Release, inspected.Obligations.Single().Arguments))
            .IsEqualTo(("synthesis.forget", (object)new OwnedMachine(machine, farmer)));
        await Assert.That(inspected.Branches[2].Cue).IsEqualTo("material.picked-up");
        await Assert.That(inspected.Branches[2].Due).IsEqualTo(SimulationInstant.Zero + Seconds(2));
    }
}
