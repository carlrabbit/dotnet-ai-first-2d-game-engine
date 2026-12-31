using Engine.Gameplay.Activities;
using Engine.Gameplay.Items;
using Engine.Gameplay.Needs;
using Engine.Gameplay.Perception;
using Engine.Navigation;
using Engine.Planning;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

public sealed partial class DecisionWorld
{
    private const string OutOfReach = "decision.out-of-reach";

    private Operation<DecisionStep, CommitResult> _take = null!;
    private Operation<DecisionStep, CommitResult> _put = null!;
    private Operation<DecisionStep, CommitResult> _cook = null!;
    private Operation<DecisionStep, CommitResult> _eat = null!;
    private Operation<QuantityChange, CommitResult> _spend = null!;

    private Activity<MoveJob> _walking = null!;
    private Activity<DecisionAction> _taking = null!;
    private Activity<DecisionAction> _putting = null!;
    private Activity<CookJob> _cooking = null!;
    private Activity<DecisionAction> _eating = null!;

    private DeferredActivation<MoveJob> _walkingLater = null!;
    private DeferredActivation<DecisionAction> _takingLater = null!;
    private DeferredActivation<DecisionAction> _puttingLater = null!;
    private DeferredActivation<CookJob> _cookingLater = null!;
    private DeferredActivation<DecisionAction> _eatingLater = null!;

    private void DefineActivities()
    {
        var reach = AccessSet.Of(Access.Read(Goods.Bodies));
        var stock = Goods.Goods.Transfer.Access;
        _spend = Quantities.Consume("decision.spend", Energy);

        var redeem = Stocked is null ? AccessSet.None : AccessSet.Union(Stocked.WriteAccess, Plans.ReadAccess);
        _take = Composed.Atomic<DecisionStep>("decision.take", AccessSet.Union(reach, stock, redeem), (context, step) =>
        {
            if (!Reached(context, step.Actor, step.Action.Place))
            {
                return Decision.Reject(OutOfReach);
            }

            var taken = Goods.Goods.Transfer.Invoke(
                context, new(step.Action.Place, step.Actor, step.Action.Good, step.Action.Amount, step.Actor));
            if (taken.Succeeded())
            {
                Redeem(context, step);
            }

            return Then(taken);
        });
        _put = Composed.Atomic<DecisionStep>("decision.put", AccessSet.Union(reach, stock), (context, step) =>
            Reached(context, step.Actor, step.Action.Place)
                ? Then(Goods.Goods.Transfer.Invoke(context, new(step.Actor, step.Action.Place, step.Action.Good, step.Action.Amount, step.Actor)))
                : Decision.Reject(OutOfReach));
        _cook = Composed.Atomic<DecisionStep>(
            "decision.cook",
            AccessSet.Union(reach, stock, Goods.Goods.Consume.Access, Goods.Goods.Produce.Access, _spend.Access),
            CookBody);
        _eat = Composed.Atomic<DecisionStep>(
            "decision.eat",
            AccessSet.Union(Goods.Goods.Consume.Access, Hunger.Satisfy.Access),
            (context, step) =>
            {
                var eaten = Goods.Goods.Consume.Invoke(context, new(step.Actor, step.Action.Good, 1, step.Actor));
                return eaten.Succeeded()
                    ? Then(Hunger.Satisfy.Invoke(context, new(step.Actor, new Nutrition(MealNutrition))))
                    : Decision.Reject(eaten.Reason!);
            });

        var walking = Movement.ForActivity(Group).Define("decision.walk", SimulationDuration.FromMilliseconds(100));
        var taking = Activity.Define<DecisionAction>("decision.taking", body => body
            .Wait(static (_, _) => SimulationDuration.FromMicroseconds(DecisionDomain.TakeTime))
            .Command(_take, static (actor, action) => new DecisionStep(actor, action)));
        var putting = Activity.Define<DecisionAction>("decision.putting", body => body
            .Wait(static (_, _) => SimulationDuration.FromMicroseconds(DecisionDomain.PutTime))
            .Command(_put, static (actor, action) => new DecisionStep(actor, action)));
        var cooking = Activity.Define<CookJob>("decision.cooking", body => body
            .Wait(static (_, job) => job.Duration)
            .Command(_cook, static (actor, job) => new DecisionStep(actor, job.Action)));
        var eating = Activity.Define<DecisionAction>("decision.eating", body => body
            .Wait(static (_, _) => SimulationDuration.FromMicroseconds(DecisionDomain.EatTime))
            .Command(_eat, static (actor, action) => new DecisionStep(actor, action)));

        _walking = Group.Add(walking);
        _taking = Group.Add(taking);
        _putting = Group.Add(putting);
        _cooking = Group.Add(Lit(cooking));
        _eating = Group.Add(eating);
        _walkingLater = Runtime.Deferrable(_walking);
        _takingLater = Runtime.Deferrable(_taking);
        _puttingLater = Runtime.Deferrable(_putting);
        _cookingLater = Runtime.Deferrable(_cooking);
        _eatingLater = Runtime.Deferrable(_eating);
    }

