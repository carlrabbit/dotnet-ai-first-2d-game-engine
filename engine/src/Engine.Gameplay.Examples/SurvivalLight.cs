using Engine.Gameplay.Items;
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

/// <summary>
/// A held light is an item attached to its holder in the <see cref="Hand"/> role of the inventory: the holder
/// keeps no copy of it, and it has one holder because it has one location.
/// </summary>
public sealed class SurvivalLight
{
    /// <summary>The attachment role of a held item, and its bit in <see cref="Item.Fits"/> and <see cref="Container.Roles"/>.</summary>
    public const int Hand = 1;

    public const uint HandBit = 1u << (Hand - 1);

    private readonly Inventory _inventory;

    public SurvivalLight(
        SimulationCoordinator clock,
        DefinitionCatalog<ResourceDefinition> resources,
        DefinitionCatalog<LightDefinition> lights,
        SimulationDuration drainInterval,
        Inventory inventory,
        IReservoirOperations? reservoirs = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(lights);
        ArgumentNullException.ThrowIfNull(inventory);
        _inventory = inventory;
        Lights = lights;
        var world = clock.World;
        Battery = Reservoir.Register(world, "battery");
        Flashlights = world.RegisterComponent<Flashlight>("flashlight");
        ConsumeCharge = (reservoirs ?? Quantities.Plain).Consume("battery.consume", Battery);

        var held = AccessSet.Of(Access.Read(inventory.Attachments), Access.Read(Flashlights), Access.Read(Battery));
        Illuminating = Operation.Define<EntityId, bool>("light.illuminating", held, IlluminatingBody);
        IlluminationApplicable = Operation.Define<EntityId, bool>(
            "light.illumination-applicable",
            held,
            (context, character) => TryHeld(context, character, out var item) && Unfit(context, item) is null);
        Equippable = Operation.Define<Equip, bool>(
            "light.equippable",
            AccessSet.Of(Access.Read(Flashlights), Access.Read(Battery)),
            (context, args) => context.IsAlive(args.Character) && Unfit(context, args.Item) is null);
        EquipLight = Composed.Atomic<Equip>(
            "light.equip",
            AccessSet.Union(inventory.ChangeAccess, AccessSet.Of(Access.Read(Flashlights), Access.Read(Battery))),
            EquipBody);
        Unequip = Composed.Atomic<EntityId>(
            "light.unequip",
            AccessSet.Union(inventory.ChangeAccess, AccessSet.Of(Access.Write(Flashlights))),
            UnequipBody);
        Switch = Composed.Atomic<SwitchLight>(
            "light.switch",
            AccessSet.Of(Access.Read(inventory.Attachments), Access.Write(Flashlights), Access.Read(Battery)),
            SwitchBody);
        Drain = Composed.Atomic<PeriodicTick>(
            "light.drain",
            AccessSet.Union(ConsumeCharge.Access, AccessSet.Of(Access.Read(inventory.Attachments), Access.Write(Flashlights))),
            DrainBody);
        clock.AddFixedStep(Drain, drainInterval, clock.Now + drainInterval);
    }

    public DefinitionCatalog<LightDefinition> Lights { get; }

    public ComponentStore<Reservoir> Battery { get; }

    public ComponentStore<Flashlight> Flashlights { get; }

    /// <summary>How the drain spends charge; with a mass policy, the policy's operation.</summary>
    public Operation<QuantityChange, CommitResult> ConsumeCharge { get; }

    public Operation<EntityId, bool> Illuminating { get; }

    /// <summary>Structural: a fit light is held, whatever its switch and charge.</summary>
    public Operation<EntityId, bool> IlluminationApplicable { get; }

    public Operation<Equip, bool> Equippable { get; }

    public Operation<Equip, CommitResult> EquipLight { get; }

    public Operation<EntityId, CommitResult> Unequip { get; }

    public Operation<SwitchLight, CommitResult> Switch { get; }

    public Operation<PeriodicTick, CommitResult> Drain { get; }

