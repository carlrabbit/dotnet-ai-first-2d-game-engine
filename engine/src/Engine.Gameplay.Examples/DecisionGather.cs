using Engine.Gameplay.Coordination;
using Engine.Gameplay.Perception;
using Engine.Navigation;
using Engine.Planning;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

public sealed partial class DecisionWorld
{
    /// <summary>The reusable storage of one evaluation.</summary>
    private sealed class Evaluator
    {
        private readonly SearchEngine<DecisionDomain, DecisionState, DecisionAction, long, DecisionKey> _engine;
        private readonly DecisionDomain _domain;
        private readonly SearchOptions _options;

        public Evaluator(DecisionOptions options)
        {
            var capacity = options.Strategy == SearchStrategy.Beam ? SearchCapacity.BeamSearch : SearchCapacity.BestFirst;
            var branches = new DecisionBranches(capacity.Branches);
            _domain = new DecisionDomain(View, branches);
            _engine = new(capacity, branches);
            _options = new SearchOptions { Strategy = options.Strategy, Bound = options.Bound };
        }

        public DecisionView View { get; } = new();

        public DecisionAction[] Plan { get; } = new DecisionAction[8];

        public int Length { get; private set; }

        public NavigationQuery Query { get; } = new();

        public DependencyTraversal Traversal { get; } = new(64, 16);

        public SearchResult<long> Search()
        {
            Length = 0;
            if (View.Goal == DecisionGoal.None)
            {
                return default;
            }

            var result = _engine.Run(_domain, _options);
            if (result.Found && _engine.TryCopyPlan(Plan, out var length))
            {
                Length = length;
            }

            return result;
        }
    }

    // Goods are the nodes; a good depends on the inputs of everything that makes it. Cycles are cut by the walk.
    private readonly struct GoodGraph(DecisionWorld world) : IDependencyGraph
    {
        public bool IsAvailable(int node) => false;

        public bool TryGetDependency(int node, int ordinal, out int dependency)
        {
            dependency = 0;
            foreach (var id in world.ByOutput[world._goodIds[node]])
            {
                var recipe = world.Recipes[id];
                if (recipe.FirstAmount > 0 && ordinal-- == 0)
                {
                    dependency = Array.IndexOf(world._goodIds, recipe.First);
                    return true;
                }

                if (recipe.SecondAmount > 0 && ordinal-- == 0)
                {
                    dependency = Array.IndexOf(world._goodIds, recipe.Second);
                    return true;
                }
            }

            return false;
        }
    }

    // The goal good is listed first, then what can make it, found backwards through the recipes.
    private void Discover(DecisionView view, Evaluator evaluator, DefinitionId<GoodsDefinition> root)
    {
        ReadOnlySpan<int> roots = [Array.IndexOf(_goodIds, root)];
        evaluator.Traversal.Run(roots, new GoodGraph(this));
        var order = evaluator.Traversal.Order;
        view.Overflows += Math.Max(0, order.Length - DecisionView.Goods);
        for (var i = order.Length - 1; i >= 0 && view.GoodCount < DecisionView.Goods; i--)
        {
            var good = _goodIds[order[i]];
            view.Good[view.GoodCount] = good;
            view.Wanted[view.GoodCount] = 0;
            view.UnitMass[view.GoodCount] = Goods.Catalog[good].UnitMass;
            view.GoodCount++;
        }

        view.Wanted[0] = view.Goal == DecisionGoal.Supply ? (int)SupplyTarget : 1;
        for (var g = 0; g < view.GoodCount; g++)
        {
            foreach (var id in ByOutput[view.Good[g]])
            {
                if (view.RecipeCount == DecisionView.Recipes)
                {
                    view.Overflows++;
                    break;
                }

                var recipe = Recipes[id];
                view.Recipe[view.RecipeCount++] = (id, recipe);
                Want(view, recipe.First, recipe.FirstAmount);
                Want(view, recipe.Second, recipe.SecondAmount);
            }
        }

        static void Want(DecisionView view, DefinitionId<GoodsDefinition> good, int amount)
        {
            if (amount > 0 && view.IndexOfGood(good) is >= 0 and var index)
            {
                view.Wanted[index] = Math.Max(view.Wanted[index], amount);
            }
        }
    }

