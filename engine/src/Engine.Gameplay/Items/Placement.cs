using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>
/// What it means for this game to have an item in the world. <typeparamref name="TPlace"/> is the explicit
/// description of a place, including any context such as a navigation context; nothing is inferred from
/// coordinates. The implementation owns bodies, memberships and whatever else belongs to being placed, and
/// declares the union of their claims.
/// </summary>
public interface IPlacement<TPlace> : IWorldPresence
    where TPlace : unmanaged
{
    /// <summary>What <see cref="Place"/> and <see cref="Withdraw"/> need, with their checks.</summary>
    AccessSet ChangeAccess { get; }

    /// <summary>
    /// Read only, within <see cref="IWorldPresence.ReadAccess"/>: why the actor cannot take this placed item,
    /// such as distance.
    /// </summary>
    string? CanWithdraw(SimContext context, EntityId actor, EntityId item);

    /// <summary>Read only, within <see cref="IWorldPresence.ReadAccess"/>: why the item cannot be put there.</summary>
    string? CanPlace(SimContext context, EntityId actor, EntityId item, in TPlace place);

    void Withdraw(SimContext context, EntityId item);

    void Place(SimContext context, EntityId item, in TPlace place);
}

public readonly record struct PickUpItem(EntityId Item, EntityId Into, int Role = 0, EntityId Actor = default);

public readonly record struct DropItem<TPlace>(EntityId Item, EntityId From, TPlace Place, EntityId Actor = default)
    where TPlace : unmanaged;

/// <summary>Destroys a holder after putting everything inside it, stock included, into the world at a place.</summary>
public readonly record struct DestroyDropping<TPlace>(EntityId Target, TPlace Place, EntityId Actor = default)
    where TPlace : unmanaged;

/// <summary>Atomic pickup, drop and destruction between the world and an inventory.</summary>
public sealed class ItemPlacement<TPlace>
    where TPlace : unmanaged
{
    private readonly Inventory _inventory;
    private readonly IPlacement<TPlace> _placement;

    public ItemPlacement(Inventory inventory, IPlacement<TPlace> placement)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(placement);
        if (!ReferenceEquals(inventory.Presence, placement))
        {
            throw new ArgumentException("Compose the inventory with this placement as its world presence.", nameof(placement));
        }

        _inventory = inventory;
        _placement = placement;
        var change = AccessSet.Union(inventory.ChangeAccess, placement.ChangeAccess);
        var read = AccessSet.Union(inventory.ReadAccess, placement.ReadAccess);
        PickUp = Composed.Atomic<PickUpItem>("inventory.pick-up", change, PickUpBody);
        Drop = Composed.Atomic<DropItem<TPlace>>("inventory.drop", change, DropBody);
        CanPickUp = Operation.Define<PickUpItem, string?>("inventory.can-pick-up", read, (context, args) => Check(context, args, out _));
        CanDrop = Operation.Define<DropItem<TPlace>, string?>("inventory.can-drop", read, (context, args) => Check(context, args, out _));
        DestroyDropping = Composed.Atomic<DestroyDropping<TPlace>>("inventory.destroy-dropping", AccessSet.Exclusive, DestroyBody);
    }

    public Operation<PickUpItem, CommitResult> PickUp { get; }

    public Operation<DropItem<TPlace>, CommitResult> Drop { get; }

    /// <summary>Read only feasibility of <see cref="PickUp"/>.</summary>
    public Operation<PickUpItem, string?> CanPickUp { get; }

    public Operation<DropItem<TPlace>, string?> CanDrop { get; }

    public Operation<DestroyDropping<TPlace>, CommitResult> DestroyDropping { get; }

    private string? Check(SimContext context, PickUpItem args, out Inventory.MovePlan plan)
    {
        plan = default;
        if (!context.IsAlive(args.Item))
        {
            return InventoryRejection.Gone;
        }

        if (!_inventory.ParentOf(context, args.Item).IsNone)
        {
            return InventoryRejection.StaleSource;
        }

        if (!_placement.IsPlaced(context, args.Item))
        {
            return InventoryRejection.NotPlaced;
        }

        var move = new MoveItem(args.Item, default, args.Into, args.Role, args.Actor);
        return _placement.CanWithdraw(context, args.Actor, args.Item) ??
            _inventory.CheckMove(context, in move, placed: true, out plan);
    }

    private string? Check(SimContext context, DropItem<TPlace> args, out Inventory.MovePlan plan) =>
        _inventory.CheckRelease(context, args.Item, args.From, args.Actor, out plan) ??
        _placement.CanPlace(context, args.Actor, args.Item, args.Place);

    private Decision PickUpBody(SimContext context, PickUpItem args)
    {
        if (Check(context, args, out var plan) is { } reason)
        {
            return Decision.Reject(reason);
        }

        _placement.Withdraw(context, args.Item);
        var move = new MoveItem(args.Item, default, args.Into, args.Role, args.Actor);
        _inventory.Apply(context, in move, in plan);
        return Decision.Commit;
    }

    private Decision DropBody(SimContext context, DropItem<TPlace> args)
    {
        if (Check(context, args, out var plan) is { } reason)
        {
            return Decision.Reject(reason);
        }

        _inventory.ApplyRelease(context, args.Item, in plan);
        _placement.Place(context, args.Item, args.Place);
        return Decision.Commit;
    }

    private Decision DestroyBody(SimContext context, DestroyDropping<TPlace> args)
    {
        if (!context.IsAlive(args.Target))
        {
            return Decision.Reject(InventoryRejection.Gone);
        }

        if ((_inventory.Authorize(context, args.Actor, args.Target) ?? _inventory.MaterializeStock(context, args.Target)) is { } refused)
        {
            return Decision.Reject(refused);
        }

        for (var child = _inventory.FirstContent(context, args.Target, out _);
            !child.IsNone;
            child = _inventory.FirstContent(context, args.Target, out _))
        {
            var drop = new DropItem<TPlace>(child, args.Target, args.Place, args.Actor);
            if (Check(context, drop, out var plan) is { } reason)
            {
                return Decision.Reject(reason);
            }

            _inventory.ApplyRelease(context, child, in plan);
            _placement.Place(context, child, args.Place);
        }

        var destroyed = _inventory.Destroy.Invoke(context, new DestroyItem(args.Target, ContentsDisposition.Refuse, default, args.Actor));
        return destroyed.Succeeded() ? Decision.Commit : Decision.Reject(destroyed.Reason!);
    }
}

