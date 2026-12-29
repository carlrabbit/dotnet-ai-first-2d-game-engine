using Engine.Gameplay.Items;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

/// <summary>The Farm-Punk production reference over the inventory.</summary>
public sealed class FarmHomesteadTests
{
    private static (GoodsWorld World, FarmHomestead Farm) Compose()
    {
        var world = new GoodsWorld();
        return (world, new FarmHomestead(world));
    }

    private static EntityId Machine(GoodsWorld world, FarmHomestead farm, string recipe, long material, long limit = 10_000)
    {
        var created = world.Clock.Execute(farm.SpawnMachine, (farm.Synthesis.Recipes.IdOf(recipe), 100, material, limit));
        return created.Result.IsCommitted ? created.Id : throw new InvalidOperationException(created.Result.Reason);
    }

    [Test]
    public async Task TheSelectedRecipeInitializesItsReservoirsAndTheirMass()
    {
        var (world, farm) = Compose();
        var feed = Machine(world, farm, "feed", 50);
        var reservoirs = world.Probe(c => (c.Read(farm.Synthesis.Material).Get(feed).Resource, c.Read(farm.Synthesis.Product).Get(feed).Resource));
        var initial = world.Carried(feed);
        var tooHeavy = world.Clock.Execute(farm.SpawnMachine, (farm.Synthesis.Recipes.IdOf("feed"), 100, 50, 49));

        world.Run(farm.Synthesis.Start, feed);
        world.Clock.AdvanceBy(Seconds(2));

        await Assert.That(reservoirs).IsEqualTo((world.Resources.IdOf("grain"), world.Resources.IdOf("feed")));
        await Assert.That((initial, tooHeavy.Result.Reason, tooHeavy.Id.IsNone)).IsEqualTo((50L, MassRejection.Capacity, true));
        // 20 grams of grain went in and 8 grams of feed came out; charge weighs nothing.
        await Assert.That((world.Carried(feed), farm.Synthesis.Recipes.Count)).IsEqualTo((38L, 2));
        await Assert.That(world.Recount([feed], farm.Synthesis.Material, farm.Synthesis.Product)).IsEmpty();
    }

    [Test]
    public async Task AnOutputOverTheCarryLimitIsATerminalOutcome()
    {
        var (world, farm) = Compose();
        var synthesis = farm.Synthesis;
        var machine = Machine(world, farm, "fertilizer", 10, limit: 10);
        world.Run(synthesis.Start, machine);
        // The holder fills up while the run is under way.
        world.Fill(machine, "nail", 2);

        var run = world.Clock.AdvanceBy(Seconds(3));
        var state = world.Probe(c => c.Read(synthesis.Synthesizers).Get(machine));
        var cancel = world.Run(synthesis.Cancel, machine).Reason;

        await Assert.That((run.Rejected, state.IsBusy, state.Last, state.Completed)).IsEqualTo((0, false, SynthesisOutcome.OutputBlocked, 0L));
        await Assert.That((cancel, world.Carried(machine))).IsEqualTo((SynthesisRejection.Idle, 10L));
    }

    [Test]
    public async Task CancellationKeepsSpentInputsAndTheTotals()
    {
        var (world, farm) = Compose();
        var machine = Machine(world, farm, "fertilizer", 30);
        world.Run(farm.Synthesis.Start, machine);
        var cancel = world.Run(farm.Synthesis.Cancel, machine);
        world.Clock.AdvanceBy(Seconds(10));

        await Assert.That((cancel.IsCommitted, world.Carried(machine))).IsEqualTo((true, 20L));
        await Assert.That(world.Recount([machine], farm.Synthesis.Material, farm.Synthesis.Product)).IsEmpty();
    }

    [Test]
    public async Task CollectorsActOnSharedKnowledgeButTheDepotDecides()
    {
        var (world, farm) = Compose();
        var goods = world.Goods;
        var sack = world.Id("fertilizer-sack");
        var depot = Machine(world, farm, "fertilizer", 30);
        var settlement = world.SpawnPerson(0, 0);
        var scout = world.SpawnPerson(0, 0);
        var ann = world.SpawnPerson(0, 0);
        var bo = world.SpawnPerson(0, 0);
        var stranger = world.SpawnPerson(0, 0);
        world.Probe(c =>
        {
            foreach (var member in new[] { scout, ann, bo })
            {
                c.Write(farm.Members).Add(member, settlement, new(0));
            }

            return true;
        });
        world.Run(farm.Synthesis.Start, depot);
        world.Clock.AdvanceBy(Seconds(3));
        var packed = world.Run(farm.Pack, (depot, 1, default));
        var short_ = world.Run(farm.Pack, (depot, 1, default)).Reason;

        var unknown = world.Clock.Execute(farm.KnownSacks, new(ann, depot));
        var outsider = world.Run(farm.Report, new(stranger, settlement, depot)).Reason;
        world.Run(farm.Report, new(scout, settlement, depot));
        var known = new[] { ann, bo, stranger }.Select(who => world.Clock.Execute(farm.KnownSacks, new(who, depot))).ToArray();

        // Both act on the same report; only what is really there moves, and only once.
        var takes = new long?[2];
        Parallel.For(0, 2, i =>
        {
            var who = i == 0 ? ann : bo;
            var seen = world.Clock.Execute(farm.KnownSacks, new(who, depot))!.Value;
            takes[i] = world.Run(goods.Transfer, new(depot, who, sack, seen, who)).IsCommitted ? seen : 0;
        });
        var stale = world.Clock.Execute(farm.KnownSacks, new(ann, depot));
        var again = world.Run(goods.Transfer, new(depot, ann, sack, 1, ann)).Reason;

        await Assert.That((packed.IsCommitted, short_)).IsEqualTo((true, QuantityRejection.Insufficient));
        await Assert.That((unknown, outsider)).IsEqualTo(((long?)null, "farm.not-a-member"));
        await Assert.That(known.SequenceEqual([1L, 1L, null])).IsTrue();
        await Assert.That((takes.Sum(), world.Stock(ann, "fertilizer-sack") + world.Stock(bo, "fertilizer-sack"))).IsEqualTo((1L, 1L));
        await Assert.That((stale, again)).IsEqualTo(((long?)1, InventoryRejection.Insufficient));
        await Assert.That(world.Recount([depot, ann, bo], farm.Synthesis.Material, farm.Synthesis.Product)).IsEmpty();
    }
}
