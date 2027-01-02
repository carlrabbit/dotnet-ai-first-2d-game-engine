using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>What makes an entity something that can have a location.</summary>
/// <param name="Categories">Game authored bits a container's <see cref="Container.Accepts"/> is matched against.</param>
/// <param name="Fits">Bit <c>role - 1</c> per attachment role this item fits.</param>
public readonly record struct Item(uint Categories, uint Fits = 0);

/// <summary>What an entity can hold: contained items and stock by category, attached items by role.</summary>
public readonly record struct Container(uint Accepts, uint Roles = 0);

/// <summary>The value of a location pair. Role 0 is containment, 1 to 32 a game authored attachment role.</summary>
public readonly record struct Located(int Role);

/// <param name="Item">What moves.</param>
/// <param name="From">The holder the caller believes it has, default when it is in none. Another one refuses.</param>
/// <param name="To">The new holder.</param>
/// <param name="Role">0 to contain it, otherwise the attachment role.</param>
/// <param name="Actor">On whose behalf; the access policy decides. Default is nobody in particular.</param>
public readonly record struct MoveItem(EntityId Item, EntityId From, EntityId To, int Role = 0, EntityId Actor = default);

/// <summary>Takes an item out of its holder into no holder.</summary>
public readonly record struct ReleaseItem(EntityId Item, EntityId From, EntityId Actor = default);

public static class InventoryRejection
{
    public const string Gone = "inventory.gone";
    public const string NotAnItem = "inventory.not-an-item";
    public const string NoContainer = "inventory.no-container";
    public const string Incompatible = "inventory.incompatible";
    public const string NoRole = "inventory.no-role";
    public const string Occupied = "inventory.role-occupied";
    public const string Cycle = "inventory.cycle";
    public const string StaleSource = "inventory.stale-source";
    public const string Placed = "inventory.placed";
    public const string NotPlaced = "inventory.not-placed";
    public const string Denied = "inventory.access-denied";
    public const string NotEmpty = "inventory.not-empty";
    public const string UnknownDefinition = "inventory.unknown-definition";
    public const string Amount = "inventory.amount";
    public const string Insufficient = "inventory.insufficient";
    public const string Overflow = "inventory.overflow";
    public const string NotConvertible = "inventory.not-convertible";
    public const string UnmatchedState = "inventory.unmatched-state";
}

/// <summary>
/// Whether an actor may take from or put into one holder. It answers for that holder only; the inventory asks
/// it for the holder and every holder around it.
/// </summary>
public interface IAccessPolicy
{
    /// <summary>What <see cref="Check"/> reads.</summary>
    AccessSet Access { get; }

    /// <summary>Null when allowed, otherwise a constant reason.</summary>
    string? Check(SimContext context, EntityId actor, EntityId holder);
}

/// <summary>Whether an item is independently placed in the world, which a plain move must not overlook.</summary>
public interface IWorldPresence
{
    /// <summary>What <see cref="IsPlaced"/> reads.</summary>
    AccessSet ReadAccess { get; }

    bool IsPlaced(SimContext context, EntityId item);
}

/// <summary>
/// The one location authority of items: at most one holder per item, contained or attached, without cycles.
/// Optional mass and access policies and world presence are fixed at composition; every operation here applies
/// the selected ones. Trusted low level writes and <see cref="SimContext.DestroyEntity"/> are outside these
/// guarantees.
/// </summary>
public sealed partial class Inventory
{
    public const int MaxRole = 32;

    private readonly List<IStockLedger> _ledgers = [];

