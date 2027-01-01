using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>A holder only its owner may take from or put into.</summary>
public readonly record struct Owned(EntityId Owner);

public sealed class OwnerAccess : IAccessPolicy
{
    public OwnerAccess(SimulationWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Owners = world.RegisterComponent<Owned>("inventory.owners");
        Access = AccessSet.Of(Engine.Simulation.Access.Read(Owners));
    }

    public ComponentStore<Owned> Owners { get; }

    public AccessSet Access { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Owners);
    }

    public string? Check(SimContext context, EntityId actor, EntityId holder) =>
        context.Read(Owners).TryGet(holder, out var owned) && owned.Owner != actor ? InventoryRejection.Denied : null;
}
