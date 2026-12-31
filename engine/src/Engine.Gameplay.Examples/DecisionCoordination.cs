using Engine.Gameplay.Activities;
using Engine.Gameplay.Coordination;
using Engine.Planning;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>
/// The optional coordination of the decision composition: a plan promises itself the stock it means to take and a
/// stove for what it means to cook. Survivors claim nothing and compete with whoever does.
/// </summary>
public sealed partial class DecisionWorld
{
    // The stove of the activity that cooks; an actor runs one at a time.
    private static readonly ClaimOwner Cooking = new(ClaimOwner.FirstGameKind, 1);

    private PlanClaims<DecisionAction, PlaceGood>? _plannedStock;
    private PlanClaims<DecisionAction, EntityId>? _plannedStoves;
    private Operation<DecisionStep, CommitResult>? _light;

    /// <summary>Claimed units of a good at a place; null unless <see cref="DecisionOptions.Claims"/>.</summary>
    public ClaimDomain<PlaceGood>? Stocked { get; private set; }

    /// <summary>Claimed stoves of a kitchen; null unless <see cref="DecisionOptions.Claims"/>.</summary>
    public ClaimDomain<EntityId>? Stoves { get; private set; }

    /// <summary>How many units claimed exceed what really lies there: what others took past a promise.</summary>
    public long Shortfall(EntityId place, string good) =>
        Stocked is null ? 0 : Clock.Setup(context => Stocked.Shortfall(context, Subject(place, Good(good))) ?? 0);

    public long Claimed(EntityId place, string good) =>
        Stocked is null ? 0 : Clock.Setup(context => Stocked.Claimed(context, Subject(place, Good(good))));

    /// <summary>Contributions an actor holds, of either kind.</summary>
    public int ClaimsOf(EntityId actor) => Stocked is null ? 0 : Clock.Setup(context =>
    {
        var stock = context.Read(Stocked.Claims);
        var stoves = context.Read(Stoves!.Claims);
        return (stock.Has(actor) ? stock.Count(actor) : 0) + (stoves.Has(actor) ? stoves.Count(actor) : 0);
    });

    public long StovesClaimed(EntityId kitchen) =>
        Stoves is null ? 0 : Clock.Setup(context => Stoves.Claimed(context, kitchen));

    private IPlanObligations<DecisionAction>[] ComposeClaims()
    {
        if (!Options.Claims)
        {
            return [];
        }

        var world = Clock.World;
        var stock = AccessSet.Of(Access.Read(Goods.Goods.Stock));
        Stocked = new ClaimDomain<PlaceGood>(world, Clock, "decision.stock-claims", stock, (context, pool) =>
            !context.IsAlive(pool.Place) ? PoolAvailability.Invalid
            : PoolAvailability.Known(
                context.Read(Goods.Goods.Stock).TryGet(pool.Place, _goodIds[pool.Good], out var amount) ? amount : 0));
        Stoves = new ClaimDomain<EntityId>(world, Clock, "decision.stoves", AccessSet.None, (context, kitchen) =>
            context.IsAlive(kitchen) ? PoolAvailability.Known(Options.Stoves) : PoolAvailability.Invalid);

        _plannedStock = new(Stocked, 1, (context, actor, actions, into) =>
        {
            if (!Coordinates(context, actor))
            {
                return;
            }

            foreach (ref readonly var action in actions)
            {
                if (action.Kind == DecisionActionKind.Take)
                {
                    into.Add(new(Subject(action.Place, action.Good), action.Amount));
                }
            }
        }, AccessSet.Of(Access.Read(Deciders)));
        _plannedStoves = new(Stoves, 1, (context, actor, actions, into) =>
        {
            if (!Coordinates(context, actor))
            {
                return;
            }

            foreach (ref readonly var action in actions)
            {
                // One stove however often the plan cooks there.
                var listed = action.Kind != DecisionActionKind.Cook;
                for (var i = 0; !listed && i < into.Count; i++)
                {
                    listed = into[i].Pool == action.Place;
                }

                if (!listed)
                {
                    into.Add(new(action.Place, 1));
                }
            }
        }, AccessSet.Of(Access.Read(Deciders)));
        return [_plannedStock, _plannedStoves];
    }

    private bool Coordinates(SimContext context, EntityId actor) =>
        context.Read(Deciders).TryGet(actor, out var decider) && !decider.Settlement.IsNone;

    // Using what was promised ends that much of the promise, in the same scope.
    private void Redeem(SimContext context, DecisionStep step)
    {
        if (Stocked is not null && Plans.TryRead(context, step.Actor, out var plan) &&
            Stocked.TryFind(
                context, step.Actor, Subject(step.Action.Place, step.Action.Good), _plannedStock!.Owner(plan.Revision), out var token))
        {
            Stocked.TryReduce(context, token, step.Action.Amount);
        }
    }

    // The stove passes from the plan to the cooking activity; a plan that has none left asks for one.
    private ActivityDefinition<CookJob> Lit(ActivityDefinition<CookJob> fallback)
    {
        if (Stoves is null)
        {
            return fallback;
        }

        _light = Composed.Atomic<DecisionStep>(
            "decision.light",
            AccessSet.Union(Stoves.WriteAccess, Plans.ReadAccess),
            (context, step) =>
            {
                Plans.TryRead(context, step.Actor, out var plan);
                var refused = Stoves.TryFind(
                    context, step.Actor, step.Action.Place, _plannedStoves!.Owner(plan.Revision), out var token)
                    ? Stoves.Transfer(context, token, Cooking, out _)
                    : Stoves.TryAcquire(context, new(step.Actor, Cooking), new(step.Action.Place, 1), out _);
                return refused is null ? Decision.Commit : Decision.Reject(refused);
            });
        return Activity.Define<CookJob>("decision.cooking", body => body.Holding(
            _light,
            static (actor, job) => new DecisionStep(actor, job.Action),
            Stoves.ReleaseScope,
            static (actor, _) => new ClaimScope(actor, Cooking),
            held => held
                .Wait(static (_, job) => job.Duration)
                .Command(_cook, static (actor, job) => new DecisionStep(actor, job.Action))));
    }
}
