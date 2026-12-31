using Engine.Gameplay.Coordination;
using Engine.Gameplay.Examples;
using Engine.Search;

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
    public async Task A_reconsidering_plan_is_judged_as_the_replacement_of_what_it_already_holds()
    {
        static RecipeText Gruel(int grain, int milliseconds) =>
            new($"gruel{grain}", DecisionContent.Meal, 1, DecisionContent.Grain, grain, Milliseconds: milliseconds);
        var world = new DecisionWorld(new()
        {
            Claims = true,
            Triggers = false,
            MoreRecipes = [Gruel(3, 2000), Gruel(4, 1000), Gruel(5, 500)],
        });
        var settlement = world.SpawnSettlement();
        var (store, kitchen) = (world.SpawnPlace(3000, 3000), world.SpawnPlace(600, 600, kitchen: true));
        var actor = world.SpawnClone(600, 3000, settlement, kitchen, hunger: 40);
        var other = world.SpawnSurvivor(1200, 1200, hunger: 0);
        world.Put(store, "grain", 8);
        world.Report(settlement, store, "grain", 4);
        world.Ask(actor);
        world.Run(0.3);
        var subject = new PlaceGood(store, world.Goods.Catalog.Ids.ToList().IndexOf(world.Good("grain")));
        long Held() => world.Clock.Setup(c => world.Stocked!.Held(c, actor, subject));
        long Taken((DecisionGoal Goal, SearchResult<long> Result, DecisionAction[] Actions) found) =>
            found.Actions.Where(a => a.Kind == DecisionActionKind.Take).Sum(a => (long)a.Amount);
        await Assert.That((world.Plan(actor).Status, Held())).IsEqualTo((PlanStatus.Active, 4L));

        // A later report supersedes an earlier one only at a later instant.
        void Believe(long grain)
        {
            world.Run(0.1);
            world.Report(settlement, store, "grain", grain);
        }

        // With nobody else's claims the larger amount is chosen: only admission can keep it out below.
        Believe(6);
        await Assert.That(Taken(world.Consider(actor))).IsEqualTo(5);

        // Another actor, and another purpose of this one, hold one each.
        var mine = new ClaimScope(actor, new ClaimOwner(9, 1));
        world.Clock.Setup(c =>
        {
            world.Stocked!.TryAcquire(c, new(other, new(9, 2)), new(subject, 1), out _);
            return world.Stocked.TryAcquire(c, mine, new(subject, 1), out _);
        });
        var before = (world.Claimed(store, "grain"), Held(), world.Plan(actor));

        // Believed supply four, two of it others': the four held stay holdable, or three of them.
        Believe(4);
        await Assert.That(Taken(world.Consider(actor))).IsEqualTo(4);
        Believe(3);
        await Assert.That(Taken(world.Consider(actor))).IsEqualTo(3);

        // Six believed, four of them this plan's to replace: five would be growth into others' share.
        Believe(6);
        await Assert.That(Taken(world.Consider(actor))).IsEqualTo(4);
        await Assert.That((world.Claimed(store, "grain"), Held(), world.Plan(actor))).IsEqualTo(before);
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