    private bool TryBelieve(
        SimContext context, EntityId actor, EntityId settlement, PlaceGood subject, out long amount)
    {
        var known = context.Read(Personal).TryGet(actor, subject, out var own);
        if (!settlement.IsNone && context.Read(Shared).TryGet(settlement, subject, out var told) &&
            (!known || told.CompareWith(in own) > 0))
        {
            (own, known) = (told, true);
        }

        amount = known && own.Presence == KnowledgePresence.Present ? own.Fact.Amount : 0;
        return known;
    }

    private void Gather(SimContext context, EntityId actor, Evaluator evaluator)
    {
        var view = evaluator.View;
        view.Clear();
        view.Actor = actor;
        var decider = context.Read(Deciders).Get(actor);

        var hunger = context.Read(Hunger.Store).Get(actor);
        if (Hunger.Projector.Definition.Evaluate(in hunger, context.Now) >= Hungry)
        {
            view.Goal = DecisionGoal.Eat;
        }
        else if (!decider.Pantry.IsNone &&
            TryBelieve(context, actor, decider.Settlement, Subject(decider.Pantry, Good(DecisionContent.Water)), out var stored) &&
            stored < SupplyTarget)
        {
            view.Goal = DecisionGoal.Supply;
        }
        else
        {
            return;
        }

        Discover(view, evaluator, Good(view.Goal == DecisionGoal.Eat ? DecisionContent.Meal : DecisionContent.Water));

        var stock = context.Read(Goods.Goods.Stock);
        for (var g = 0; g < view.GoodCount; g++)
        {
            view.Stock.TryKnow(actor, view.Good[g], stock.TryGet(actor, view.Good[g], out var held) ? held : 0);
        }

        view.Mass.TryGather(context, Goods.Items, Goods.Mass, actor, out _);

        // Its own role first, then places believed to hold something relevant, in the order they were learned.
        if (!decider.Kitchen.IsNone && context.IsAlive(decider.Kitchen) && AddPlace(context, evaluator, decider.Kitchen) is >= 0 and var kitchen)
        {
            view.Kitchen = kitchen;
            view.Energy = context.Read(Energy).Get(decider.Kitchen).Amount;
        }

        if (view.Goal == DecisionGoal.Supply && AddPlace(context, evaluator, decider.Pantry) is >= 0 and var pantry)
        {
            view.Pantry = pantry;
        }

        foreach (var entry in context.Read(Personal).From(actor))
        {
            Consider(context, evaluator, actor, decider.Settlement, entry.Target);
        }

        if (!decider.Settlement.IsNone)
        {
            foreach (var entry in context.Read(Shared).From(decider.Settlement))
            {
                Consider(context, evaluator, actor, decider.Settlement, entry.Target);
            }
        }

        if (Stocked is not null && Coordinates(context, actor))
        {
            Coordinate(context, view);
        }

        for (var p = 0; p < view.PlaceCount; p++)
        {
            for (var g = 0; g < view.GoodCount; g++)
            {
                if (view.Opportunities == 32)
                {
                    view.Overflows++;
                    break;
                }

                var listed = view.Place[p] == decider.Pantry && view.Goal == DecisionGoal.Supply && g == 0;
                if (!TryBelieve(context, actor, decider.Settlement, Subject(view.Place[p], view.Good[g]), out var amount))
                {
                    view.Unknowns++;
                }
                else if ((amount > 0 || listed) && view.Stock.TryKnow(view.Place[p], view.Good[g], amount))
                {
                    view.Opportunities++;
                    if (view.Claiming)
                    {
                        KnowClaims(context, view, p, g, amount);
                    }
                }
            }
        }

        var bodies = context.Read(Goods.Bodies);
        for (var from = 0; from < view.PlaceCount; from++)
        {
            var at = bodies.Get(view.Place[from]).Position;
            for (var to = 0; to < view.PlaceCount; to++)
            {
                var next = bodies.Get(view.Place[to]).Position;
                var journey = Movement.EstimateCoarse(
                    0,
                    new NavPoint(Navigation.Content.Context("ground"), at.X, at.Z),
                    new NavPoint(Navigation.Content.Context("ground"), next.X, next.Z));
                view.Travel[((from + 1) * DecisionView.Places) + to] = journey.IsKnown ? journey.Duration.Microseconds : -1;
            }
        }
    }

