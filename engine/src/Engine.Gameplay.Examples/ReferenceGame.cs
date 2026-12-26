using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>Both reference compositions in one coordinated world, with their discovery catalog.</summary>
public sealed class ReferenceGame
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

        Clock = new SimulationWorld().Coordinate();
        Synthesis = new FarmSynthesis(Clock, Resources, recipes);
        Light = new SurvivalLight(Clock, Resources, lights, SimulationDuration.FromSeconds(1));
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

    public CapabilityCatalog Capabilities { get; }

    /// <summary>
    /// Instantiates a synthesizer: its reservoirs first, then the capability, which validates them. A refusal
    /// throws and creates nothing.
    /// </summary>
    public EntityId SpawnMachine(long energy, long material, long capacity = 1_000) => Clock.Setup(context =>
    {
        var recipeId = Synthesis.Recipes.IdOf("fertilizer");
        var recipe = Synthesis.Recipes[recipeId];
        var id = context.CreateEntity();
        context.Write(Synthesis.Energy).Add(id, new Reservoir(recipe.Energy, energy, capacity));
        context.Write(Synthesis.Material).Add(id, new Reservoir(recipe.Material, material, capacity));
        context.Write(Synthesis.Product).Add(id, new Reservoir(recipe.Product, 0, capacity));
        Synthesis.Attach.Invoke(context, new AttachSynthesizer(id, recipeId));
        return id;
    });

    /// <summary>A light item with its own battery, held by nobody and switched off.</summary>
    public EntityId SpawnTorch(long charge, long capacity = 1_000) => Clock.Setup(context =>
    {
        var lightId = Light.Lights.IdOf("torch");
        var id = context.CreateEntity();
        context.Write(Light.Flashlights).Add(id, new Flashlight(lightId, false));
        context.Write(Light.Battery).Add(id, new Reservoir(Light.Lights[lightId].Battery, charge, capacity));
        return id;
    });

    public EntityId SpawnCharacter() => Clock.Setup(context => context.CreateEntity());
}
