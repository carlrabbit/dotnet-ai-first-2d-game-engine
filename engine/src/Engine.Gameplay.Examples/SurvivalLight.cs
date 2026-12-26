using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Zombie Survival reference composition: a flashlight gives its holder light. Illustrative numbers only.

/// <param name="Name">The authored name.</param>
/// <param name="Battery">The resource the light runs on.</param>
/// <param name="DrainPerStep">Units taken at every drain step while the light is on.</param>
public sealed record LightDefinition(string Name, DefinitionId<ResourceDefinition> Battery, long DrainPerStep) : IDefinition
{
    public static IEnumerable<string> Validate(LightDefinition light, DefinitionCatalog<ResourceDefinition> resources)
    {
        ArgumentNullException.ThrowIfNull(light);
        ArgumentNullException.ThrowIfNull(resources);
        if (!resources.Contains(light.Battery))
        {
            yield return "battery is not a known resource";
        }

        if (light.DrainPerStep <= 0)
        {
            yield return "the drain is positive";
        }
    }
}

/// <summary>State of one light item. It stays on the item, equipped or not.</summary>
public readonly record struct Flashlight(DefinitionId<LightDefinition> Definition, bool On);

/// <summary>On a character: the item in its hand. The relation holds no copy of the item's state.</summary>
public readonly record struct Equipment(EntityId Item);

public readonly record struct Equip(EntityId Character, EntityId Item);

public readonly record struct SwitchLight(EntityId Character, bool On);

public static class LightRejection
{
    public const string NoCharacter = "light.no-character";
    public const string NotALight = "light.not-a-light";
    public const string MissingBattery = "light.missing-battery";
    public const string Occupied = "light.hand-occupied";
    public const string HeldElsewhere = "light.held-by-another";
    public const string Empty = "light.battery-empty";
    public const string Nothing = "light.nothing-equipped";
}

public sealed class SurvivalLight
{
    public SurvivalLight(
        SimulationCoordinator clock,
        DefinitionCatalog<ResourceDefinition> resources,
        DefinitionCatalog<LightDefinition> lights,
        SimulationDuration drainInterval)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(lights);
        Lights = lights;
        var world = clock.World;
        Battery = Reservoir.Register(world, "battery");
        Flashlights = world.RegisterComponent<Flashlight>("flashlight");
        Equipped = world.RegisterComponent<Equipment>("equipment");

