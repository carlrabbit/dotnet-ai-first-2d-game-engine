using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>
/// The mass of one entity in whole game units. <paramref name="Carried"/> is everything it holds, directly or
/// deeper: contained and attached entities, stock and weighed reservoirs. <paramref name="Limit"/> bounds what
/// may be added to it.
/// </summary>
public readonly record struct Weight(long Own, long Carried, long Limit)
{
    public long Total => Own + Carried;

    public bool IsValid => Own >= 0 && Carried >= 0 && Limit >= 0 && Own <= long.MaxValue - Carried;

    /// <summary>
    /// Null when the net change of carried mass is acceptable; the one rule of live and detached accounting.
    /// A zero delta is always accepted, and removals stay possible on a holder already over its limit.
    /// </summary>
    public string? CanCarry(long delta)
    {
        if (delta > 0)
        {
            return delta > Limit - Carried ? MassRejection.Capacity
                : delta > long.MaxValue - Own - Carried ? MassRejection.Overflow
                : null;
        }

        return delta < -Carried ? MassRejection.Inconsistent : null;
    }
}

public static class MassRejection
{
    public const string Capacity = "mass.capacity";
    public const string Unweighed = "mass.unweighed";
    public const string Overflow = "mass.overflow";

    /// <summary>A removal would take more than is recorded, so a trusted write bypassed the policy.</summary>
    public const string Inconsistent = "mass.inconsistent";
}

/// <summary>
/// The optional additive mass policy: incremental totals on every holder. A change is a net delta at up to two
/// starting entities, applied to them and everything around them in one walk each; descendants are never
/// visited. Limits are judged on the net delta per entity, so moving something between two pockets of a full
/// backpack is accepted.
/// </summary>
public sealed class MassPolicy
{
    public MassPolicy(SimulationWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Weights = world.RegisterComponent<Weight>("inventory.weights");
        Weights.Require("weight.bounds", static (in Weight w) => w.IsValid);
        ReadAccess = AccessSet.Of(Access.Read(Weights));
        WriteAccess = AccessSet.Of(Access.Write(Weights));
    }

    public ComponentStore<Weight> Weights { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Weights);
    }

    public AccessSet ReadAccess { get; }

    public AccessSet WriteAccess { get; }

    internal void Weigh(SimContext context, EntityId id, long own, long limit) =>
        context.Write(Weights).Add(id, new Weight(own, 0, limit));

    internal bool TryTotal(SimContext context, EntityId id, out long total)
    {
        var found = context.Read(Weights).TryGet(id, out var weight);
        total = found ? weight.Total : 0;
        return found;
    }

    /// <summary>
    /// Changes an entity's own mass, leaving what it carries. The caller has weighed it, checked that the sum
    /// fits and accounts for its holders.
    /// </summary>
    internal void AdjustOwn(SimContext context, EntityId id, long delta)
    {
        var weights = context.Write(Weights);
        var weight = weights.Get(id);
        weights.Set(id, weight with { Own = weight.Own + delta });
    }

    /// <summary>
    /// Read only. Null when adding <paramref name="first"/> at <paramref name="a"/> and
    /// <paramref name="second"/> at <paramref name="b"/>, each with everything around them, is accepted. Either
    /// entity may be default.
    /// </summary>
    internal string? Check(SimContext context, Inventory inventory, EntityId a, long first, EntityId b, long second) =>
        Walk(context, inventory, a, first, b, second, apply: false);

    /// <summary>Applies a delta that <see cref="Check"/> accepted against the same state.</summary>
    internal void Apply(SimContext context, Inventory inventory, EntityId a, long first, EntityId b, long second)
    {
        if (Walk(context, inventory, a, first, b, second, apply: true) is { } reason)
        {
            // Unreachable after a successful check; a failure here must not commit half a change.
            throw new SimulationException(reason, "A mass change was applied without a successful check.");
        }
    }

    // All state of the walk is on the stack, so concurrent checks share nothing.
    private string? Walk(
        SimContext context, Inventory inventory, EntityId a, long first, EntityId b, long second, bool apply)
    {
        if (a == b)
        {
            (first, second, b) = (first + second, 0, default);
        }

        var depthA = Depth(context, inventory, a);
        var depthB = Depth(context, inventory, b);
        string? reason = null;

        // The parts below the nearest common holder take one delta each, the rest the net of both.
        for (; depthA > depthB && reason is null; depthA--)
        {
            reason = Node(context, a, first, apply);
            a = inventory.ParentOf(context, a);
        }

        for (; depthB > depthA && reason is null; depthB--)
        {
            reason = Node(context, b, second, apply);
            b = inventory.ParentOf(context, b);
        }

        while (a != b && reason is null)
        {
            reason = Node(context, a, first, apply) ?? Node(context, b, second, apply);
            a = inventory.ParentOf(context, a);
            b = inventory.ParentOf(context, b);
        }

        if (reason is not null || a.IsNone)
        {
            return reason;
        }

        var net = (Int128)first + second;
        if (net > long.MaxValue || net < long.MinValue)
        {
            return MassRejection.Overflow;
        }

        for (; !a.IsNone && reason is null; a = inventory.ParentOf(context, a))
        {
            reason = Node(context, a, (long)net, apply);
        }

        return reason;
    }

    private static int Depth(SimContext context, Inventory inventory, EntityId id)
    {
        var depth = 0;
        for (; !id.IsNone; id = inventory.ParentOf(context, id))
        {
            depth++;
        }

        return depth;
    }

    private string? Node(SimContext context, EntityId id, long delta, bool apply)
    {
        if (delta == 0)
        {
            return null;
        }

        if (!context.Read(Weights).TryGet(id, out var weight))
        {
            return MassRejection.Unweighed;
        }

        if (weight.CanCarry(delta) is { } reason)
        {
            return reason;
        }

        if (apply)
        {
            context.Write(Weights).Set(id, weight with { Carried = weight.Carried + delta });
        }

        return null;
    }
}
