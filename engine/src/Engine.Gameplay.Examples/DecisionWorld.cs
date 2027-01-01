using Engine.Gameplay.Coordination;
using System.Text.Json;
using Engine.Gameplay.Activities;
using Engine.Gameplay.Items;
using Engine.Gameplay.Needs;
using Engine.Gameplay.Perception;
using Engine.Navigation;
using Engine.Planning;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

public readonly record struct DecisionPlace(bool Kitchen);

/// <summary>What an actor is by role: the kitchen it may use, the pantry it works for, its settlement.</summary>
public readonly record struct Decider(EntityId Kitchen, EntityId Pantry, EntityId Settlement);

public readonly record struct PlanIntent(DecisionGoal Goal);

public readonly record struct Zombie(int Index);

/// <param name="Good">The position of the definition in the goods catalog: an endpoint is limited to 16 bytes.</param>
public readonly record struct PlaceGood(EntityId Place, int Good);

public readonly record struct StockFact(long Amount) : IComparable<StockFact>
{
    public int CompareTo(StockFact other) => Amount.CompareTo(other.Amount);
}

public readonly record struct DecisionStep(EntityId Actor, DecisionAction Action);

public readonly record struct CookJob(DecisionAction Action, SimulationDuration Duration);

/// <summary>Why an actor is asked to think again.</summary>
public static class ReconsiderReason
{
    public const ulong Idle = 1;
    public const ulong Urgent = 2;
    public const ulong PlanEnded = 4;
    public const ulong Observed = 8;
    public const ulong Retry = 16;
}

/// <param name="Strategy">How every evaluation searches.</param>
/// <param name="Staged">Evaluate in one stage and commit in a later one, through a bounded handoff.</param>
/// <param name="Leases">Evaluators that may work at once.</param>
public sealed record DecisionOptions(
    SearchStrategy Strategy = SearchStrategy.BestFirst, bool Staged = false, int Leases = 1, bool Bound = false)
{
    /// <summary>Authored in addition to <see cref="DecisionContent.Recipes"/>.</summary>
    public IReadOnlyList<RecipeText> MoreRecipes { get; init; } = [];

    /// <summary>
    /// Called inside each staged execution, while it holds its lease or its slot. For injecting slow or failing
    /// work when verifying the handoff.
    /// </summary>
    public Action<DecisionStage, EntityId>? Probe { get; init; }

    /// <summary>Whether the world asks by itself when idle or hungry. Off, only explicit asks and plan ends do.</summary>
    public bool Triggers { get; init; } = true;

    /// <summary>Plans claim the stock they mean to take and a stove for what they mean to cook.</summary>
    public bool Claims { get; init; }

    /// <summary>Stoves of each kitchen, when claimed.</summary>
    public int Stoves { get; init; } = 1;

    /// <summary>Actors are solid to each other.</summary>
    public bool Collisions { get; init; }

    /// <summary>Name of the locomotion strategy: direct, sampling, keeping, boundary or searching.</summary>
    public string Locomotion { get; init; } = "direct";

    /// <summary>Diagnostic: walk to the place's own point instead of anywhere it can be used from.</summary>
    public bool PointTargets { get; init; }
}

/// <summary>Cumulative evidence of the evaluations of one world.</summary>
public sealed class DecisionCounters
{
    public long Evaluations;
    public long Found;
    public long Accepted;
    public long Deferred;
    public long Refused;
    public long Obsolete;
    /// <summary>No plan, and knowledge and search were enough to say there is none.</summary>
    public long NoPlan;

    /// <summary>No plan, but something relevant was unknown or left unexplored.</summary>
    public long Inconclusive;
    public long Expansions;
    public long Attempts;
    public long RouteQueries;
    public long Facts;
    public long Duplicates;
    public long Overflows;
    public long StepsStarted;

    /// <summary>Meals eaten and, by position in the goods catalog, what cooking used and made.</summary>
    public long Meals;
    public long[] Consumed { get; } = new long[64];
    public long[] Produced { get; } = new long[64];

