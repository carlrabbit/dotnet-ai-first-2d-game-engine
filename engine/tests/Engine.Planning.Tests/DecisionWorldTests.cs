using Engine.Gameplay.Examples;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class DecisionWorldTests
{
    private sealed class Village
    {
        public Village(DecisionOptions? options = null)
        {
            World = new DecisionWorld(options ?? new DecisionOptions { Triggers = false });
            Settlement = World.SpawnSettlement();
            Kitchen = World.SpawnPlace(2000, 2000, kitchen: true);
            Store = World.SpawnPlace(2600, 2000);
            Well = World.SpawnPlace(2000, 2600);
        }

        public DecisionWorld World { get; }

        public EntityId Settlement { get; }

        public EntityId Kitchen { get; }

        public EntityId Store { get; }

        public EntityId Well { get; }

        public void Stock(EntityId place, string good, long amount)
        {
            if (amount > 0)
            {
                World.Put(place, good, amount);
            }

            World.Report(Settlement, place, good, amount);
        }

        public EntityId Clone(int x = 2200, int z = 2200, double hunger = 40, EntityId pantry = default) =>
            World.SpawnClone(x, z, Settlement, Kitchen, pantry, hunger);
    }

    private static DecisionActionKind[] Kinds(IEnumerable<DecisionAction> actions) => [.. actions.Select(a => a.Kind)];

    [Test]
    public async Task A_clone_cooks_from_two_fetched_inputs_and_eats()
    {
        var village = new Village();
        village.Stock(village.Store, "grain", 4);
        village.Stock(village.Well, "water", 4);
        var clone = village.Clone();

        var (goal, result, actions) = village.World.Consider(clone);
        await Assert.That((goal, result.Found, result.Termination)).IsEqualTo((DecisionGoal.Eat, true, SearchTermination.Exhausted));
        await Assert.That(Kinds(actions).Count(k => k == DecisionActionKind.Take)).IsEqualTo(2);
        await Assert.That(actions[^2].Kind).IsEqualTo(DecisionActionKind.Cook);
        await Assert.That(actions[^1].Kind).IsEqualTo(DecisionActionKind.Eat);

        var before = village.World.HungerOf(clone);
        village.World.Ask(clone);
        village.World.Run(60);
        await Assert.That(village.World.Plan(clone).Status).IsEqualTo(PlanStatus.Completed);
        await Assert.That(village.World.HungerOf(clone)).IsLessThan(before);
        await Assert.That(village.World.Amount(village.Store, "grain")).IsEqualTo(2);
        await Assert.That(village.World.Amount(village.Well, "water")).IsEqualTo(3);
        await Assert.That(village.World.Amount(clone, "meal")).IsEqualTo(0);
    }

    [Test]
    public async Task A_ready_meal_is_fetched_when_that_is_cheaper_and_unknown_or_unwalkable_places_do_not_count()
    {
        var village = new Village();
        var clone = village.Clone();
        var hidden = village.World.SpawnPlace(2300, 2000);
        village.World.Put(hidden, "meal", 1);
        var outside = village.World.SpawnPlace(9000, 9000);
        village.Stock(outside, "meal", 1);
        await Assert.That(village.World.Consider(clone).Result.Found).IsFalse();

        village.Stock(village.Store, "meal", 1);
        var actions = village.World.Consider(clone).Actions;
        await Assert.That(Kinds(actions)).IsEquivalentTo(
            [DecisionActionKind.Walk, DecisionActionKind.Take, DecisionActionKind.Eat]);
        await Assert.That(actions[0].Place).IsEqualTo(village.Store);
    }

    [Test]
    public async Task Best_first_and_beam_expand_the_same_way_and_a_bound_keeps_the_optimum()
    {
        var scores = new List<long>();
        foreach (var options in (DecisionOptions[])
            [new(), new(SearchStrategy.Beam), new(Bound: true)])
        {
            var village = new Village(options with { Triggers = false });
            village.Stock(village.Store, "grain", 4);
            village.Stock(village.Well, "water", 4);
            var clone = village.Clone();
            var result = village.World.Consider(clone).Result;
            await Assert.That(result.Found).IsTrue();
            scores.Add(result.Score);
        }

        await Assert.That(scores.Distinct().Count()).IsEqualTo(1);
    }

    [Test]
    public async Task An_authored_recipe_is_used_without_changing_any_policy()
    {
        var village = new Village(new DecisionOptions
        {
            Triggers = false,
            MoreRecipes = [new("gruel", "meal", 1, "grain", 1, Energy: 1, Milliseconds: 500)],
        });
        village.Stock(village.Store, "grain", 1);
        var clone = village.Clone();
        var cook = village.World.Consider(clone).Actions.Single(a => a.Kind == DecisionActionKind.Cook);
        await Assert.That(village.World.Recipes[cook.Recipe].Name).IsEqualTo("gruel");
    }

    [Test]
    public async Task Two_want_the_last_meal_the_nearer_gets_it_and_the_other_thinks_again()
    {
        var village = new Village();
        village.Stock(village.Store, "meal", 1);
        var near = village.Clone(2600, 2200);
        var far = village.Clone(3600, 2000);
        village.World.Ask(near);
        village.World.Ask(far);
        village.World.Run(0.05);

        // Deciding reserves nothing: both intend the same meal.
        await Assert.That(village.World.Counters.Accepted).IsEqualTo(2);
        village.World.Run(30);
        await Assert.That(village.World.Plan(near).Status).IsEqualTo(PlanStatus.Completed);
        await Assert.That(village.World.Plan(far).Status).IsEqualTo(PlanStatus.Invalidated);
        await Assert.That(village.World.Amount(village.Store, "meal")).IsEqualTo(0);
        await Assert.That(village.World.Consider(far).Result.Found).IsFalse();
    }

    [Test]
    public async Task Hunger_interrupts_work_and_the_work_is_taken_up_again()
    {
        var village = new Village(new DecisionOptions());
        var world = village.World;
        var pantry = world.SpawnPlace(3200, 3200);
        village.Stock(pantry, "water", 0);
        village.Stock(village.Well, "water", 6);
        village.Stock(village.Store, "meal", 1);
        var clone = village.Clone(2000, 2000, hunger: 5, pantry: pantry);
        world.Run(1.5);
        await Assert.That(Kinds(world.Remaining(clone))).Contains(DecisionActionKind.Put);
        var work = world.Plan(clone).Revision;

        world.Clock.Setup(context =>
        {
            var hunger = context.Write(world.Hunger.Store);
            hunger.Set(clone, hunger.Get(clone) with { Value = 70, Since = context.Now });
            return true;
        });
        world.Run(1.5);
        await Assert.That(world.Plan(clone).Revision).IsGreaterThan(work);
        await Assert.That(Kinds(world.Remaining(clone))).Contains(DecisionActionKind.Eat);
        await Assert.That(world.Amount(pantry, "water")).IsEqualTo(0);

        world.Run(120);
        await Assert.That(world.HungerOf(clone)).IsLessThan(DecisionWorld.Starving);
        await Assert.That(world.Amount(pantry, "water")).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task Two_survivors_race_for_one_meal_and_the_loser_looks_again()
    {
        var village = new Village();
        var world = village.World;
        world.Put(village.Store, "meal", 1);
        var near = world.SpawnSurvivor(2900, 2000, hunger: 40);
        var far = world.SpawnSurvivor(1900, 2000, hunger: 40);
        world.Run(0.6);
        world.Ask(near);
        world.Ask(far);
        world.Run(0.05);
        await Assert.That(world.Counters.Accepted).IsEqualTo(2);
        world.Run(30);
        await Assert.That(world.Plan(near).Status).IsEqualTo(PlanStatus.Completed);
        await Assert.That(world.Plan(far).Status).IsEqualTo(PlanStatus.Invalidated);
        await Assert.That(world.HungerOf(far)).IsGreaterThan(40);
        await Assert.That(world.Consider(far).Result.Found).IsFalse();
    }

    [Test]
    public async Task A_survivor_uses_only_what_it_has_seen_and_finds_a_stale_report_out()
    {
        var village = new Village();
        village.World.Put(village.Store, "meal", 1);
        var survivor = village.World.SpawnSurvivor(5000, 5000, hunger: 40);
        await Assert.That(village.World.Consider(survivor).Result.Found).IsFalse();

        var empty = village.World.SpawnPlace(5200, 5200);
        village.World.Report(survivor, empty, "meal", 1);
        village.World.Report(survivor, village.Store, "meal", 1);
        await Assert.That(village.World.Consider(survivor).Actions[0].Place).IsEqualTo(empty);

        village.World.Ask(survivor);
        village.World.Run(1);
        village.World.Ask(survivor);
        village.World.Run(60);
        await Assert.That(village.World.Amount(village.Store, "meal")).IsEqualTo(0);
        await Assert.That(village.World.HungerOf(survivor)).IsLessThan(40);
    }

    [Test]
    public async Task Missing_beliefs_leave_no_plan_inconclusive_and_known_emptiness_concludes_it()
    {
        var village = new Village();
        var world = village.World;
        world.Report(village.Settlement, village.Store, "water", 1);
        var clone = village.Clone();
        var open = world.Consider(clone).Result;
        await Assert.That((open.Found, open.Complete, open.Uncertain, open.Conclusive)).IsEqualTo((false, true, true, false));
        world.Ask(clone);
        world.Run(0.05);
        await Assert.That((world.Counters.Inconclusive, world.Counters.NoPlan)).IsEqualTo((1L, 0L));

        // Every relevant good at every place it knows is now believed about: there is no way.
        foreach (var place in (EntityId[])[village.Kitchen, village.Store])
        {
            foreach (var good in (string[])["meal", "grain", "flour", "water"])
            {
                world.Report(village.Settlement, place, good, place == village.Store && good == "water" ? 1 : 0);
            }
        }

        var closed = world.Consider(clone).Result;
        await Assert.That((closed.Found, closed.Conclusive)).IsEqualTo((false, true));
    }

    [Test]
    public async Task Staged_evaluation_reaches_the_same_outcome_as_direct()
    {
        var outcomes = new List<(long, long, PlanStatus)>();
        foreach (var options in (DecisionOptions[])[new(), new(Staged: true), new(Staged: true, Leases: 4)])
        {
            var village = new Village(options with { Triggers = false });
            village.Stock(village.Store, "grain", 8);
            village.Stock(village.Well, "water", 8);
            var clones = Enumerable.Range(0, 3).Select(i => village.Clone(2200 + (i * 100), 2200)).ToArray();
            foreach (var clone in clones)
            {
                village.World.Ask(clone);
            }

            village.World.Run(120);
            outcomes.Add((
                village.World.Amount(village.Store, "grain"),
                village.World.Amount(village.Well, "water"),
                village.World.Plan(clones[0]).Status));
            foreach (var clone in clones)
            {
                await Assert.That(village.World.Plan(clone).Status).IsEqualTo(PlanStatus.Completed);
                await Assert.That(village.World.HungerOf(clone)).IsLessThan(DecisionWorld.Hungry);
            }
            if (options.Staged)
            {
                await Assert.That(village.World.Handoff.Leases).IsEqualTo(0);
                await Assert.That(village.World.Handoff.Taken).IsGreaterThanOrEqualTo(3);
            }
        }

        await Assert.That(outcomes.Distinct().Count()).IsEqualTo(1);
    }

    [Test]
    [Arguments(100d, 2)]
    [Arguments(40d, 1)]
    public async Task A_meal_that_does_not_satisfy_is_followed_by_another_while_one_is_in_hand(double hunger, int eaten)
    {
        var village = new Village();
        var clone = village.Clone(hunger: hunger);
        village.World.Put(clone, "meal", 3);
        village.World.Ask(clone);
        village.World.Run(1);
        var first = village.World.Plan(clone);
        village.World.Run(30);
        var inspection = village.World.Clock.Execute(village.World.Plans.Inspect, clone)!;
        await Assert.That(inspection.Actions.Select(a => a.Kind).SequenceEqual([DecisionActionKind.Eat])).IsTrue();
        var plan = village.World.Plan(clone);
        await Assert.That((plan.Status, plan.Revision)).IsEqualTo((PlanStatus.Completed, first.Revision));
        await Assert.That(3 - village.World.Amount(clone, "meal")).IsEqualTo(eaten);
    }

    [Test]
    public async Task Zombies_move_toward_what_they_perceive_and_never_plan()
    {
        var village = new Village();
        var survivor = village.World.SpawnSurvivor(4000, 4000, hunger: 0);
        var zombie = village.World.SpawnZombie(4400, 4000);
        village.World.Run(3);
        var x = village.World.Clock.Setup(c => c.Read(village.World.Goods.Bodies).Get(zombie).Position.X);
        await Assert.That(x).IsLessThan(4400);
        await Assert.That(village.World.Plan(zombie).Status).IsEqualTo(PlanStatus.None);
        await Assert.That(village.World.Plan(survivor).Status).IsEqualTo(PlanStatus.None);
        await Assert.That(village.World.Counters.Evaluations).IsEqualTo(0);
    }
}