    private void Tally(long[] totals, DefinitionId<GoodsDefinition> good, long amount)
    {
        if (amount > 0)
        {
            Interlocked.Add(ref totals[Array.IndexOf(_goodIds, good)], amount);
        }
    }

    private static Decision Then(CommitResult result) => result.Succeeded() ? Decision.Commit : Decision.Reject(result.Reason!);

    private bool Reached(SimContext context, EntityId actor, EntityId place)
    {
        var bodies = context.Read(Goods.Bodies);
        if (!bodies.TryGet(actor, out var from) || !bodies.TryGet(place, out var to))
        {
            return false;
        }

        return Math.Abs((long)from.Position.X - to.Position.X) <= GoodsWorld.Reach &&
            Math.Abs((long)from.Position.Z - to.Position.Z) <= GoodsWorld.Reach;
    }

    private Decision CookBody(SimContext context, DecisionStep step)
    {
        if (!Reached(context, step.Actor, step.Action.Place))
        {
            return Decision.Reject(OutOfReach);
        }

        var recipe = Recipes[step.Action.Recipe];
        if (recipe.Energy > 0 &&
            _spend.Invoke(context, new(step.Action.Place, _energy, recipe.Energy)) is { Reason: { } dry })
        {
            return Decision.Reject(dry);
        }

        if (recipe.FirstAmount > 0 &&
            Goods.Goods.Consume.Invoke(context, new(step.Actor, recipe.First, recipe.FirstAmount, step.Actor)) is { Reason: { } first })
        {
            return Decision.Reject(first);
        }

        if (recipe.SecondAmount > 0 &&
            Goods.Goods.Consume.Invoke(context, new(step.Actor, recipe.Second, recipe.SecondAmount, step.Actor)) is { Reason: { } second })
        {
            return Decision.Reject(second);
        }

        var made = Goods.Goods.Produce.Invoke(context, new(step.Actor, recipe.Output, recipe.OutputAmount, step.Actor));
        if (made.Succeeded())
        {
            Tally(Counters.Consumed, recipe.First, recipe.FirstAmount);
            Tally(Counters.Consumed, recipe.Second, recipe.SecondAmount);
            Tally(Counters.Produced, recipe.Output, recipe.OutputAmount);
        }

        return Then(made);
    }

    /// <summary>Looking around a place one stands at, or sees, is what knowledge comes from.</summary>
    private void Observe(SimContext context, EntityId actor, EntityId place)
    {
        var stock = context.Read(Goods.Goods.Stock);
        var settlement = context.Read(Deciders).TryGet(actor, out var decider) ? decider.Settlement : default;
        foreach (var name in (ReadOnlySpan<string>)[DecisionContent.Grain, DecisionContent.Flour, DecisionContent.Water, DecisionContent.Meal])
        {
            var good = Good(name);
            var amount = stock.TryGet(place, good, out var held) ? held : 0;
            var fact = new Known<StockFact>(new(amount), context.Now, Seen, KnowledgePresence.Present);
            var subject = Subject(place, good);
            Knowledge.Acquire(context, Personal, actor, subject, in fact);
            if (!settlement.IsNone)
            {
                Knowledge.Contribute(context, Shared, Members, actor, settlement, subject, in fact);
            }
        }
    }

    private AccessSet ObserveAccess => AccessSet.Of(
        Access.Read(Goods.Goods.Stock),
        Access.Read(Goods.Bodies),
        Access.Read(Deciders),
        Access.Read(Places),
        Access.Read(Members),
        Access.Structure(Personal),
        Access.Structure(Shared));

    private Operation<ActivityNotice, CommitResult> DefineProgress()
    {
        var progress = Commitment.OnNotice;
        return Operation.Define<ActivityNotice, CommitResult>(
            "decision.progress",
            AccessSet.Union(progress.Access, ObserveAccess, Reconsider.RequestAccess),
            (context, notice) =>
            {
                Interlocked.Increment(ref Counters.Notices);
                if (notice.Kind != ActivityNoticeKind.Terminated || !context.IsAlive(notice.Actor))
                {
                    return new(CommitStatus.NoChange, 0, null);
                }

                foreach (var place in context.Read(Places))
                {
                    if (Reached(context, notice.Actor, place))
                    {
                        Observe(context, notice.Actor, place);
                    }
                }

                var result = progress.Invoke(context, notice);
                if (!Plans.TryRead(context, notice.Actor, out var header) || header.Status != PlanStatus.Active)
                {
                    Reconsider.Request(context, notice.Actor, ReconsiderReason.PlanEnded, context.Now);
                }

                return result;
            });
    }

    /// <summary>Everywhere from which the place can be used: the same square <see cref="Reached"/> tests.</summary>
    private NavDestination ReachOf(SimContext context, EntityId place)
    {
        var at = PointOf(context, place);
        if (Options.PointTargets)
        {
            return at;
        }

        const int reach = GoodsWorld.Reach;
        return NavDestination.Rectangle(at.Context, at.X - reach, at.Z - reach, at.X + reach, at.Z + reach);
    }

