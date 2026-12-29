using Engine.Gameplay.Items;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Illustrative authored goods of both reference games. Adding one that uses existing mechanics is a registration
// module and configuration; no operation, dispatch table or test fixture changes.

/// <summary>The categories containers accept, as bits.</summary>
public static class GoodsCategory
{
    public const uint Material = 1;
    public const uint Food = 2;
    public const uint Gear = 4;
    public const uint All = Material | Food | Gear;
}

/// <summary>Attachment roles besides the hand of <see cref="SurvivalLight"/>.</summary>
public static class GoodsRole
{
    public const int Back = 2;
    public const uint BackBit = 1u << (Back - 1);
}

/// <summary>The optional capability to hold other things.</summary>
public sealed record ContainerSpec(uint Accepts, uint Roles = 0, long CarryLimit = long.MaxValue);

/// <summary>The optional capability of a light with its own battery.</summary>
public sealed record LightSpec(string Light, long Capacity);

/// <param name="Name">The authored name.</param>
/// <param name="Categories">What containers must accept.</param>
/// <param name="UnitMass">Grams per unit.</param>
public sealed record GoodsDefinition(string Name, uint Categories, long UnitMass) : IDefinition
{
    public uint Fits { get; init; }

    /// <summary>Interchangeable units may be kept as stock.</summary>
    public bool Stockable { get; init; }

    /// <summary>It may exist as a collection entity.</summary>
    public bool Stackable { get; init; }

    /// <summary>The freshness of a collection made from stock.</summary>
    public int Freshness { get; init; }

    /// <summary>Collections of unequal freshness combine to the lower one; otherwise they stay apart.</summary>
    public bool BlendsFreshness { get; init; }

    public ContainerSpec? Container { get; init; }

    public LightSpec? Light { get; init; }

    /// <summary>The physical definition of one lying in the world. Headless definitions have none.</summary>
    public string? Physical { get; init; }

    /// <summary>Invalid content only: a heavy or small item is a balancing choice, not an error.</summary>
    public static IEnumerable<string> Validate(GoodsDefinition goods, DefinitionCatalog<LightDefinition> lights, PhysicalCatalog physical)
    {
        ArgumentNullException.ThrowIfNull(goods);
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(physical);
        if (goods.Categories == 0)
        {
            yield return "it has a category";
        }

        if (goods.UnitMass < 0)
        {
            yield return "the mass is not negative";
        }

        if (goods.Stockable && (goods.Container is not null || goods.Light is not null))
        {
            yield return "stock keeps no contents or individual state";
        }

        if (goods.Container is { CarryLimit: < 0 })
        {
            yield return "the carry limit is not negative";
        }

        if (goods.Light is { } light)
        {
            if (!lights.Ids.Any(id => lights[id].Name == light.Light))
            {
                yield return $"light '{light.Light}' is not defined";
            }

            if (light.Capacity <= 0)
            {
                yield return "the battery capacity is positive";
            }
        }

        if (goods.Physical is { } name && !physical.Definitions.Any(d => d.Name == name))
        {
            yield return $"physical definition '{name}' is not in the catalog";
        }
    }
}

/// <summary>The one state goods collections share.</summary>
public readonly record struct Condition(int Freshness);

public sealed class GoodsRules(DefinitionCatalog<GoodsDefinition> catalog) : ItemRules<GoodsDefinition, Condition>
{
    private ComponentStore<Reservoir>? _batteries;
    private ComponentStore<Container>? _containers;

    /// <summary>The components a collection state does not describe, so that no conversion drops them.</summary>
    public void Guard(ComponentStore<Reservoir> batteries, ComponentStore<Container> containers) =>
        (_batteries, _containers) = (batteries, containers);

    public override Item Traits(GoodsDefinition definition) => new(definition.Categories, definition.Fits);

    public override long UnitMass(GoodsDefinition definition) => definition.UnitMass;

    public override bool Stockable(GoodsDefinition definition) => definition.Stockable;

    public override bool Stackable(GoodsDefinition definition) => definition.Stackable;

    public override Condition Materialized(GoodsDefinition definition) => new(definition.Freshness);

    // Freshness describes every unit alike, so both parts of a split and what remains keep it.
    public override bool TrySplit(
        GoodsDefinition definition, in Condition source, long separated, long total, out Condition remaining, out Condition part)
    {
        remaining = part = source;
        return true;
    }

    public override bool TryConsume(
        GoodsDefinition definition, in Condition source, long consumed, long total, out Condition remaining)
    {
        remaining = source;
        return true;
    }

    public override bool TryMerge(
        GoodsDefinition definition, in Condition survivor, long survivorQuantity, in Condition other, long otherQuantity, out Condition merged)
    {
        merged = new(Math.Min(survivor.Freshness, other.Freshness));
        return survivor == other || definition.BlendsFreshness;
    }

    public override string? Unmatched(SimContext context, EntityId id) =>
        (_batteries is { } batteries && context.Read(batteries).Has(id)) ||
        (_containers is { } containers && context.Read(containers).Has(id))
            ? InventoryRejection.UnmatchedState
            : null;

    public DefinitionCatalog<GoodsDefinition> Catalog { get; } = catalog;
}

/// <summary>A registration module: definitions and nothing else.</summary>
public delegate IEnumerable<GoodsDefinition> GoodsModule();

public static class GoodsModules
{
    /// <summary>The central list: the only line a new module of a game is added to.</summary>
    public static IReadOnlyList<GoodsModule> Standard { get; } =
        [HardwareGoods.Define, ScrewGoods.Define, FarmGoods.Define, SurvivalGoods.Define];
}

public static class HardwareGoods
{
    public static IEnumerable<GoodsDefinition> Define() =>
        [new("nail", GoodsCategory.Material, 5) { Stockable = true, Stackable = true, Physical = "item" }];
}

/// <summary>A second variant of the same mechanics, added by this module alone.</summary>
public static class ScrewGoods
{
    public static IEnumerable<GoodsDefinition> Define() =>
        [new("screw", GoodsCategory.Material, 8) { Stockable = true, Stackable = true, Physical = "item" }];
}

public static class FarmGoods
{
    public static IEnumerable<GoodsDefinition> Define() =>
    [
        new("fertilizer-sack", GoodsCategory.Material, 5) { Stockable = true, Stackable = true },
        new("seed-potato", GoodsCategory.Food, 60) { Stockable = true, Stackable = true, Freshness = 10, BlendsFreshness = true },
    ];
}

public static class SurvivalGoods
{
    public static IEnumerable<GoodsDefinition> Define() =>
    [
        new("ration", GoodsCategory.Food, 300) { Stockable = true, Stackable = true, Freshness = 5, Physical = "item" },
        new("bandage", GoodsCategory.Gear, 40) { Stockable = true, Physical = "item" },
        new("backpack", GoodsCategory.Gear, 900)
        {
            Fits = GoodsRole.BackBit,
            Container = new(GoodsCategory.All, CarryLimit: 5_000),
            Physical = "item",
        },
        new("pouch", GoodsCategory.Gear, 100) { Container = new(GoodsCategory.All, CarryLimit: 2_500), Physical = "item" },
        new("torch", GoodsCategory.Gear, 400) { Fits = SurvivalLight.HandBit, Light = new("torch", 1_000), Physical = "item" },
        new("cupboard", GoodsCategory.Gear, 20_000) { Container = new(GoodsCategory.All), Physical = "crate" },
    ];
}
