using Engine.Gameplay.Examples;

namespace Engine.Planning.Tests;

/// <summary>Matched cases of one settlement: the same layout and stock, one difference at a time.</summary>
public class DecisionSettlementTests
{
    private static DecisionSettlement Run(DecisionOptions options, int seconds = 150, bool scarce = false)
    {
        var settlement = scarce
            ? new DecisionSettlement(options, grain: 4, water: 2, meals: 3)
            : new DecisionSettlement(options);
        for (var i = 0; i < seconds; i++)
        {
            settlement.World.Run(1);
        }

        var c = settlement.World.Counters;
        Console.WriteLine(
            $"{options.Claims} {options.Collisions} {options.Locomotion}: meals {c.Meals} accepted {c.Accepted} refused {c.Refused} " +
            $"invalidated {c.Invalidated} steps {c.StepsStarted} redirects {c.Redirects} claimed {settlement.Claimed()} " +
            $"short {settlement.Shortfall()} planning {settlement.Planning()}");
        return settlement;
    }

    [Test]
    [Arguments(false, false, "direct")]
    [Arguments(true, false, "direct")]
    [Arguments(false, true, "direct")]
    [Arguments(true, true, "direct")]
    [Arguments(true, true, "searching")]
    public async Task Goods_are_conserved_and_no_claim_outlives_its_purpose(bool claims, bool collisions, string locomotion)
    {
        var settlement = Run(new() { Claims = claims, Collisions = collisions, Locomotion = locomotion });
        await Assert.That(settlement.Unaccounted()).IsEquivalentTo(new long[4]);
        await Assert.That(settlement.World.Counters.Meals).IsGreaterThan(0);
        await Assert.That(settlement.World.Counters.Redirects).IsGreaterThan(0);

        // Only an actor that still means something may hold a promise.
        var world = settlement.World;
        var orphaned = world.Actors.Where(a => world.Plan(a).Status != PlanStatus.Active).Sum(world.ClaimsOf);
        await Assert.That(orphaned).IsEqualTo(0);

        // Where nothing can block for good, stock has run out and everyone has come to rest.
        if (!collisions || locomotion != "direct")
        {
            await Assert.That((settlement.Planning(), settlement.Claimed())).IsEqualTo((0, 0L));
        }
    }

    [Test]
    public async Task Claims_replace_lost_trips_by_refusals_and_survivors_still_take_what_was_promised()
    {
        var free = Run(new() { Claims = false }, scarce: true);
        var claimed = Run(new() { Claims = true }, scarce: true);
        await Assert.That(claimed.World.Counters.Invalidated).IsLessThan(free.World.Counters.Invalidated);
    }

    [Test]
    public async Task A_survivor_takes_what_a_clone_has_promised_itself()
    {
        var world = new DecisionWorld(new() { Claims = true });
        var settlement = world.SpawnSettlement();
        var larder = world.SpawnPlace(3000, 3000);
        world.Put(larder, "meal", 1);
        world.Report(settlement, larder, "meal", 1);
        var clone = world.SpawnClone(600, 3000, settlement, default, hunger: 40);
        world.Run(2);
        await Assert.That((world.Claimed(larder, "meal"), world.Shortfall(larder, "meal"))).IsEqualTo((1L, 0L));

        // Nothing stops someone who promised nothing; the shortfall shows until the holder finds out.
        world.SpawnSurvivor(3000, 2700, hunger: 40);
        world.Run(3);
        await Assert.That((world.Amount(larder, "meal"), world.Shortfall(larder, "meal"))).IsEqualTo((0L, 1L));
        world.Run(20);
        await Assert.That((world.Plan(clone).Status, world.Claimed(larder, "meal"), world.ClaimsOf(clone)))
            .IsEqualTo((PlanStatus.Invalidated, 0L, 0));
    }

    [Test]
    public async Task A_cooking_plan_holds_a_stove_and_stock_until_they_are_used()
    {
        var settlement = new DecisionSettlement(new() { Claims = true }, clones: 2, survivors: 0, zombies: 0, meals: 0);
        var world = settlement.World;
        var (stove, stock) = (0L, 0L);
        for (var i = 0; i < 600; i++)
        {
            world.Run(0.1);
            stove = Math.Max(stove, world.StovesClaimed(settlement.Kitchen));
            stock = Math.Max(stock, settlement.Claimed() - world.StovesClaimed(settlement.Kitchen));
        }

        await Assert.That(stove).IsEqualTo(1);
        await Assert.That(stock).IsGreaterThan(0);
        await Assert.That(world.Counters.Meals).IsEqualTo(2);
        await Assert.That(settlement.Claimed()).IsEqualTo(0);
        await Assert.That(settlement.Unaccounted()).IsEquivalentTo(new long[4]);
    }

    [Test]
    public async Task A_run_is_repeatable()
    {
        var options = new DecisionOptions { Claims = true, Collisions = true };
        var (a, b) = (Run(options, 40), Run(options, 40));
        await Assert.That(a.World.Actors.Select(x => a.World.Plan(x))).IsEquivalentTo(b.World.Actors.Select(x => b.World.Plan(x)));
        await Assert.That(a.World.Counters.StepsStarted).IsEqualTo(b.World.Counters.StepsStarted);
    }
}