    /// <summary>Plans that ended because a step did not complete.</summary>
    public long Invalidated;

    /// <summary>Times a zombie was sent somewhere new.</summary>
    public long Redirects;

    /// <summary>Lifecycle notices delivered to the one consumer of the composition.</summary>
    public long Notices;

    /// <summary>Staged slots handed out, and results consumed.</summary>
    public long Dispatched;
    public long Taken;

    /// <summary>Slots that offered nothing; their actors stay wanting and are dispatched again later.</summary>
    public long Retried;

    /// <summary>Evaluations that found no free evaluator; the lanes are meant to keep this at zero.</summary>
    public long LeaseRefusals;

    public int EvaluatorsBusy;
    public int EvaluatorHighWater;
}

internal readonly record struct StagedHeader(EntityId Actor, long Stamp, DecisionGoal Goal, long Asked);

/// <summary>The reasons an actor waits to be evaluated for; <paramref name="Asked"/> rises with every ask.</summary>
public readonly record struct Want(ulong Reasons, long Asked);

/// <summary>The two halves of a staged decision.</summary>
public enum DecisionStage
{
    Evaluate,
    Apply,
}

internal readonly record struct ProduceRequest(SlotTicket Ticket, EntityId Actor);

/// <summary>
/// The compact decision composition: clones and survivors decide what to fetch, cook, eat and supply from what
/// each knows, and carry it out by real movement, stock transfers, energy use and hunger. Zombies only perceive
/// and move: they have no plan and no search workspace.
/// </summary>
public sealed partial class DecisionWorld : IPersistentGame
{
    public const byte Seen = 2;
    public const double Hungry = 20;
    public const double Starving = 60;
    public const double MealNutrition = 60;
    public const long SupplyTarget = 2;
    public const int Batch = 64;

    private readonly List<EntityId> _deciders = [];
    private readonly List<EntityId> _zombies = [];
    private readonly DefinitionId<ResourceDefinition> _energy;
    private readonly DefinitionId<GoodsDefinition>[] _goodIds;

    // The staged composition only: where the dispatcher's next round begins, and what is empty between instants.
    private readonly List<Store> _scratch = [];
    private ComponentStore<int>? _cursor;
    private EntityId _dispatcher;

    public DecisionWorld(DecisionOptions? options = null)
    {
        Options = options ?? new DecisionOptions();
        Goods = new GoodsWorld(GoodsModules.Standard.Append(DecisionContent.Goods));
        _energy = Goods.Resources.IdOf("charge");
        _goodIds = [.. Goods.Catalog.Ids];
        Recipes = new DefinitionCatalog<DecisionRecipe>(
            DecisionContent.Recipes.Concat(Options.MoreRecipes).Select(Recipe),
            recipe => DecisionRecipe.Validate(recipe, Goods.Catalog));
        ByOutput = new(Recipes, recipe => recipe.Output);

        Clock = Goods.Clock;
        var world = Clock.World;
        Places = world.RegisterComponent<DecisionPlace>("decision.places");
        Deciders = world.RegisterComponent<Decider>("decision.deciders");
        Intents = world.RegisterComponent<PlanIntent>("decision.intents");
        Zombies = world.RegisterComponent<Zombie>("decision.zombies");
        Wanting = world.RegisterComponent<Want>("decision.wanting");
        Chasing = world.RegisterComponent<NavPoint>("decision.chasing");
        Energy = Reservoir.Register(world, "decision.energy");
        Personal = world.RegisterRelationship<EntityId, PlaceGood, Known<StockFact>>(
            "decision.knows", EndpointPolicy.Live, EndpointPolicy.Domain);
        Shared = world.RegisterRelationship<EntityId, PlaceGood, Known<StockFact>>(
            "decision.settlement-knows", EndpointPolicy.Live, EndpointPolicy.Domain);
        Members = world.RegisterRelationship<EntityId, EntityId, Membership>(
            "decision.member-of", EndpointPolicy.Live, EndpointPolicy.Live);
        Appetites = new DefinitionCatalog<AppetiteDefinition>([new("steady", 0.05, 1)], HungerNeed.Validate);
        Hunger = new(world, new HungerNeed(Appetites));

        Navigation = NavigationService.Compose(
            world,
            LoadTerrain(),
            Goods.Bodies,
            [new NavigationProfile { Name = "walker", Domains = ["land"], Radius = 30, ObstructionRole = "movement" }],
            new NavigationOptions(8));
        Runtime = new ActivityRuntime(Clock);
        Group = Runtime.AddGroup("decision");
        var sampling = new SamplingLocomotion();
        Movement = MovementService.Compose(
            Navigation,
            Clock,
            SimulationDuration.FromMilliseconds(100),
            [
                new MovementPolicy
                {
                    Name = "walk", Profile = "walker", Speed = 200, Locomotion = Options.Locomotion,
                    // Among solid actors a way can stay shut; the walk then fails and the actor thinks again.
                    BlockedTolerance = Options.Collisions ? SimulationDuration.FromSeconds(10) : null,
                },
            ],
            new MovementOptions
            {
                Locomotions =
                [
                    sampling, new GapKeeping("keeping", sampling), new BoundaryLocomotion(),
                    new SearchingLocomotion("searching", sampling),
                ],
            },
            [Group]);
        Reconsider = new CoalescedRequests(Clock, "decision.reconsider", SimulationDuration.FromMilliseconds(100));

        var obligations = ComposeClaims();
        Plans = new PlanStore<DecisionAction>(world, "decision", obligations);
        DefineActivities();
        Commitment = new PlanCommitment<DecisionAction>(Plans, Runtime, new Executor(this));
        Group.Observe(DefineProgress);
        Runtime.Seal();
        ComposeDeciding();
    }