    private NavPoint PointOf(SimContext context, EntityId place)
    {
        var position = context.Read(Goods.Bodies).Get(place).Position;
        return new NavPoint(Navigation.Content.Context("ground"), position.X, position.Z);
    }

    private sealed class Executor(DecisionWorld world) : IPlanExecutor<DecisionAction>
    {
        public AccessSet Access => AccessSet.Union(
            world._take.Access,
            world._cook.Access,
            world._eat.Access,
            AccessSet.Of(
                Engine.Simulation.Access.Read(world.Energy),
                Engine.Simulation.Access.Read(world.Goods.Goods.Stock),
                Engine.Simulation.Access.Read(world.Hunger.Store)));

        // A meal that did not satisfy is followed by another while one is in hand; one that did ends the plan.
        public PlanProgression OnTerminal(
            SimContext context, in ActivityNotice notice, in PlanHeader header, in DecisionAction action)
        {
            if (notice.Outcome == ActivityStatus.Completed && action.Kind == DecisionActionKind.Eat)
            {
                Interlocked.Increment(ref world.Counters.Meals);
            }

            if (notice.Outcome != ActivityStatus.Completed)
            {
                Interlocked.Increment(ref world.Counters.Invalidated);
                return PlanProgression.Invalidate;
            }

            if (action.Kind != DecisionActionKind.Eat)
            {
                return PlanProgression.Advance;
            }

            var hunger = context.Read(world.Hunger.Store).Get(notice.Actor);
            if (world.Hunger.Projector.Definition.Evaluate(hunger, context.Now) < DecisionWorld.Hungry)
            {
                return PlanProgression.Finish;
            }

            return context.Read(world.Goods.Goods.Stock).TryGet(notice.Actor, action.Good, out var held) && held > 0
                ? PlanProgression.Repeat
                : PlanProgression.Advance;
        }

        public string? Validate(SimContext context, EntityId actor, in DecisionAction action)
        {
            if (action.Kind != DecisionActionKind.Eat && !context.IsAlive(action.Place))
            {
                return "decision.gone";
            }

            if (action.Kind is DecisionActionKind.Walk)
            {
                return null;
            }

            if (action.Kind != DecisionActionKind.Eat && !world.Reached(context, actor, action.Place))
            {
                return OutOfReach;
            }

            var goods = world.Goods.Goods;
            var stock = context.Read(goods.Stock);
            switch (action.Kind)
            {
                case DecisionActionKind.Take:
                    return goods.CanTransfer.Invoke(context, new(action.Place, actor, action.Good, action.Amount, actor));
                case DecisionActionKind.Put:
                    return goods.CanTransfer.Invoke(context, new(actor, action.Place, action.Good, action.Amount, actor));
                case DecisionActionKind.Eat:
                    return stock.TryGet(actor, action.Good, out _) ? null : QuantityRejection.Insufficient;
                default:
                    var recipe = world.Recipes[action.Recipe];
                    var has = (stock.TryGet(actor, recipe.First, out var first) ? first : 0) >= recipe.FirstAmount &&
                        (stock.TryGet(actor, recipe.Second, out var second) ? second : 0) >= recipe.SecondAmount &&
                        context.Read(world.Energy).Get(action.Place).Amount >= recipe.Energy;
                    return has ? null : QuantityRejection.Insufficient;
            }
        }

        public CommitResult Start(SimContext context, EntityId actor, in DecisionAction action)
        {
            Interlocked.Increment(ref world.Counters.StepsStarted);
            return action.Kind switch
            {
                DecisionActionKind.Walk => world._walking.Start.Invoke(context, new(actor, Walk(context, in action))),
                DecisionActionKind.Take => world._taking.Start.Invoke(context, new(actor, action)),
                DecisionActionKind.Put => world._putting.Start.Invoke(context, new(actor, action)),
                DecisionActionKind.Cook => world._cooking.Start.Invoke(context, new(actor, Cook(in action))),
                _ => world._eating.Start.Invoke(context, new(actor, action)),
            };
        }

        public CommitResult Defer(SimContext context, EntityId actor, in DecisionAction action, long correlation) => action.Kind switch
        {
            DecisionActionKind.Walk => world._walkingLater.Reserve.Invoke(context, new(actor, Walk(context, in action), correlation, false)),
            DecisionActionKind.Take => world._takingLater.Reserve.Invoke(context, new(actor, action, correlation, false)),
            DecisionActionKind.Put => world._puttingLater.Reserve.Invoke(context, new(actor, action, correlation, false)),
            DecisionActionKind.Cook => world._cookingLater.Reserve.Invoke(context, new(actor, Cook(in action), correlation, false)),
            _ => world._eatingLater.Reserve.Invoke(context, new(actor, action, correlation, false)),
        };

        private MoveJob Walk(SimContext context, in DecisionAction action) =>
            new(0, world.ReachOf(context, action.Place), default, default);

        private CookJob Cook(in DecisionAction action) => new(action, world.Recipes[action.Recipe].Duration);
    }
}