        Illuminating = Operation.Define<EntityId, bool>(
            "light.illuminating",
            AccessSet.Of(Access.Read(Equipped), Access.Read(Flashlights), Access.Read(Battery)),
            IlluminatingBody);
        IlluminationApplicable = Operation.Define<EntityId, bool>(
            "light.illumination-applicable",
            AccessSet.Of(Access.Read(Equipped), Access.Read(Flashlights), Access.Read(Battery)),
            (context, character) => context.Read(Equipped).TryGet(character, out var held) && Unfit(context, held.Item) is null);
        Equippable = Operation.Define<Equip, bool>(
            "light.equippable",
            AccessSet.Of(Access.Read(Flashlights), Access.Read(Battery)),
            (context, args) => context.IsAlive(args.Character) && Unfit(context, args.Item) is null);
        EquipLight = Composed.Atomic<Equip>(
            "light.equip",
            AccessSet.Of(Access.Structure(Equipped), Access.Read(Flashlights), Access.Read(Battery)),
            EquipBody);
        Unequip = Composed.Atomic<EntityId>(
            "light.unequip",
            AccessSet.Of(Access.Structure(Equipped), Access.Write(Flashlights)),
            UnequipBody);
        Switch = Composed.Atomic<SwitchLight>(
            "light.switch",
            AccessSet.Of(Access.Read(Equipped), Access.Write(Flashlights), Access.Read(Battery)),
            SwitchBody);
        Drain = Composed.Atomic<PeriodicTick>(
            "light.drain",
            AccessSet.Of(Access.Read(Equipped), Access.Write(Flashlights), Access.Write(Battery)),
            DrainBody);
        clock.AddFixedStep(Drain, drainInterval, clock.Now + drainInterval);
    }

    public DefinitionCatalog<LightDefinition> Lights { get; }

    public ComponentStore<Reservoir> Battery { get; }

    public ComponentStore<Flashlight> Flashlights { get; }

    public ComponentStore<Equipment> Equipped { get; }

    public Operation<EntityId, bool> Illuminating { get; }

    /// <summary>Structural: a fit light is held, whatever its switch and charge.</summary>
    public Operation<EntityId, bool> IlluminationApplicable { get; }

    public Operation<Equip, bool> Equippable { get; }

    public Operation<Equip, CommitResult> EquipLight { get; }

    public Operation<EntityId, CommitResult> Unequip { get; }

    public Operation<SwitchLight, CommitResult> Switch { get; }

    public Operation<PeriodicTick, CommitResult> Drain { get; }

    public void Describe(CapabilityCatalog.Registration catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        catalog.Capability("survival.equipment", "Hold a light item without moving its state.", c => c
            .Applies(Equippable, "The character is alive and the item has a flashlight and a compatible battery. A full hand is infeasibility, not inapplicability.")
            .Guarantees("A character holds at most one item and an item has at most one holder.", "Unequipping switches the item off; its battery stays on it.")
            .Command(EquipLight, "Relate a character to an item.", LightRejection.NoCharacter, LightRejection.NotALight, LightRejection.MissingBattery, LightRejection.Occupied, LightRejection.HeldElsewhere)
            .Command(Unequip, "Remove the relation.", LightRejection.Nothing)
            .Example("clock.Execute(light.EquipLight, new Equip(character, torch))")
            .TestedBy("LightTests.ItemStateStaysOnTheItem"));
        catalog.Capability("survival.illumination", "A character gives light through what it holds.", c => c
            .Applies(IlluminationApplicable, "The character holds a flashlight with a compatible battery, whether it is on or off, charged or empty.")
            .Query(Illuminating, "Whether it gives light now: applicable, switched on and charged.")
            .Requires("survival.equipment")
            .Configured("LightDefinition.DrainPerStep", "drain interval", "Reservoir.Capacity")
            .Guarantees("Only held lights that are on drain.", "The battery never goes below zero; an empty light switches off.")
            .Command(Switch, "Turn the held light on or off.", LightRejection.Nothing, LightRejection.Empty)
            .Command(Drain, "Fixed step system over held lights.")
            .Example("clock.Execute(light.Switch, new SwitchLight(character, true)); clock.AdvanceBy(interval)")
            .TestedBy("LightTests.ApplicabilityIsStructuralAndIlluminationIsCurrent", "LightTests.OnlyHeldLightsThatAreOnDrain"));
    }

    private bool IlluminatingBody(SimContext context, EntityId character) =>
        IlluminationApplicable.Invoke(context, character) &&
        context.Read(Equipped).TryGet(character, out var held) &&
        context.Read(Flashlights).TryGet(held.Item, out var light) && light.On &&
        context.Read(Battery).TryGet(held.Item, out var battery) && battery.Amount > 0;

    /// <summary>Why the item cannot serve as a held light; null when it can.</summary>
    private string? Unfit(SimContext context, EntityId item) =>
        !context.Read(Flashlights).TryGet(item, out var light) || !Lights.TryGet(light.Definition, out var definition)
            ? LightRejection.NotALight
            : !context.Read(Battery).TryGet(item, out var battery) || battery.Resource != definition.Battery
                ? LightRejection.MissingBattery
                : null;

    private Decision EquipBody(SimContext context, Equip args)
    {
        if (!context.IsAlive(args.Character))
        {
            return Decision.Reject(LightRejection.NoCharacter);
        }

        if (Unfit(context, args.Item) is { } unfit)
        {
            return Decision.Reject(unfit);
        }

        var equipped = context.Write(Equipped);
        if (equipped.Has(args.Character))
        {
            return Decision.Reject(LightRejection.Occupied);
        }

        // Equipping is rare; scanning keeps the relation stored once.
        foreach (var holder in equipped)
        {
            if (equipped.Get(holder).Item == args.Item)
            {
                return Decision.Reject(LightRejection.HeldElsewhere);
            }
        }

        equipped.Add(args.Character, new Equipment(args.Item));
        return Decision.Commit;
    }

    private Decision UnequipBody(SimContext context, EntityId character)
    {
        var equipped = context.Write(Equipped);
        if (!equipped.TryGet(character, out var held))
        {
            return Decision.Reject(LightRejection.Nothing);
        }

        var lights = context.Write(Flashlights);
        if (lights.TryGet(held.Item, out var light))
        {
            lights.Set(held.Item, light with { On = false });
        }

        equipped.Remove(character);
        return Decision.Commit;
    }

    private Decision SwitchBody(SimContext context, SwitchLight args)
    {
        var lights = context.Write(Flashlights);
        if (!context.Read(Equipped).TryGet(args.Character, out var held) || !lights.TryGet(held.Item, out var light))
        {
            return Decision.Reject(LightRejection.Nothing);
        }

        if (args.On && (!context.Read(Battery).TryGet(held.Item, out var battery) || battery.Amount == 0))
        {
            return Decision.Reject(LightRejection.Empty);
        }

        lights.Set(held.Item, light with { On = args.On });
        return Decision.Commit;
    }

    private Decision DrainBody(SimContext context, PeriodicTick tick)
    {
        var equipped = context.Read(Equipped);
        var lights = context.Write(Flashlights);
        var batteries = context.Write(Battery);
        foreach (var character in equipped)
        {
            // A destroyed item leaves a stale reference, which reads as absent.
            var item = equipped.Get(character).Item;
            if (!lights.TryGet(item, out var light) || !light.On || !batteries.TryGet(item, out var battery))
            {
                continue;
            }

            var left = Math.Max(0, battery.Amount - Lights[light.Definition].DrainPerStep);
            batteries.Set(item, battery with { Amount = left });
            if (left == 0)
            {
                lights.Set(item, light with { On = false });
            }
        }

        return Decision.Commit;
    }
}