    public DecisionOptions Options { get; }

    public DecisionCounters Counters { get; } = new();

    public GoodsWorld Goods { get; }

    public SimulationCoordinator Clock { get; }

    public DefinitionCatalog<DecisionRecipe> Recipes { get; }

    public DefinitionIndex<DecisionRecipe, DefinitionId<GoodsDefinition>> ByOutput { get; }

    public DefinitionCatalog<AppetiteDefinition> Appetites { get; }

    public Need<HungerState, HungerPace, Nutrition> Hunger { get; }

    public NavigationService Navigation { get; }

    public MovementService Movement { get; }

    public ActivityRuntime Runtime { get; }

    public ActivityGroup Group { get; }

    public CoalescedRequests Reconsider { get; }

    public PlanStore<DecisionAction> Plans { get; }

    public PlanCommitment<DecisionAction> Commitment { get; }

    public ComponentStore<DecisionPlace> Places { get; }

    public ComponentStore<Decider> Deciders { get; }

    public ComponentStore<PlanIntent> Intents { get; }

    public ComponentStore<Zombie> Zombies { get; }

    public ComponentStore<Want> Wanting { get; }

    /// <summary>Where a zombie was last sent.</summary>
    public ComponentStore<NavPoint> Chasing { get; }

    public ComponentStore<Reservoir> Energy { get; }

    public RelationshipStore<EntityId, PlaceGood, Known<StockFact>> Personal { get; }

    public RelationshipStore<EntityId, PlaceGood, Known<StockFact>> Shared { get; }

    public RelationshipStore<EntityId, EntityId, Membership> Members { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        Goods.Declare(save);
        save.Definitions("recipes", Recipes);
        save.Definitions("appetites", Appetites);

        save.Saved(Places);
        save.Saved(Deciders);
        save.Saved(Intents);
        save.Saved(Zombies);
        save.Saved(Wanting);
        save.Saved(Chasing);
        save.Saved(Energy);
        save.Saved(Personal);
        save.Saved(Shared);
        save.Saved(Members);

        // A good is named by its position in the goods catalog where an endpoint has no room for its id.
        save.Names("decision.goods", [.. _goodIds.Select(id => Goods.Catalog[id].Name)]);
        save.Reference<PlaceGood>(nameof(PlaceGood.Good), "decision.goods");

        Hunger.Declare(save);
        Navigation.Declare(save);
        Movement.Declare(save);
        Runtime.Declare(save);
        Reconsider.Declare(save);
        Plans.Declare(save, Runtime);
        Stocked?.Declare(save);
        Stoves?.Declare(save);
        if (_cursor is not null)
        {
            save.Saved(_cursor);
            foreach (var store in _scratch)
            {
                save.Scratch(store);
            }
        }
    }

