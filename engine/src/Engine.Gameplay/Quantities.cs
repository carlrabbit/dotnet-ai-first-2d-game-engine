using Engine.Simulation;

namespace Engine.Gameplay;

/// <summary>A divisible resource, counted in whole base units.</summary>
/// <param name="Name">The authored name.</param>
/// <param name="Unit">What one unit of an amount means, for example <c>mWh</c> or <c>g</c>.</param>
public sealed record ResourceDefinition(string Name, string Unit) : IDefinition;

/// <summary>An amount of one resource held by one individual, within a capacity.</summary>
public readonly record struct Reservoir(DefinitionId<ResourceDefinition> Resource, long Amount, long Capacity)
{
    public const string BoundsRule = "quantity.bounds";

    public long Room => Capacity - Amount;

    public bool IsValid => Amount >= 0 && Amount <= Capacity;

    /// <summary>Null when the amount can be taken; otherwise the stable rejection reason.</summary>
    public string? CanTake(DefinitionId<ResourceDefinition> resource, long amount) =>
        amount < 0 ? QuantityRejection.Negative
        : resource != Resource ? QuantityRejection.Incompatible
        : amount > Amount ? QuantityRejection.Insufficient
        : null;

    /// <summary>Null when the amount fits. Cannot overflow: the amount is compared with the room left.</summary>
    public string? CanAccept(DefinitionId<ResourceDefinition> resource, long amount) =>
        amount < 0 ? QuantityRejection.Negative
        : resource != Resource ? QuantityRejection.Incompatible
        : amount > Room ? QuantityRejection.Capacity
        : null;

    /// <summary>The reservoir after giving up an amount, or unchanged with the reason.</summary>
    public string? TryTake(DefinitionId<ResourceDefinition> resource, long amount, out Reservoir next)
    {
        var reason = CanTake(resource, amount);
        next = reason is null ? this with { Amount = Amount - amount } : this;
        return reason;
    }

    /// <summary>The reservoir after receiving an amount, or unchanged with the reason.</summary>
    public string? TryAccept(DefinitionId<ResourceDefinition> resource, long amount, out Reservoir next)
    {
        var reason = CanAccept(resource, amount);
        next = reason is null ? this with { Amount = Amount + amount } : this;
        return reason;
    }

    /// <summary>Both sides of moving this reservoir's resource, or neither. The two are distinct holders.</summary>
    public static string? TryTransfer(
        in Reservoir from, in Reservoir to, long amount, out Reservoir nextFrom, out Reservoir nextTo)
    {
        var target = to;
        nextTo = to;
        var reason = from.TryTake(from.Resource, amount, out nextFrom) ?? target.TryAccept(from.Resource, amount, out nextTo);
        if (reason is not null)
        {
            (nextFrom, nextTo) = (from, to);
        }

        return reason;
    }

    /// <summary>A store of reservoirs that also refuses low level writes outside the bounds.</summary>
    public static ComponentStore<Reservoir> Register(SimulationWorld world, string name)
    {
        ArgumentNullException.ThrowIfNull(world);
        var store = world.RegisterComponent<Reservoir>(name);
        store.Require(BoundsRule, static (in Reservoir r) => r.IsValid);
        return store;
    }
}

public static class QuantityRejection
{
    public const string Missing = "quantity.missing";
    public const string Negative = "quantity.negative";
    public const string Incompatible = "quantity.incompatible";
    public const string Insufficient = "quantity.insufficient";
    public const string Capacity = "quantity.capacity";
}

/// <param name="Id">Who holds the reservoir.</param>
/// <param name="Resource">The resource the caller means; a reservoir of another one refuses.</param>
/// <param name="Amount">Base units; zero changes nothing.</param>
public readonly record struct QuantityChange(EntityId Id, DefinitionId<ResourceDefinition> Resource, long Amount);

/// <summary>Moves an amount of the source's resource to the target.</summary>
public readonly record struct QuantityTransfer(EntityId From, EntityId To, long Amount);

/// <summary>
/// Who builds the reservoir operations of a composition, so that a game with an aggregate policy routes every
/// change through compatible ones. <see cref="Quantities.Plain"/> keeps no aggregate.
/// </summary>
public interface IReservoirOperations
{
    Operation<QuantityChange, CommitResult> Consume(string name, ComponentStore<Reservoir> store);

