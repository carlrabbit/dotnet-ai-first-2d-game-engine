using System.Globalization;
using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>
/// The reservoir operations of a game with a mass policy: the same rules, and in the same scope the holder's
/// and its holders' totals. A resource of unit mass zero, such as energy, contributes nothing.
/// </summary>
public sealed class MassReservoirs : IReservoirOperations
{
    private readonly Inventory _inventory;
    private readonly MassPolicy _mass;
    private readonly Func<DefinitionId<ResourceDefinition>, long> _unitMass;

    /// <param name="inventory">An inventory composed with a mass policy.</param>
    /// <param name="unitMass">Mass of one base unit of a resource; not negative. Pass a cached delegate.</param>
    public MassReservoirs(Inventory inventory, Func<DefinitionId<ResourceDefinition>, long> unitMass)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(unitMass);
        _inventory = inventory;
        _mass = inventory.Mass ?? throw new ArgumentException("The inventory has no mass policy.", nameof(inventory));
        _unitMass = unitMass;
    }

    /// <summary>
    /// A save with a resource depends on its unit mass. The reservoir stores are the game's to declare, as is
    /// the resource catalog, with <see cref="SaveDeclarations.Definitions"/>.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.DefinitionFacts.Add((
            typeof(ResourceDefinition),
            (catalog, slot) => _unitMass(new(catalog, slot)).ToString(CultureInfo.InvariantCulture)));
    }

    public AccessSet FeasibilityAccess(ComponentStore<Reservoir> store) =>
        AccessSet.Union(AccessSet.Of(Access.Read(store)), _inventory.ReadAccess);

    public string? CanProduce(SimContext context, ComponentStore<Reservoir> store, QuantityChange change) =>
        Check(context, store, change, +1, out _, out _);

    public Operation<QuantityChange, CommitResult> Consume(string name, ComponentStore<Reservoir> store) => Change(name, store, -1);

    public Operation<QuantityChange, CommitResult> Produce(string name, ComponentStore<Reservoir> store) => Change(name, store, +1);

    public Operation<QuantityTransfer, CommitResult> Transfer(string name, ComponentStore<Reservoir> from, ComponentStore<Reservoir> to) =>
        Composed.Atomic<QuantityTransfer>(
            name,
            AccessSet.Union(AccessSet.Of(Access.Write(from), Access.Write(to)), _inventory.ReadAccess, _mass.WriteAccess),
            (context, transfer) =>
            {
                var sources = context.Write(from);
                var targets = context.Write(to);
                if (!sources.TryGet(transfer.From, out var source) || !targets.TryGet(transfer.To, out var target))
                {
                    return Decision.Reject(QuantityRejection.Missing);
                }

                var itself = from == to && transfer.From == transfer.To;
                if ((source.CanTake(source.Resource, transfer.Amount) ??
                    (itself ? null : target.CanAccept(source.Resource, transfer.Amount))) is { } reason)
                {
                    return Decision.Reject(reason);
                }

                if (itself)
                {
                    return Decision.Commit;
                }

                if (!TryMass(source.Resource, transfer.Amount, out var mass))
                {
                    return Decision.Reject(MassRejection.Overflow);
                }

                if (_mass.Check(context, _inventory, transfer.From, -mass, transfer.To, mass) is { } heavy)
                {
                    return Decision.Reject(heavy);
                }

                sources.Set(transfer.From, source with { Amount = source.Amount - transfer.Amount });
                targets.Set(transfer.To, target with { Amount = target.Amount + transfer.Amount });
                _mass.Apply(context, _inventory, transfer.From, -mass, transfer.To, mass);
                return Decision.Commit;
            });

    /// <summary>
    /// Adds a reservoir with its initial content to an entity being created, inside an atomic scope. Null when
    /// done; otherwise the reason, with nothing added.
    /// </summary>
    public string? Initialize(SimContext context, ComponentStore<Reservoir> store, EntityId id, in Reservoir reservoir)
    {
        if (!reservoir.IsValid)
        {
            return Reservoir.BoundsRule;
        }

        if (!TryMass(reservoir.Resource, reservoir.Amount, out var mass))
        {
            return MassRejection.Overflow;
        }

        if (_mass.Check(context, _inventory, id, mass, default, 0) is { } reason)
        {
            return reason;
        }

        context.Write(store).Add(id, reservoir);
        _mass.Apply(context, _inventory, id, mass, default, 0);
        return null;
    }

    private Operation<QuantityChange, CommitResult> Change(string name, ComponentStore<Reservoir> store, int sign) =>
        Composed.Atomic<QuantityChange>(
            name,
            AccessSet.Union(AccessSet.Of(Access.Write(store)), _inventory.ReadAccess, _mass.WriteAccess),
            (context, change) =>
            {
                if (Check(context, store, change, sign, out var held, out var mass) is { } reason)
                {
                    return Decision.Reject(reason);
                }

                context.Write(store).Set(change.Id, held with { Amount = held.Amount + (sign * change.Amount) });
                _mass.Apply(context, _inventory, change.Id, mass, default, 0);
                return Decision.Commit;
            });

    private string? Check(
        SimContext context, ComponentStore<Reservoir> store, QuantityChange change, int sign, out Reservoir held, out long delta)
    {
        delta = 0;
        if (!context.Read(store).TryGet(change.Id, out held))
        {
            return QuantityRejection.Missing;
        }

        if ((sign < 0 ? held.CanTake(change.Resource, change.Amount) : held.CanAccept(change.Resource, change.Amount)) is { } reason)
        {
            return reason;
        }

        if (!TryMass(change.Resource, change.Amount, out var mass))
        {
            return MassRejection.Overflow;
        }

        delta = sign * mass;
        return _mass.Check(context, _inventory, change.Id, delta, default, 0);
    }

    private bool TryMass(DefinitionId<ResourceDefinition> resource, long amount, out long mass)
    {
        var product = (Int128)amount * _unitMass(resource);
        var fits = product >= 0 && product <= long.MaxValue;
        mass = fits ? (long)product : 0;
        return fits;
    }
}
