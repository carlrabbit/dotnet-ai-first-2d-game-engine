using Engine.Gameplay.Items;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>Both reference compositions in one coordinated world, with their discovery catalog.</summary>
public sealed class ReferenceGame : IPersistentGame
{
    public ReferenceGame()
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
        var lights = new DefinitionCatalog<LightDefinition>(
            [new("torch", Resources.IdOf("charge"), 2)],
            light => LightDefinition.Validate(light, Resources));

        Lights = lights;
        Clock = new SimulationWorld().Coordinate();
        Synthesis = new FarmSynthesis(Clock, Resources, recipes);
        Items = new Inventory(Clock.World);
        Light = new SurvivalLight(Clock, Resources, lights, SimulationDuration.FromSeconds(1), Items);
        Capabilities = CapabilityCatalog.Create(catalog =>
        {
            Synthesis.Describe(catalog);
            Light.Describe(catalog);
        });
    }

    public SimulationCoordinator Clock { get; }

    public DefinitionCatalog<ResourceDefinition> Resources { get; }

    public FarmSynthesis Synthesis { get; }

    public SurvivalLight Light { get; }

    public Inventory Items { get; }

    public CapabilityCatalog Capabilities { get; }

    public DefinitionCatalog<LightDefinition> Lights { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Definitions("resources", Resources);
        save.Definitions("lights", Lights);
        Synthesis.Declare(save);
        Items.Declare(save);
        Light.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    /// <summary>
    /// Instantiates a synthesizer: the entity, its reservoirs for the reference recipe's resources and the
    /// capability, in the one atomic scope of the setup. A refused attachment or an invalid quantity throws
    /// <c>setup.rejected</c> and creates nothing; an id is returned only once all of it is committed.
    /// </summary>
    /// <param name="energy">Initial energy.</param>
    /// <param name="material">Initial material.</param>
    /// <param name="capacity">Capacity of each reservoir.</param>
    /// <param name="recipe">The recipe to attach; the reference recipe when absent.</param>
    public EntityId SpawnMachine(
        long energy,
        long material,
        long capacity = 1_000,
        DefinitionId<RecipeDefinition>? recipe = null) => Clock.Setup(context =>
    {
        var reference = Synthesis.Recipes.IdOf("fertilizer");

        // The selected recipe decides the reservoirs; an unknown one is refused by the attachment below.
        var inputs = Synthesis.Recipes.TryGet(recipe ?? reference, out var selected) ? selected : Synthesis.Recipes[reference];
        var id = context.CreateEntity();
        context.Write(Synthesis.Energy).Add(id, new Reservoir(inputs.Energy, energy, capacity));
        context.Write(Synthesis.Material).Add(id, new Reservoir(inputs.Material, material, capacity));
        context.Write(Synthesis.Product).Add(id, new Reservoir(inputs.Product, 0, capacity));
        context.Atomic(new AttachSynthesizer(id, recipe ?? reference), (scope, attach) =>
        {
            var attached = Synthesis.Attach.Invoke(scope, attach);
            return attached.Succeeded() ? Decision.Commit : Decision.Reject(attached.Reason!);
        });
        return id;
    });

    /// <summary>
    /// A light item with its own battery, held by nobody and switched off. Atomic like
    /// <see cref="SpawnMachine"/>.
    /// </summary>
    public EntityId SpawnTorch(long charge, long capacity = 1_000) => Clock.Setup(context =>
    {
        var lightId = Light.Lights.IdOf("torch");
        var id = context.CreateEntity();
        context.Write(Light.Flashlights).Add(id, new Flashlight(lightId, false));
        context.Write(Light.Battery).Add(id, new Reservoir(Light.Lights[lightId].Battery, charge, capacity));
        Items.Initialize(context, id, new Item(0, SurvivalLight.HandBit));
        return id;
    });

    /// <summary>A character with a hand and nothing else.</summary>
    public EntityId SpawnCharacter() => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        Items.Initialize(context, id, container: new Container(0, SurvivalLight.HandBit));
        return id;
    });
}