    /// <summary>Refills the lists and finds the dispatcher again.</summary>
    public void AfterLoad(SimContext context)
    {
        _deciders.Clear();
        foreach (var actor in context.Read(Deciders))
        {
            _deciders.Add(actor);
        }

        var zombies = context.Read(Zombies);
        var ordered = new SortedList<int, EntityId>();
        foreach (var zombie in zombies)
        {
            ordered.Add(zombies.Get(zombie).Index, zombie);
        }

        _zombies.Clear();
        _zombies.AddRange(ordered.Values);
        _dispatcher = default;
        if (_cursor is not null)
        {
            foreach (var id in context.Read(_cursor))
            {
                _dispatcher = id;
            }
        }
    }

    public DefinitionId<GoodsDefinition> Good(string name) => Goods.Id(name);

    /// <summary>What cooking used and made of a good.</summary>
    public (long Consumed, long Produced) Tallied(string good)
    {
        var index = Array.IndexOf(_goodIds, Good(good));
        return (Counters.Consumed[index], Counters.Produced[index]);
    }

    public IReadOnlyList<EntityId> Actors => _deciders;

    private PlaceGood Subject(EntityId place, DefinitionId<GoodsDefinition> good) => new(place, Array.IndexOf(_goodIds, good));

    public AdvanceResult Run(double seconds) =>
        Clock.AdvanceBy(SimulationDuration.FromMicroseconds((long)(seconds * 1e6)));

    public EntityId SpawnSettlement() => Clock.Setup(context => context.CreateEntity());

    public EntityId SpawnPlace(int x, int z, bool kitchen = false, long energy = 1_000) => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        Goods.Items.Initialize(context, id, container: new Container(GoodsCategory.All));
        context.Write(Goods.Bodies).Add(id, Goods.Body("crate", x, z));
        context.Write(Places).Add(id, new DecisionPlace(kitchen));
        if (kitchen)
        {
            context.Write(Energy).Add(id, new Reservoir(_energy, energy, long.MaxValue));
        }