    Operation<QuantityChange, CommitResult> Produce(string name, ComponentStore<Reservoir> store);

    Operation<QuantityTransfer, CommitResult> Transfer(string name, ComponentStore<Reservoir> from, ComponentStore<Reservoir> to);

    /// <summary>What <see cref="CanProduce"/> reads.</summary>
    AccessSet FeasibilityAccess(ComponentStore<Reservoir> store);

    /// <summary>Read only: null when producing would be accepted now, otherwise why not.</summary>
    string? CanProduce(SimContext context, ComponentStore<Reservoir> store, QuantityChange change);
}

/// <summary>
/// Reusable operations over reservoir stores. Define each once per store (pair) and compose by <c>Invoke</c>.
/// Every one checks before it writes; a refusal changes nothing.
/// </summary>
public static class Quantities
{
    /// <summary>The operations of this class, for compositions without an aggregate policy.</summary>
    public static IReservoirOperations Plain { get; } = new PlainOperations();

    public static Operation<QuantityChange, CommitResult> Consume(string name, ComponentStore<Reservoir> store) =>
        Composed.Atomic<QuantityChange>(name, AccessSet.Of(Access.Write(store)), (context, change) =>
        {
            var reservoirs = context.Write(store);
            if (!reservoirs.TryGet(change.Id, out var held))
            {
                return Decision.Reject(QuantityRejection.Missing);
            }

            if (held.TryTake(change.Resource, change.Amount, out var next) is { } reason)
            {
                return Decision.Reject(reason);
            }

            reservoirs.Set(change.Id, next);
            return Decision.Commit;
        });

    public static Operation<QuantityChange, CommitResult> Produce(string name, ComponentStore<Reservoir> store) =>
        Composed.Atomic<QuantityChange>(name, AccessSet.Of(Access.Write(store)), (context, change) =>
        {
            var reservoirs = context.Write(store);
            if (!reservoirs.TryGet(change.Id, out var held))
            {
                return Decision.Reject(QuantityRejection.Missing);
            }

            if (held.TryAccept(change.Resource, change.Amount, out var next) is { } reason)
            {
                return Decision.Reject(reason);
            }

            reservoirs.Set(change.Id, next);
            return Decision.Commit;
        });

    /// <summary>
    /// Conserves the total. Source and target may be different stores; a reservoir transferred onto itself
    /// is validated and left as it is.
    /// </summary>
    public static Operation<QuantityTransfer, CommitResult> Transfer(string name, ComponentStore<Reservoir> from, ComponentStore<Reservoir> to) =>
        Composed.Atomic<QuantityTransfer>(name, AccessSet.Of(Access.Write(from), Access.Write(to)), (context, transfer) =>
        {
            var sources = context.Write(from);
            var targets = context.Write(to);
            if (!sources.TryGet(transfer.From, out var source) || !targets.TryGet(transfer.To, out var target))
            {
                return Decision.Reject(QuantityRejection.Missing);
            }

            if (from == to && transfer.From == transfer.To)
            {
                return source.CanTake(source.Resource, transfer.Amount) is { } refused ? Decision.Reject(refused) : Decision.Commit;
            }

            if (Reservoir.TryTransfer(in source, in target, transfer.Amount, out var left, out var filled) is { } reason)
            {
                return Decision.Reject(reason);
            }

            sources.Set(transfer.From, left);
            targets.Set(transfer.To, filled);

            return Decision.Commit;
        });

    private sealed class PlainOperations : IReservoirOperations
    {
        public Operation<QuantityChange, CommitResult> Consume(string name, ComponentStore<Reservoir> store) => Quantities.Consume(name, store);

        public Operation<QuantityChange, CommitResult> Produce(string name, ComponentStore<Reservoir> store) => Quantities.Produce(name, store);

        public Operation<QuantityTransfer, CommitResult> Transfer(string name, ComponentStore<Reservoir> from, ComponentStore<Reservoir> to) =>
            Quantities.Transfer(name, from, to);

        public AccessSet FeasibilityAccess(ComponentStore<Reservoir> store) => AccessSet.Of(Access.Read(store));

        public string? CanProduce(SimContext context, ComponentStore<Reservoir> store, QuantityChange change) =>
            context.Read(store).TryGet(change.Id, out var held) ? held.CanAccept(change.Resource, change.Amount) : QuantityRejection.Missing;
    }
}