    /// <summary>Declares batteries and flashlights. The game names the resources and lights.</summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Battery);
        save.Saved(Flashlights);
    }

    public void Describe(CapabilityCatalog.Registration catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        catalog.Capability("survival.equipment", "Hold a light item without moving its state.", c => c
            .Applies(Equippable, "The character is alive and the item has a flashlight and a compatible battery. A full hand is infeasibility, not inapplicability.")
            .Guarantees("A character holds at most one item and an item has at most one holder.", "Unequipping switches the item off; its battery stays on it.")
            .Command(EquipLight, "Attach an item to a character's hand.", LightRejection.NoCharacter, LightRejection.NotALight, LightRejection.MissingBattery, LightRejection.Occupied, LightRejection.HeldElsewhere, InventoryRejection.NoRole, InventoryRejection.Placed, InventoryRejection.Denied)
            .Command(Unequip, "Stow the held item with its holder, or leave it in no holder.", LightRejection.Nothing)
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

    private bool TryHeld(SimContext context, EntityId character, out EntityId item) =>
        _inventory.TryGetAttached(context, character, Hand, out item);

    private bool IlluminatingBody(SimContext context, EntityId character) =>
        IlluminationApplicable.Invoke(context, character) &&
        TryHeld(context, character, out var item) &&
        context.Read(Flashlights).TryGet(item, out var light) && light.On &&
        context.Read(Battery).TryGet(item, out var battery) && battery.Amount > 0;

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

        if (TryHeld(context, args.Character, out _))
        {
            return Decision.Reject(LightRejection.Occupied);
        }

        // From the character's own pockets and bags, or from nowhere; never out of someone else's.
        var holder = _inventory.ParentOf(context, args.Item);
        if (!holder.IsNone && !_inventory.IsWithin(context, holder, args.Character))
        {
            return Decision.Reject(LightRejection.HeldElsewhere);
        }

        var moved = _inventory.Move.Invoke(context, new MoveItem(args.Item, holder, args.Character, Hand, args.Character));
        return moved.Succeeded() ? Decision.Commit : Decision.Reject(moved.Reason!);
    }

    private Decision UnequipBody(SimContext context, EntityId character)
    {
        if (!TryHeld(context, character, out var item))
        {
            return Decision.Reject(LightRejection.Nothing);
        }

        var lights = context.Write(Flashlights);
        if (lights.TryGet(item, out var light))
        {
            lights.Set(item, light with { On = false });
        }

        // Feasibility first: a refused nested move would doom the whole scope.
        var stow = new MoveItem(item, character, character, 0, character);
        var done = _inventory.CanMove.Invoke(context, stow) is null
            ? _inventory.Move.Invoke(context, stow)
            : _inventory.Release.Invoke(context, new ReleaseItem(item, character, character));
        return done.Succeeded() ? Decision.Commit : Decision.Reject(done.Reason!);
    }

    private Decision SwitchBody(SimContext context, SwitchLight args)
    {
        var lights = context.Write(Flashlights);
        if (!TryHeld(context, args.Character, out var item) || !lights.TryGet(item, out var light))
        {
            return Decision.Reject(LightRejection.Nothing);
        }

        if (args.On && (!context.Read(Battery).TryGet(item, out var battery) || battery.Amount == 0))
        {
            return Decision.Reject(LightRejection.Empty);
        }

        lights.Set(item, light with { On = args.On });
        return Decision.Commit;
    }

    private Decision DrainBody(SimContext context, PeriodicTick tick)
    {
        var lights = context.Write(Flashlights);
        var batteries = context.Read(Battery);
        foreach (var attached in context.Read(_inventory.Attachments))
        {
            var item = attached.Source;
            if (attached.Value.Role != Hand || !lights.TryGet(item, out var light) || !light.On || !batteries.TryGet(item, out var battery))
            {
                continue;
            }

            var spent = Math.Min(battery.Amount, Lights[light.Definition].DrainPerStep);
            var drained = ConsumeCharge.Invoke(context, new QuantityChange(item, battery.Resource, spent));
            if (!drained.Succeeded())
            {
                return Decision.Reject(drained.Reason!);
            }

            if (spent == battery.Amount)
            {
                lights.Set(item, light with { On = false });
            }
        }

        return Decision.Commit;
    }
}