        return id;
    });

    /// <summary>A clone belongs to a settlement, may cook at its kitchen and supplies its pantry.</summary>
    public EntityId SpawnClone(
        int x, int z, EntityId settlement, EntityId kitchen, EntityId pantry = default, double hunger = 30) =>
        Spawn(x, z, new Decider(kitchen, pantry, settlement), hunger);

    /// <summary>A survivor knows only what it has seen itself and cooks nothing.</summary>
    public EntityId SpawnSurvivor(int x, int z, double hunger = 30) => Spawn(x, z, default, hunger);

    public EntityId SpawnZombie(int x, int z)
    {
        var id = Goods.SpawnPerson(x, z);
        Clock.Setup(context =>
        {
            context.Write(Navigation.Members).Add(id, Navigation.Actor(Navigation.Content.Context("ground")));
            context.Write(Movement.Interactions).Add(id, Passing());
            context.Write(Zombies).Add(id, new Zombie(_zombies.Count));
            context.Write(Chasing).Add(id, new NavPoint(Navigation.Content.Context("ground"), -1_000, -1_000));
            return true;
        });
        _zombies.Add(id);
        return id;
    }

    /// <summary>Sets what really lies at a holder.</summary>
    public void Put(EntityId holder, string good, long amount)
    {
        var result = Clock.Execute(Goods.Goods.Produce, new StockChange<GoodsDefinition>(holder, Good(good), amount));
        if (!result.IsCommitted)
        {
            throw new SimulationException("decision.stock", result.Reason!);
        }
    }

    public long Amount(EntityId holder, string good) => Clock.Setup(context =>
        context.Read(Goods.Goods.Stock).TryGet(holder, Good(good), out var amount) ? amount : 0);

    /// <summary>Gives a member of a settlement, or the settlement, a report of what was at a place.</summary>
    public void Report(EntityId recipient, EntityId place, string good, long amount) => Clock.Setup(context =>
    {
        var fact = new Known<StockFact>(new(amount), context.Now, Seen, KnowledgePresence.Present);
        var store = context.Read(Deciders).Has(recipient) ? Personal : Shared;
        return Knowledge.Acquire(context, store, recipient, Subject(place, Good(good)), in fact);
    });

    public void Ask(EntityId actor, ulong reasons = ReconsiderReason.Idle) =>
        Clock.Setup(context => Reconsider.Request(context, actor, reasons, context.Now));

    public PlanHeader Plan(EntityId actor) => Clock.Setup(context =>
    {
        Plans.TryRead(context, actor, out var header);
        return header;
    });

    public DecisionAction[] Remaining(EntityId actor)
    {
        var plan = Clock.Execute(Plans.Inspect, actor);
        return plan is null ? [] : [.. plan.Actions.Skip(plan.Header.Cursor)];
    }

    public double HungerOf(EntityId actor) => Clock.Execute(Hunger.Read, new NeedQuery(actor)).Deprivation;

    private ActorInteraction Passing() =>
        Movement.Interaction(30, "movement", collides: Options.Collisions ? SpatialReader.AllCategories : 0);

    private EntityId Spawn(int x, int z, Decider decider, double hunger)
    {
        // The first actor of a new game brings the dispatcher of the staged decisions with it.
        if (_cursor is { } cursor && _dispatcher.IsNone)
        {
            _dispatcher = Clock.Setup(context =>
            {
                var created = context.CreateEntity();
                context.Write(cursor).Add(created, 0);
                return created;
            });
        }

        var id = Goods.SpawnPerson(x, z);
        Clock.Setup(context =>
        {
            context.Write(Navigation.Members).Add(id, Navigation.Actor(Navigation.Content.Context("ground")));
            context.Write(Movement.Interactions).Add(id, Passing());
            context.Write(Deciders).Add(id, decider);
            context.Write(Hunger.Store).Add(id, new HungerState(Appetites.IdOf("steady"), hunger, 1, context.Now));
            Plans.Prepare(context, id, 8);
            if (!decider.Settlement.IsNone)
            {
                context.Write(Members).Add(id, decider.Settlement, new Membership(0));
            }

            return true;
        });
        _deciders.Add(id);
        return id;
    }

    private DecisionRecipe Recipe(RecipeText text) => new(
        text.Name,
        Goods.Id(text.Output),
        text.OutputAmount,
        text.First is null ? default : Goods.Id(text.First),
        text.FirstAmount,
        text.Second is null ? default : Goods.Id(text.Second),
        text.SecondAmount,
        text.Energy,
        SimulationDuration.FromMilliseconds(text.Milliseconds));

    // A 60 m square; anything authored outside it cannot be walked to.
    private static TerrainContent LoadTerrain()
    {
        var manifest = new
        {
            schemaVersion = 2,
            definitions = Array.Empty<object>(),
            placements = Array.Empty<object>(),
            contexts = new[] { "ground" },
            materials = Array.Empty<object>(),
            restrictions = Array.Empty<object>(),
            connections = Array.Empty<object>(),
            navigationDomains = new[]
            {
                new
                {
                    id = "land",
                    context = "ground",
                    polygons = new[]
                    {
                        new
                        {
                            outer = new[] { new { x = 0, z = 0 }, new { x = 6000, z = 0 }, new { x = 6000, z = 6000 }, new { x = 0, z = 6000 } },
                            holes = Array.Empty<object>(),
                        },
                    },
                },
            },
        };
        var path = Path.Combine(Path.GetTempPath(), $"decision-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(manifest));
        try
        {
            return TerrainContent.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
