using Engine.Gameplay.Items;
using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Farm-Punk production over the inventory: a selected recipe's machine, output packed into stock, and clones who
// act on what their settlement knows while the depot's real stock decides. Illustrative numbers only.

public readonly record struct DepotId(EntityId Entity);

/// <summary>How many sacks were seen at a depot.</summary>
public readonly record struct SackFact(long Sacks) : IComparable<SackFact>
{
    public int CompareTo(SackFact other) => Sacks.CompareTo(other.Sacks);

    public static bool operator <(SackFact left, SackFact right) => left.CompareTo(right) < 0;

    public static bool operator >(SackFact left, SackFact right) => left.CompareTo(right) > 0;

    public static bool operator <=(SackFact left, SackFact right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SackFact left, SackFact right) => left.CompareTo(right) >= 0;
}

public readonly record struct DepotReport(EntityId Observer, EntityId Settlement, EntityId Depot);

public readonly record struct SackQuestion(EntityId Member, EntityId Depot);

public sealed class FarmHomestead : IPersistentGame
{
    public const long SackGrams = 5;

    public FarmHomestead(GoodsWorld goods)
    {
        ArgumentNullException.ThrowIfNull(goods);
        Goods = goods;
        var resources = goods.Resources;
        var recipes = new DefinitionCatalog<RecipeDefinition>(
            [
                new("fertilizer", resources.IdOf("charge"), 40, resources.IdOf("biomass"), 10, resources.IdOf("fertilizer"), 5, SimulationDuration.FromSeconds(3)),
                new("feed", resources.IdOf("charge"), 10, resources.IdOf("grain"), 20, resources.IdOf("feed"), 8, SimulationDuration.FromSeconds(2)),
            ],
            recipe => RecipeDefinition.Validate(recipe, resources));
        Synthesis = new FarmSynthesis(goods.Clock, resources, recipes, reservoirs: goods.Reservoirs);

        var world = goods.Clock.World;
        Members = world.RegisterRelationship<EntityId, EntityId, Membership>("farm.member-of", EndpointPolicy.Live, EndpointPolicy.Live);
        Known = world.RegisterRelationship<EntityId, DepotId, Known<SackFact>>("farm.depot-knowledge", EndpointPolicy.Live, EndpointPolicy.Domain);

        SpawnMachine = Spawning.Define<(DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit)>(
            "farm.spawn-machine",
            new InitializationPart<(DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit)>(
                "holder", goods.Items.ChangeAccess, (context, id, args) =>
                {
                    goods.Items.Initialize(context, id, container: new Container(GoodsCategory.Material), limit: args.CarryLimit);
                    return null;
                }),
            new InitializationPart<(DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit)>(
                "reservoirs",
                AccessSet.Of(Access.Structure(Synthesis.Energy), Access.Structure(Synthesis.Material), Access.Structure(Synthesis.Product)),
                Reservoirs,
                "holder"),
            new InitializationPart<(DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit)>(
                "synthesizer", Synthesis.Attach.Access, (context, id, args) =>
                {
                    var attached = Synthesis.Attach.Invoke(context, new AttachSynthesizer(id, args.Recipe));
                    return attached.Succeeded() ? null : attached.Reason;
                }, "reservoirs"));

        var sack = goods.Id("fertilizer-sack");
        Pack = Composed.Atomic<(EntityId Machine, long Sacks, EntityId Actor)>(
            "farm.pack",
            AccessSet.Union(goods.Goods.Produce.Access, goods.Reservoirs.FeasibilityAccess(Synthesis.Product), AccessSet.Of(Access.Write(Synthesis.Product))),
            (context, args) =>
            {
                if (args.Sacks < 0 || args.Sacks > long.MaxValue / SackGrams)
                {
                    return Decision.Reject(InventoryRejection.Amount);
                }

                var consume = _consumeProduct!.Invoke(context, new QuantityChange(args.Machine, resources.IdOf("fertilizer"), args.Sacks * SackGrams));
                if (!consume.Succeeded())
                {
                    return Decision.Reject(consume.Reason!);
                }

                var packed = goods.Goods.Produce.Invoke(context, new StockChange<GoodsDefinition>(args.Machine, sack, args.Sacks, args.Actor));
                return packed.Succeeded() ? Decision.Commit : Decision.Reject(packed.Reason!);
            });
        _consumeProduct = goods.Reservoirs.Consume("product.consume", Synthesis.Product);

        Report = Composed.Atomic<DepotReport>(
            "farm.report-depot",
            AccessSet.Union(goods.Goods.ReadAccess, AccessSet.Of(Access.Structure(Known), Access.Read(Members))),
            (context, report) =>
            {
                var observed = new Known<SackFact>(
                    new(goods.Goods.Amount(context, report.Depot, sack)), context.Now, 1, KnowledgePresence.Present);
                var outcome = Knowledge.Contribute(context, Known, Members, report.Observer, report.Settlement, new DepotId(report.Depot), observed);
                return outcome == Acquisition.NotMember ? Decision.Reject("farm.not-a-member") : Decision.Commit;
            });
        KnownSacks = Operation.Define<SackQuestion, long?>(
            "farm.known-sacks",
            AccessSet.Of(Access.Read(Members), Access.Read(Known)),
            (context, question) =>
            {
                var known = context.Read(Known);
                foreach (var membership in context.Read(Members).From(question.Member))
                {
                    if (known.TryGet(membership.Target, new DepotId(question.Depot), out var fact))
                    {
                        return fact.Fact.Sacks;
                    }
                }

                return null;
            });
    }

    private Operation<QuantityChange, CommitResult>? _consumeProduct;

    public SimulationCoordinator Clock => Goods.Clock;

    /// <summary>The goods world the homestead stands in, its synthesis and what its clones know.</summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        Goods.Declare(save);
        Synthesis.Declare(save);
        save.Saved(Members);
        save.Saved(Known);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public GoodsWorld Goods { get; }

    public FarmSynthesis Synthesis { get; }

    public RelationshipStore<EntityId, EntityId, Membership> Members { get; }

    public RelationshipStore<EntityId, DepotId, Known<SackFact>> Known { get; }

    public Operation<(DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit), Created> SpawnMachine { get; }

    /// <summary>The authored transformation of loose fertilizer into sacks of stock, conserving grams.</summary>
    public Operation<(EntityId Machine, long Sacks, EntityId Actor), CommitResult> Pack { get; }

    public Operation<DepotReport, CommitResult> Report { get; }

    /// <summary>What the member's settlement last saw; it authorizes nothing.</summary>
    public Operation<SackQuestion, long?> KnownSacks { get; }

    private string? Reservoirs(SimContext context, EntityId id, (DefinitionId<RecipeDefinition> Recipe, long Energy, long Material, long CarryLimit) args)
    {
        if (!Synthesis.Recipes.TryGet(args.Recipe, out var recipe))
        {
            return SynthesisRejection.UnknownRecipe;
        }

        var reservoirs = Goods.Reservoirs;
        return reservoirs.Initialize(context, Synthesis.Energy, id, new Reservoir(recipe.Energy, args.Energy, 1_000))
            ?? reservoirs.Initialize(context, Synthesis.Material, id, new Reservoir(recipe.Material, args.Material, 1_000))
            ?? reservoirs.Initialize(context, Synthesis.Product, id, new Reservoir(recipe.Product, 0, 1_000));
    }
}
