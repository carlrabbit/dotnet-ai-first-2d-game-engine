using Engine.Gameplay.Items;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Projections;

public readonly record struct MassDelta(int Node, long Delta);

/// <summary>
/// The holder chains an evaluation knows, with their weights, for detached mass accounting by the same rule as
/// <see cref="MassPolicy"/>. Both legs of a change are summed per actual ancestor before any is judged.
/// </summary>
public sealed class MassBaseline
{
    private readonly (EntityId Id, int Parent, Weight Weight, bool Weighed, bool Accessible)[] _nodes;
    private readonly long[] _changes;
    private readonly int[] _touched;

    public MassBaseline(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _nodes = new (EntityId, int, Weight, bool, bool)[capacity];
        _changes = new long[capacity];
        _touched = new int[capacity];
    }

    public int Count { get; private set; }

    public void Clear() => Count = 0;

    public int Find(EntityId id)
    {
        for (var i = 0; i < Count; i++)
        {
            if (_nodes[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Records one node under an already recorded parent (-1 for none). False when full.</summary>
    public bool TryKnow(EntityId id, int parent, Weight? weight, out int node, bool accessible = true)
    {
        node = Find(id);
        if (node < 0)
        {
            if (Count == _nodes.Length)
            {
                return false;
            }

            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(parent, Count);
            node = Count++;
        }

        _nodes[node] = (id, parent, weight ?? default, weight.HasValue, accessible);
        return true;
    }

    /// <summary>Records an entity and everything around it from committed state.</summary>
    public bool TryGather(SimContext context, Inventory inventory, MassPolicy policy, EntityId id, out int node)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(policy);
        node = Find(id);
        if (node >= 0 || id.IsNone)
        {
            return true;
        }

        var parent = -1;
        var above = inventory.ParentOf(context, id);
        if (!above.IsNone && !TryGather(context, inventory, policy, above, out parent))
        {
            return false;
        }

        Weight? weight = context.Read(policy.Weights).TryGet(id, out var held) ? held : null;
        return TryKnow(id, parent, weight, out node);
    }

    /// <summary>The carried mass of one node in a branch.</summary>
    public long Carried(BranchSlices<MassDelta> deltas, int slot, int node)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        var carried = _nodes[node].Weight.Carried;
        foreach (var delta in deltas.Items(slot))
        {
            if (delta.Node == node)
            {
                return carried + delta.Delta;
            }
        }

        return carried;
    }

    /// <summary>
    /// Adds <paramref name="first"/> at <paramref name="a"/> and <paramref name="second"/> at
    /// <paramref name="b"/>, each with everything around them; either entity may be default.
    /// </summary>
    public string? TryChange(BranchSlices<MassDelta> deltas, int slot, EntityId a, long first, EntityId b, long second)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        var touched = 0;
        var reason = Sum(a, first, ref touched) ?? Sum(b, second, ref touched);
        var added = 0;
        for (var i = 0; i < touched && reason is null; i++)
        {
            var node = _touched[i];
            var change = _changes[node];
            if (change == 0)
            {
                continue;
            }

            ref var known = ref _nodes[node];
            reason = !known.Accessible ? ProjectionRejection.Access
                : !known.Weighed ? MassRejection.Unweighed
                : (known.Weight with { Carried = Carried(deltas, slot, node) }).CanCarry(change);
            added += IndexOf(deltas, slot, node) < 0 ? 1 : 0;
        }

        if (reason is null && deltas.Count(slot) + added > deltas.PerSlot)
        {
            reason = ProjectionRejection.Scratch;
        }

        for (var i = 0; i < touched; i++)
        {
            var node = _touched[i];
            var change = _changes[node];
            _changes[node] = 0;
            if (reason is not null || change == 0)
            {
                continue;
            }

            var index = IndexOf(deltas, slot, node);
            if (index < 0)
            {
                deltas.TryAdd(slot, new MassDelta(node, change));
            }
            else
            {
                ref var delta = ref deltas.At(slot, index);
                delta = delta with { Delta = delta.Delta + change };
            }
        }

        return reason;
    }

    private string? Sum(EntityId id, long change, ref int touched)
    {
        if (id.IsNone || change == 0)
        {
            return null;
        }

        var node = Find(id);
        if (node < 0)
        {
            return ProjectionRejection.Unknown;
        }

        for (; node >= 0; node = _nodes[node].Parent)
        {
            if (_touched.AsSpan(0, touched).IndexOf(node) < 0)
            {
                _touched[touched++] = node;
            }

            var sum = (Int128)_changes[node] + change;
            if (sum > long.MaxValue || sum < long.MinValue)
            {
                return MassRejection.Overflow;
            }

            _changes[node] = (long)sum;
        }

        return null;
    }

    private static int IndexOf(BranchSlices<MassDelta> deltas, int slot, int node)
    {
        var items = deltas.Items(slot);
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i].Node == node)
            {
                return i;
            }
        }

        return -1;
    }
}