public delegate string? TakeCheck(SimContext context, EntityId actor, EntityId item);

public delegate string? PlaceCheck(SimContext context, EntityId actor, EntityId item, in SpatialBody place);

/// <summary>
/// Placement as a physical body alone. A game with more, such as navigation membership, implements
/// <see cref="IPlacement{TPlace}"/> and may delegate the body to this.
/// </summary>
public sealed class SpatialPlacement : IPlacement<SpatialBody>
{
    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly TakeCheck? _canTake;
    private readonly PlaceCheck? _canPlace;

    /// <param name="bodies">A spatial store of the world.</param>
    /// <param name="canTake">The game's reach rule; reads only, within <paramref name="reads"/> and the bodies.</param>
    /// <param name="canPlace">The game's placement rule, such as a spatial overlap query.</param>
    /// <param name="reads">What the two rules read besides the bodies.</param>
    public SpatialPlacement(
        ComponentStore<SpatialBody> bodies, TakeCheck? canTake = null, PlaceCheck? canPlace = null, AccessSet? reads = null)
    {
        ArgumentNullException.ThrowIfNull(bodies);
        _bodies = bodies;
        _canTake = canTake;
        _canPlace = canPlace;
        ReadAccess = AccessSet.Union(AccessSet.Of(Access.Read(bodies)), reads ?? AccessSet.None);
        ChangeAccess = AccessSet.Union(ReadAccess, AccessSet.Of(Access.Structure(bodies)));
    }

    public AccessSet ReadAccess { get; }

    public AccessSet ChangeAccess { get; }

    public bool IsPlaced(SimContext context, EntityId item) => context.Read(_bodies).Has(item);

    public string? CanWithdraw(SimContext context, EntityId actor, EntityId item) => _canTake?.Invoke(context, actor, item);

    public string? CanPlace(SimContext context, EntityId actor, EntityId item, in SpatialBody place) =>
        context.Read(_bodies).Has(item) ? InventoryRejection.Placed : _canPlace?.Invoke(context, actor, item, in place);

    public void Withdraw(SimContext context, EntityId item) => context.Write(_bodies).Remove(item);

    public void Place(SimContext context, EntityId item, in SpatialBody place) => context.Write(_bodies).Add(item, place);
}
