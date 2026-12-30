using Engine.Gameplay;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>Up to two inputs make one output at a kitchen. No input and no energy are both allowed.</summary>
public sealed record DecisionRecipe(
    string Name,
    DefinitionId<GoodsDefinition> Output,
    int OutputAmount,
    DefinitionId<GoodsDefinition> First,
    int FirstAmount,
    DefinitionId<GoodsDefinition> Second,
    int SecondAmount,
    long Energy,
    SimulationDuration Duration) : IDefinition
{
    public static IEnumerable<string> Validate(DecisionRecipe recipe, DefinitionCatalog<GoodsDefinition> goods)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(goods);
        if (!goods.Contains(recipe.Output) || recipe.OutputAmount <= 0)
        {
            yield return "it makes a positive amount of a known good";
        }

        if ((recipe.FirstAmount > 0 && !goods.Contains(recipe.First)) || (recipe.SecondAmount > 0 && !goods.Contains(recipe.Second)))
        {
            yield return "its inputs are known goods";
        }

        if (recipe.FirstAmount < 0 || recipe.SecondAmount < 0 || recipe.Energy < 0 || recipe.Duration <= SimulationDuration.Zero)
        {
            yield return "amounts and energy are not negative and the duration is positive";
        }
    }
}

/// <summary>A recipe by the names of its goods, so that content is added without ids or code.</summary>
public sealed record RecipeText(
    string Name, string Output, int OutputAmount = 1, string? First = null, int FirstAmount = 0,
    string? Second = null, int SecondAmount = 0, long Energy = 0, int Milliseconds = 1000);

public static class DecisionContent
{
    public const string Grain = "grain";
    public const string Flour = "flour";
    public const string Water = "water";
    public const string Meal = "meal";

    public static IEnumerable<GoodsDefinition> Goods() =>
    [
        new(Grain, GoodsCategory.Food, 100) { Stockable = true },
        new(Flour, GoodsCategory.Material, 100) { Stockable = true },
        new(Water, GoodsCategory.Material, 100) { Stockable = true },
        new(Meal, GoodsCategory.Food, 300) { Stockable = true },
    ];

    /// <summary>
    /// A meal has two alternatives with two inputs each, both of which need water, and can also be fetched
    /// ready made. Sowing is a seed stock cycle: grain is made from grain.
    /// </summary>
    public static IReadOnlyList<RecipeText> Recipes { get; } =
    [
        new("porridge", Meal, 1, Grain, 2, Water, 1, Energy: 3, Milliseconds: 2000),
        new("flatbread", Meal, 1, Flour, 1, Water, 1, Energy: 2, Milliseconds: 2000),
        new("mill", Flour, 1, Grain, 1, Energy: 1),
        new("draw-water", Water, 2, Energy: 8),
        new("sow", Grain, 3, Grain, 1, Milliseconds: 4000),
    ];
}
