using Engine.Gameplay;
using Engine.Gameplay.Examples;
using Engine.Gameplay.Items;
using Engine.Gameplay.Needs;
using Engine.Gameplay.Projections;
using Engine.Navigation;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class ProjectionTests
{
    [Test]
    public async Task The_index_lists_each_definition_once_per_key_in_authored_order()
    {
        var world = new DecisionWorld(new DecisionOptions { MoreRecipes = [new("gruel", "meal", 1, "grain", 1)] });
        var names = new List<string>();
        foreach (var id in world.ByOutput[world.Good("meal")])
        {
            names.Add(world.Recipes[id].Name);
        }

        await Assert.That(names).IsEquivalentTo(["porridge", "flatbread", "gruel"]);
        await Assert.That(world.ByOutput[world.Good("nail")].Length).IsEqualTo(0);
        var inputs = new DefinitionIndex<DecisionRecipe, DefinitionId<GoodsDefinition>>(
            world.Recipes, recipe => [recipe.First, recipe.First]);
        await Assert.That(inputs[world.Good("flour")].Length).IsEqualTo(1);
    }

    [Test]
    public async Task Identities_enumerate_in_order_without_allocating()
    {
        var catalog = new DecisionWorld(new DecisionOptions { Triggers = false }).Recipes;
        var listed = new List<DefinitionId<DecisionRecipe>>();
        foreach (var id in catalog.Identities)
        {
            listed.Add(id);
        }

        await Assert.That(listed.SequenceEqual(catalog.Ids)).IsTrue();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        foreach (var id in catalog.Identities)
        {
            count += catalog[id].OutputAmount;
        }

        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsEqualTo(0);
        await Assert.That(count).IsGreaterThan(0);
    }

    [Test]
    public async Task Detached_stock_refuses_what_is_unknown_spent_or_does_not_fit_and_changes_nothing()
    {
        var goods = new GoodsWorld(GoodsModules.Standard.Append(DecisionContent.Goods));
        var holder = goods.Clock.Setup(context => context.CreateEntity());
        var other = goods.Clock.Setup(context => context.CreateEntity());
        var grain = goods.Id("grain");
        var baseline = new StockBaseline<GoodsDefinition>(4);
        var deltas = new BranchSlices<StockDelta>(2, 1);
        deltas.Initialize(0);
        baseline.TryKnow(holder, grain, 3);

        await Assert.That(baseline.TryChange(deltas, 0, other, grain, 1)).IsEqualTo(ProjectionRejection.Unknown);
        await Assert.That(baseline.TryChange(deltas, 0, holder, grain, -4)).IsEqualTo(QuantityRejection.Insufficient);
        await Assert.That(baseline.TryChange(deltas, 0, holder, grain, -3)).IsNull();
        await Assert.That(baseline.TryChange(deltas, 0, holder, grain, -1)).IsEqualTo(QuantityRejection.Insufficient);

        // Two changed entries do not fit one delta: neither leg is applied.
        baseline.TryKnow(holder, goods.Id("water"), 2);
        baseline.TryKnow(other, goods.Id("water"), 0);
        await Assert.That(baseline.TryTransfer(deltas, 0, holder, other, goods.Id("water"), 1)).IsEqualTo(ProjectionRejection.Scratch);
        baseline.TryAmount(deltas, 0, holder, goods.Id("water"), out var water);
        await Assert.That(water).IsEqualTo(2);
    }

    [Test]
    public async Task A_projected_carry_is_refused_exactly_when_the_command_would_be()
    {
        var goods = new GoodsWorld(GoodsModules.Standard.Append(DecisionContent.Goods));
        var person = goods.SpawnPerson(0, 0, carryLimit: 500);
        var crate = goods.Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            goods.Items.Initialize(context, id, container: new Container(GoodsCategory.All));
            context.Write(goods.Bodies).Add(id, goods.Body("crate", 0, 0));
            return id;
        });
        var grain = goods.Id("grain");
        goods.Clock.Execute(goods.Goods.Produce, new StockChange<GoodsDefinition>(crate, grain, 20));

        var baseline = new MassBaseline(4);
        var deltas = new BranchSlices<MassDelta>(2, 4);
        goods.Clock.Setup(context => baseline.TryGather(context, goods.Items, goods.Mass, person, out _));
        var unit = goods.Catalog[grain].UnitMass;
        for (long amount = 1; amount <= 8; amount++)
        {
            deltas.Initialize(0);
            var projected = baseline.TryChange(deltas, 0, person, amount * unit, default, 0);
            var live = goods.Clock.Execute(
                goods.Goods.CanTransfer, new StockTransfer<GoodsDefinition>(crate, person, grain, amount, person));
            await Assert.That(projected).IsEqualTo(live);
        }
    }

    [Test]
    public async Task A_projected_meal_leaves_the_hunger_the_command_leaves()
    {
        var world = new DecisionWorld(new DecisionOptions { Triggers = false });
        var survivor = world.SpawnSurvivor(100, 100, hunger: 80);
        var state = world.Clock.Setup(context => context.Read(world.Hunger.Store).Get(survivor));
        var projector = world.Hunger.Projector;
        await Assert.That(projector.TryCapture(in state, world.Clock.Now, false, out var projection)).IsNull();
        var copy = projection;
        await Assert.That(projector.TrySatisfy(ref projection, new Nutrition(DecisionWorld.MealNutrition))).IsNull();
        world.Clock.Execute(world.Hunger.Satisfy, new NeedSatisfaction<Nutrition>(survivor, new(DecisionWorld.MealNutrition)));
        projector.TryEvaluate(in projection, out var projected, out _);
        await Assert.That(projected).IsEqualTo(world.HungerOf(survivor));

        // The copy is a branch of its own, and a time before it is refused.
        projector.TryEvaluate(in copy, out var before, out _);
        await Assert.That(before).IsEqualTo(80d);
        await Assert.That(projector.TryAdvance(ref copy, new SimulationInstant(-1))).IsEqualTo(NeedRejection.Time);
    }

    private sealed class Crossing(SimulationDuration? duration) : IConnectionDurations
    {
        public SimulationDuration? Duration(int connection) => duration;
    }

    [Test]
    public async Task A_journey_is_timed_coarse_or_along_a_route_and_is_unknown_without_a_crossing_time()
    {
        var world = new DecisionWorld(new DecisionOptions { Triggers = false });
        var ground = world.Navigation.Content.Context("ground");
        var from = new NavPoint(ground, 100, 100);
        var coarse = world.Movement.EstimateCoarse(0, from, new NavPoint(ground, 500, 400));
        await Assert.That((coarse.Basis, coarse.Length, coarse.Duration.Microseconds))
            .IsEqualTo((JourneyBasis.Coarse, 500d, 2_500_000L));

        RouteWaypoint[] route = [new(ground, 300, 100, 0), new(ground, 900, 900, -1), new(ground, 900, 1100, -1)];
        var timed = world.Movement.EstimateRoute(0, from, route, new Crossing(SimulationDuration.FromSeconds(3)));
        await Assert.That((timed.Basis, timed.Length, timed.Duration.Microseconds))
            .IsEqualTo((JourneyBasis.Route, 400d, 5_000_000L));
        await Assert.That(world.Movement.EstimateRoute(0, from, route, default(NoConnectionDurations)).IsKnown).IsFalse();
    }

    [Test]
    public async Task Best_first_finds_what_exhaustive_search_finds()
    {
        var goods = new GoodsWorld(GoodsModules.Standard.Append(DecisionContent.Goods));
        var ids = goods.Clock.Setup(context => new[] { context.CreateEntity(), context.CreateEntity(), context.CreateEntity() });
        var (actor, kitchen, store) = (ids[0], ids[1], ids[2]);
        var view = new DecisionView
        {
            Actor = actor, Goal = DecisionGoal.Eat, Kitchen = 0, Energy = 10,
            PlaceCount = 2, GoodCount = 3, RecipeCount = 1,
        };
        view.Place[0] = kitchen;
        view.Place[1] = store;
        string[] names = ["meal", "grain", "water"];
        for (var g = 0; g < names.Length; g++)
        {
            view.Good[g] = goods.Id(names[g]);
            view.Wanted[g] = g == 1 ? 2 : 1;
            view.UnitMass[g] = goods.Catalog[view.Good[g]].UnitMass;
            view.Stock.TryKnow(actor, view.Good[g], 0);
        }

        var recipes = new DecisionWorld().Recipes;
        var porridge = recipes.Ids.First(id => recipes[id].Name == "porridge");
        view.Recipe[0] = (porridge, new DecisionRecipe(
            "porridge", view.Good[0], 1, view.Good[1], 2, view.Good[2], 1, 3, SimulationDuration.FromSeconds(2)));
        view.Stock.TryKnow(store, view.Good[1], 2);
        view.Stock.TryKnow(kitchen, view.Good[2], 1);
        view.Stock.TryKnow(store, view.Good[0], 1);
        view.Mass.TryKnow(actor, -1, new Weight(0, 0, 10_000), out _);
        view.Travel[0] = 3_000_000;
        view.Travel[1] = 30_000_000;
        view.Travel[(1 * DecisionView.Places) + 1] = 1_000_000;
        view.Travel[2 * DecisionView.Places] = 1_000_000;

        long Run(SearchCapacity capacity, SearchOptions options)
        {
            var branches = new DecisionBranches(capacity.Branches);
            var engine = new SearchEngine<DecisionDomain, DecisionState, DecisionAction, long, DecisionKey>(capacity, branches);
            var result = engine.Run(new DecisionDomain(view, branches), options);
            return result is { Found: true, Termination: SearchTermination.Exhausted } ? result.Score : -1;
        }

        var exhaustive = Run(
            new SearchCapacity { History = 20_000, Frontier = 5_000, Branches = 5_002, Keys = 8 },
            new SearchOptions { MaxExpansions = 20_000, MaxAttempts = 100_000, Deduplicate = false });
        await Assert.That(exhaustive).IsGreaterThan(0);
        await Assert.That(Run(SearchCapacity.BestFirst, new SearchOptions())).IsEqualTo(exhaustive);
        await Assert.That(Run(SearchCapacity.BestFirst, new SearchOptions { Bound = true })).IsEqualTo(exhaustive);
    }
}