    public Inventory(
        SimulationWorld world, MassPolicy? mass = null, IAccessPolicy? access = null, IWorldPresence? presence = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        Mass = mass;
        Access = access;
        Presence = presence;
        Items = world.RegisterComponent<Item>("inventory.items");
        Containers = world.RegisterComponent<Container>("inventory.containers");
        Locations = world.RegisterRelationship<EntityId, EntityId, Located>("inventory.locations", EndpointPolicy.Live, EndpointPolicy.Live);
        Locations.Require("location.role", static (in Located l) => (uint)l.Role <= MaxRole);

        // The attached subset of the locations, so that a role is found without walking a holder's contents.
        // Only this class writes either, always together.
        Attachments = world.RegisterRelationship<EntityId, EntityId, Located>("inventory.attachments", EndpointPolicy.Live, EndpointPolicy.Live);

        ReadAccess = AccessSet.Union(
            AccessSet.Of(
                Engine.Simulation.Access.Read(Items),
                Engine.Simulation.Access.Read(Containers),
                Engine.Simulation.Access.Read(Locations),
                Engine.Simulation.Access.Read(Attachments)),
            mass?.ReadAccess ?? AccessSet.None,
            access?.Access ?? AccessSet.None,
            presence?.ReadAccess ?? AccessSet.None);
        ChangeAccess = AccessSet.Union(
            ReadAccess,
            AccessSet.Of(Engine.Simulation.Access.Structure(Locations), Engine.Simulation.Access.Structure(Attachments)),
            mass?.WriteAccess ?? AccessSet.None);

        Move = Composed.Atomic<MoveItem>("inventory.move", ChangeAccess, MoveBody);
        Release = Composed.Atomic<ReleaseItem>("inventory.release", ChangeAccess, ReleaseBody);
        CanMove = Operation.Define<MoveItem, string?>("inventory.can-move", ReadAccess, (context, move) => CheckMove(context, in move, placed: false, out _));
        Destroy = Composed.Atomic<DestroyItem>("inventory.destroy", AccessSet.Exclusive, DestroyBody);
    }

