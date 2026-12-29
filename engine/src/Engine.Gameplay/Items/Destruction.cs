using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>What happens to what a destroyed entity holds.</summary>
public enum ContentsDisposition
{
    /// <summary>Destroy only something empty.</summary>
    Refuse,

    /// <summary>Move contents, attached items and stock into another holder first, under its rules.</summary>
    Transfer,

    /// <summary>Destroy everything inside, at any depth.</summary>
    DestroyContents,
}

/// <param name="Target">What is destroyed. It need not be an item: a holder is destroyed the same way.</param>
/// <param name="Contents">The disposition of everything inside.</param>
/// <param name="Into">The receiving holder of <see cref="ContentsDisposition.Transfer"/>.</param>
public readonly record struct DestroyItem(EntityId Target, ContentsDisposition Contents, EntityId Into = default, EntityId Actor = default);

public sealed partial class Inventory
{
    /// <summary>Whether a holder has stock of any registered kind.</summary>
    public bool HoldsStock(SimContext context, EntityId holder)
    {
        foreach (var ledger in _ledgers)
        {
            if (ledger.Holds(context, holder))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Turns the stock of a holder into collections inside it.</summary>
    internal string? MaterializeStock(SimContext context, EntityId holder)
    {
        foreach (var ledger in _ledgers)
        {
            if (ledger.MaterializeAll(context, holder) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <summary>Any one direct content, default when empty. Taking one at a time never changes what is enumerated.</summary>
    internal EntityId FirstContent(SimContext context, EntityId holder, out int role)
    {
        foreach (var entry in context.Read(Locations).To(holder))
        {
            role = entry.Value.Role;
            return entry.Source;
        }

        role = 0;
        return default;
    }

    private Decision DestroyBody(SimContext context, DestroyItem destroy)
    {
        var target = destroy.Target;
        if (!context.IsAlive(target))
        {
            return Decision.Reject(InventoryRejection.Gone);
        }

        var parent = ParentOf(context, target, out var role);
        if ((Authorize(context, destroy.Actor, parent) ?? Authorize(context, destroy.Actor, target)) is { } denied)
        {
            return Decision.Reject(denied);
        }

        var empty = Contents(context, target).Count == 0 && !HoldsStock(context, target);
        switch (destroy.Contents)
        {
            case ContentsDisposition.Refuse when !empty:
                return Decision.Reject(InventoryRejection.NotEmpty);

            case ContentsDisposition.Transfer:
                if (!context.IsAlive(destroy.Into) || IsWithin(context, destroy.Into, target))
                {
                    return Decision.Reject(context.IsAlive(destroy.Into) ? InventoryRejection.Cycle : InventoryRejection.Gone);
                }

                for (var child = FirstContent(context, target, out _); !child.IsNone; child = FirstContent(context, target, out _))
                {
                    var move = new MoveItem(child, target, destroy.Into, 0, destroy.Actor);
                    if (CheckMove(context, in move, placed: false, out var plan) is { } refused)
                    {
                        return Decision.Reject(refused);
                    }

                    Apply(context, in move, in plan);
                }

                foreach (var ledger in _ledgers)
                {
                    if (ledger.TransferAll(context, target, destroy.Into, destroy.Actor) is { } refused)
                    {
                        return Decision.Reject(refused);
                    }
                }

                break;

            case ContentsDisposition.Refuse:
            case ContentsDisposition.DestroyContents:
                break;

            default:
                return Decision.Reject(InventoryRejection.Amount);
        }

        // What is left inside leaves the surrounding totals once, with the target, not once per descendant.
        if (!parent.IsNone)
        {
            if (CheckRelease(context, target, parent, destroy.Actor, out var plan) is { } reason)
            {
                return Decision.Reject(reason);
            }

            ApplyRelease(context, target, in plan);
        }

        return DestroyTree(context, target, destroy.Actor);
    }

    // Iterative and leaf first: descend while there is a content, destroy the leaf, return to its holder.
    private Decision DestroyTree(SimContext context, EntityId root, EntityId actor)
    {
        var node = root;
        while (true)
        {
            var child = FirstContent(context, node, out var role);
            if (!child.IsNone)
            {
                if (Access?.Check(context, actor, child) is { } denied)
                {
                    return Decision.Reject(denied);
                }

                node = child;
                continue;
            }

            var holder = ParentOf(context, node, out role);
            foreach (var ledger in _ledgers)
            {
                ledger.Discard(context, node);
            }

            Unlink(context, node, holder, role);
            context.DestroyEntity(node);
            if (node == root)
            {
                return Decision.Commit;
            }

            node = holder;
        }
    }
}