    // What others have promised themselves. The plan being replaced does not count against its successor.
    private void Coordinate(SimContext context, DecisionView view)
    {
        view.Claiming = true;
        for (var g = 0; g < view.GoodCount; g++)
        {
            view.CatalogIndex[g] = Array.IndexOf(_goodIds, view.Good[g]);
        }

        if (view.Kitchen >= 0)
        {
            Plans.TryRead(context, view.Actor, out var plan);
            var owner = _plannedStoves!.Owner(plan.Revision);
            var kitchen = view.Place[view.Kitchen];

            // A stove the replaced plan holds passes to its successor; anything else the actor holds counts.
            view.NoStove = Stoves!.Held(context, view.Actor, kitchen, owner) == 0 &&
                Stoves.Claimed(context, kitchen, new ClaimScope(view.Actor, owner)) >= Options.Stoves;
        }
    }

    private void KnowClaims(SimContext context, DecisionView view, int place, int good, long believed)
    {
        Plans.TryRead(context, view.Actor, out var plan);
        var owner = _plannedStock!.Owner(plan.Revision);
        var pool = new PlaceGood(view.Place[place], view.CatalogIndex[good]);
        view.Claims.TryKnow(
            pool, PoolAvailability.Known(believed), Stocked!.Claimed(context, pool, new ClaimScope(view.Actor, owner)),
            replaceable: Stocked.Held(context, view.Actor, pool, owner));
    }

    private void Consider(
        SimContext context, Evaluator evaluator, EntityId actor, EntityId settlement, PlaceGood subject)
    {
        var view = evaluator.View;
        view.Facts++;
        if (view.IndexOfGood(_goodIds[subject.Good]) < 0 || !context.IsAlive(subject.Place))
        {
            return;
        }

        if (view.Place.AsSpan(0, view.PlaceCount).Contains(subject.Place))
        {
            view.Duplicates++;
            return;
        }

        if (view.PlaceCount == DecisionView.Places)
        {
            view.Overflows++;
            return;
        }

        if (TryBelieve(context, actor, settlement, subject, out var amount) && amount > 0)
        {
            AddPlace(context, evaluator, subject.Place);
        }
    }

    // A place that cannot be walked to is no opportunity. One route estimate per place and evaluation.
    private int AddPlace(SimContext context, Evaluator evaluator, EntityId place)
    {
        var view = evaluator.View;
        var index = view.Place.AsSpan(0, view.PlaceCount).IndexOf(place);
        if (index >= 0)
        {
            return index;
        }

        if (view.PlaceCount == DecisionView.Places || view.RouteQueries == DecisionView.Places)
        {
            view.Overflows++;
            return -1;
        }

        var bodies = context.Read(Goods.Bodies);
        var start = PointOf(context, view.Actor);
        var goal = PointOf(context, place);
        view.RouteQueries++;
        var status = Navigation.Find(context, 0, start, goal, evaluator.Query);
        if (status != RouteStatus.Success)
        {
            // No way there is a fact; not being able to tell is not.
            if (status is not (RouteStatus.Unreachable or RouteStatus.InvalidGoal or RouteStatus.NoDomain))
            {
                view.Unknowns++;
            }

            return -1;
        }

        var journey = Movement.EstimateRoute(0, start, evaluator.Query.Waypoints, default(NoConnectionDurations));
        if (!journey.IsKnown)
        {
            view.Unknowns++;
            return -1;
        }

        view.Place[view.PlaceCount] = place;
        view.Travel[view.PlaceCount] = journey.Duration.Microseconds;
        return view.PlaceCount++;
    }
}