    /// <summary>Declares the items, containers, locations and attachments; not the mass or access policy.</summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Items);
        save.Saved(Containers);
        save.Saved(Locations);
        save.Saved(Attachments);
        save.Check(Detached);
    }

    // Attachments are exactly the locations with a role.
    private IEnumerable<string> Detached(SimContext context)
    {
        var findings = new List<string>();
        var locations = context.Read(Locations);
        var attachments = context.Read(Attachments);
        foreach (var location in locations)
        {
            if (location.Value.Role != 0 &&
                (!attachments.TryGet(location.Source, location.Target, out var attached) || attached != location.Value))
            {
                findings.Add($"{location.Source} has a role on {location.Target} without an attachment.");
            }
        }

        foreach (var attachment in attachments)
        {
            if (!locations.TryGet(attachment.Source, attachment.Target, out var located) || located != attachment.Value ||
                located.Role == 0)
            {
                findings.Add($"{attachment.Source} is attached to {attachment.Target} without that location.");
            }
        }

        return findings;
    }

    public MassPolicy? Mass { get; }

    public IAccessPolicy? Access { get; }

    public IWorldPresence? Presence { get; }

    public ComponentStore<Item> Items { get; }

    public ComponentStore<Container> Containers { get; }

    /// <summary>Item to holder. A pair's source is the item.</summary>
    public RelationshipStore<EntityId, EntityId, Located> Locations { get; }

    public RelationshipStore<EntityId, EntityId, Located> Attachments { get; }

    /// <summary>What every read only feasibility check and query of this inventory declares.</summary>
    public AccessSet ReadAccess { get; }

    /// <summary>What an operation moving items declares.</summary>
    public AccessSet ChangeAccess { get; }

    /// <summary>Moves an item between holders, or between containment and a role. Onto its own place it changes nothing.</summary>
    public Operation<MoveItem, CommitResult> Move { get; }

    public Operation<ReleaseItem, CommitResult> Release { get; }

    /// <summary>Read only: null when <see cref="Move"/> would be accepted now, otherwise why not.</summary>
    public Operation<MoveItem, string?> CanMove { get; }

    /// <summary>
    /// Semantic destruction with an explicit disposition of everything inside. Needs exclusive access, as all
    /// entity destruction does.
    /// </summary>
    public Operation<DestroyItem, CommitResult> Destroy { get; }

    /// <summary>
    /// Gives a new or still unlocated entity its inventory components, for creation inside an atomic scope. Both
    /// parts are optional; with a mass policy the entity is weighed either way.
    /// </summary>
    public void Initialize(SimContext context, EntityId id, Item? item = null, Container? container = null, long ownMass = 0, long limit = long.MaxValue)
    {
        if (!ParentOf(context, id).IsNone)
        {
            throw new SimulationException("inventory.located", $"{id} is already in a holder.");
        }

        if (item is { } traits)
        {
            context.Write(Items).Add(id, traits);
        }

        if (container is { } holds)
        {
            context.Write(Containers).Add(id, holds);
        }

        Mass?.Weigh(context, id, ownMass, limit);
    }

    /// <summary>The holder of a live entity, default when it has none.</summary>
    public EntityId ParentOf(SimContext context, EntityId id) => ParentOf(context, id, out _);

    public EntityId ParentOf(SimContext context, EntityId id, out int role)
    {
        foreach (var entry in context.Read(Locations).From(id))
        {
            role = entry.Value.Role;
            return entry.Target;
        }

        role = 0;
        return default;
    }

    /// <summary>The direct contents of a holder, attached items included, in no order. A pair's source is the item.</summary>
    public RelationshipList<EntityId, EntityId, Located> Contents(SimContext context, EntityId holder) => context.Read(Locations).To(holder);

    /// <summary>The item attached to a holder in a role, at the cost of the holder's attached items.</summary>
    public bool TryGetAttached(SimContext context, EntityId holder, int role, out EntityId item)
    {
        foreach (var entry in context.Read(Attachments).To(holder))
        {
            if (entry.Value.Role == role)
            {
                item = entry.Source;
                return true;
            }
        }

        item = default;
        return false;
    }

    /// <summary>Whether <paramref name="id"/> is <paramref name="holder"/> or somewhere inside it.</summary>
    public bool IsWithin(SimContext context, EntityId id, EntityId holder)
    {
        while (!id.IsNone)
        {
            if (id == holder)
            {
                return true;
            }

            id = ParentOf(context, id);
        }

        return false;
    }

    /// <summary>
    /// Where a live entity effectively is: its own body, or that of the nearest holder that has one. False when
    /// nothing around it is placed.
    /// </summary>
    public bool TryGetPosition(SimContext context, ComponentStore<SpatialBody> bodies, EntityId id, out WorldPosition position)
    {
        var reader = context.Read(bodies);
        while (!id.IsNone)
        {
            if (reader.TryGet(id, out var body))
            {
                position = body.Position;
                return true;
            }

            id = ParentOf(context, id);
        }

        position = default;
        return false;
    }

    /// <summary>Asks the access policy for the holder and everything around it.</summary>
    public string? Authorize(SimContext context, EntityId actor, EntityId holder)
    {
        if (Access is { } policy)
        {
            while (!holder.IsNone)
            {
                if (policy.Check(context, actor, holder) is { } reason)
                {
                    return reason;
                }

                holder = ParentOf(context, holder);
            }
        }

        return null;
    }

    internal void Register(IStockLedger ledger) => _ledgers.Add(ledger);

    /// <summary>
    /// The one feasibility calculation of a move. <paramref name="placed"/> allows an item that is still placed,
    /// for the pickup that withdraws it in the same scope.
    /// </summary>
    internal string? CheckMove(SimContext context, in MoveItem move, bool placed, out MovePlan plan)
    {
        plan = default;
        if (!context.IsAlive(move.Item) || !context.IsAlive(move.To))
        {
            return InventoryRejection.Gone;
        }

        if (!context.Read(Items).TryGet(move.Item, out var item))
        {
            return InventoryRejection.NotAnItem;
        }

        var parent = ParentOf(context, move.Item, out var role);
        if (parent != move.From)
        {
            return InventoryRejection.StaleSource;
        }

        if (!placed && parent.IsNone && Presence is { } presence && presence.IsPlaced(context, move.Item))
        {
            return InventoryRejection.Placed;
        }

        if (!context.Read(Containers).TryGet(move.To, out var container))
        {
            return InventoryRejection.NoContainer;
        }

        if (move.Role == 0)
        {
            if ((item.Categories & container.Accepts) == 0)
            {
                return InventoryRejection.Incompatible;
            }
        }
        else
        {
            var bit = (uint)(move.Role - 1) < MaxRole ? 1u << (move.Role - 1) : 0;
            if ((item.Fits & container.Roles & bit) == 0)
            {
                return InventoryRejection.NoRole;
            }
        }

        if (IsWithin(context, move.To, move.Item))
        {
            return InventoryRejection.Cycle;
        }

        if (move.Role != 0 && TryGetAttached(context, move.To, move.Role, out var other) && other != move.Item)
        {
            return InventoryRejection.Occupied;
        }

        if ((Authorize(context, move.Actor, parent) ?? Authorize(context, move.Actor, move.To)) is { } denied)
        {
            return denied;
        }

        long mass = 0;
        if (Mass is { } policy)
        {
            if (!policy.TryTotal(context, move.Item, out mass) || !policy.TryTotal(context, move.To, out _))
            {
                return MassRejection.Unweighed;
            }

            if (parent != move.To && policy.Check(context, this, parent, -mass, move.To, mass) is { } heavy)
            {
                return heavy;
            }
        }

        plan = new MovePlan(parent, role, mass);
        return null;
    }

    /// <summary>Applies a checked move.</summary>
    internal void Apply(SimContext context, in MoveItem move, in MovePlan plan)
    {
        if (plan.Parent == move.To)
        {
            if (plan.Role != move.Role)
            {
                context.Write(Locations).Set(move.Item, move.To, new Located(move.Role));
                if (plan.Role != 0)
                {
                    context.Write(Attachments).Remove(move.Item, move.To);
                }

                if (move.Role != 0)
                {
                    context.Write(Attachments).Add(move.Item, move.To, new Located(move.Role));
                }
            }

            return;
        }

        Unlink(context, move.Item, plan.Parent, plan.Role);
        Link(context, move.Item, move.To, move.Role);
        Mass?.Apply(context, this, plan.Parent, -plan.Mass, move.To, plan.Mass);
    }

    /// <summary>Changes the location pairs only; the caller accounts for mass.</summary>
    internal void Link(SimContext context, EntityId item, EntityId holder, int role)
    {
        context.Write(Locations).Add(item, holder, new Located(role));
        if (role != 0)
        {
            context.Write(Attachments).Add(item, holder, new Located(role));
        }
    }

    internal void Unlink(SimContext context, EntityId item, EntityId holder, int role)
    {
        if (holder.IsNone)
        {
            return;
        }

        context.Write(Locations).Remove(item, holder);
        if (role != 0)
        {
            context.Write(Attachments).Remove(item, holder);
        }
    }

    /// <summary>Why a live item cannot leave <paramref name="from"/> for no holder.</summary>
    internal string? CheckRelease(SimContext context, EntityId item, EntityId from, EntityId actor, out MovePlan plan)
    {
        plan = default;
        if (!context.IsAlive(item))
        {
            return InventoryRejection.Gone;
        }

        var parent = ParentOf(context, item, out var role);
        if (parent.IsNone || parent != from)
        {
            return InventoryRejection.StaleSource;
        }

        if (Authorize(context, actor, parent) is { } denied)
        {
            return denied;
        }

        long mass = 0;
        if (Mass is { } policy)
        {
            if (!policy.TryTotal(context, item, out mass))
            {
                return MassRejection.Unweighed;
            }

            if (policy.Check(context, this, parent, -mass, default, 0) is { } heavy)
            {
                return heavy;
            }
        }

        plan = new MovePlan(parent, role, mass);
        return null;
    }

    internal void ApplyRelease(SimContext context, EntityId item, in MovePlan plan)
    {
        Unlink(context, item, plan.Parent, plan.Role);
        Mass?.Apply(context, this, plan.Parent, -plan.Mass, default, 0);
    }

    private Decision MoveBody(SimContext context, MoveItem move)
    {
        if (CheckMove(context, in move, placed: false, out var plan) is { } reason)
        {
            return Decision.Reject(reason);
        }

        Apply(context, in move, in plan);
        return Decision.Commit;
    }

    private Decision ReleaseBody(SimContext context, ReleaseItem release)
    {
        if (CheckRelease(context, release.Item, release.From, release.Actor, out var plan) is { } reason)
        {
            return Decision.Reject(reason);
        }

        ApplyRelease(context, release.Item, in plan);
        return Decision.Commit;
    }

    internal readonly record struct MovePlan(EntityId Parent, int Role, long Mass);
}
