using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>
/// Both reference activities in one coordinated world, in two execution groups that touch disjoint stores.
/// The order of composition matters: groups first, then domains that notify them, then activities, then seal.
/// </summary>
public sealed class ActivityWorld : IPersistentGame
{
    public ActivityWorld()
    {
        Resources = new DefinitionCatalog<ResourceDefinition>(
        [
            new("charge", "mWh"),
            new("biomass", "g"),
            new("fertilizer", "g"),
        ]);
        var recipes = new DefinitionCatalog<RecipeDefinition>(
            [
                new(
                    "fertilizer",
                    Resources.IdOf("charge"),
                    40,
                    Resources.IdOf("biomass"),
                    10,
                    Resources.IdOf("fertilizer"),
                    5,
                    SimulationDuration.FromSeconds(3)),
            ],
            recipe => RecipeDefinition.Validate(recipe, Resources));

        Clock = new SimulationWorld().Coordinate();
        Runtime = new ActivityRuntime(Clock);
        var construction = Runtime.AddGroup("construction");
        var synthesis = Runtime.AddGroup("synthesis");

        Barricades = new Construction(Clock.World);
        Receipts = new SynthesisReceipts(Clock.World, synthesis.Notifier);
        Synthesis = new FarmSynthesis(Clock, Resources, recipes, Receipts);
        Farm = new Fertilizing(Synthesis, Receipts);

        Build = construction.Add(Barricades.Definition);
        Fertilize = synthesis.Add(Farm.Definition);
        Runtime.Seal();
    }

    public SimulationCoordinator Clock { get; }

    public ActivityRuntime Runtime { get; }

    public DefinitionCatalog<ResourceDefinition> Resources { get; }

    public Construction Barricades { get; }

    public FarmSynthesis Synthesis { get; }

    public SynthesisReceipts Receipts { get; }

    public Fertilizing Farm { get; }

    public Activity<BarricadeJob> Build { get; }

    public Activity<FertilizeJob> Fertilize { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Definitions("resources", Resources);
        Runtime.Declare(save);
        Barricades.Declare(save);
        Receipts.Declare(save);
        Synthesis.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public EntityId SpawnSite(int required) => Clock.Setup(context =>
    {
        var site = context.CreateEntity();
        context.Write(Barricades.Sites).Add(site, new BarricadeSite(required, 0, default, default));
        return site;
    });

    public EntityId SpawnWorker() => Clock.Setup(context => context.CreateEntity());

    /// <summary>A character that can carry material and product.</summary>
    public EntityId SpawnFarmer(long capacity = 1_000) => Clock.Setup(context =>
    {
        var farmer = context.CreateEntity();
        context.Write(Synthesis.Material).Add(farmer, new Reservoir(Resources.IdOf("biomass"), 0, capacity));
        context.Write(Synthesis.Product).Add(farmer, new Reservoir(Resources.IdOf("fertilizer"), 0, capacity));
        return farmer;
    });

    public EntityId SpawnDepot(long material, long capacity = long.MaxValue) => Clock.Setup(context =>
    {
        var depot = context.CreateEntity();
        context.Write(Synthesis.Material).Add(depot, new Reservoir(Resources.IdOf("biomass"), material, capacity));
        return depot;
    });

    public EntityId SpawnMachine(long energy, long material, long capacity = 1_000) => Clock.Setup(context =>
    {
        var recipeId = Synthesis.Recipes.IdOf("fertilizer");
        var recipe = Synthesis.Recipes[recipeId];
        var machine = context.CreateEntity();
        context.Write(Synthesis.Energy).Add(machine, new Reservoir(recipe.Energy, energy, capacity));
        context.Write(Synthesis.Material).Add(machine, new Reservoir(recipe.Material, material, capacity));
        context.Write(Synthesis.Product).Add(machine, new Reservoir(recipe.Product, 0, capacity));
        context.Write(Synthesis.Synthesizers).Add(machine, new Synthesizer(recipeId, default, SynthesisOutcome.None, 0));
        return machine;
    });
}
