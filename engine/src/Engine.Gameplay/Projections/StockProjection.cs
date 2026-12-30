using Engine.Gameplay.Items;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Gameplay.Projections;

/// <summary>Why a detached change was not applied. Each leaves the projection as it was.</summary>
public static class ProjectionRejection
{
    /// <summary>The value was not gathered or is not known. It is not zero.</summary>
    public const string Unknown = "projection.unknown";

    public const string Access = "projection.access";

    /// <summary>The branch's fixed delta slice or the baseline is full: the evaluation is incomplete.</summary>
    public const string Scratch = "projection.scratch";

    /// <summary>The operation has no detached form.</summary>
    public const string Unsupported = "projection.unsupported";
}

public readonly record struct StockDelta(int Entry, long Delta);

/// <summary>
/// The bounded stock an evaluation knows: an amount per holder and definition. What is not listed is unknown;
/// an empty stock is listed with zero. Filled during gather and not changed while branches use it.
/// </summary>
public sealed class StockBaseline<TDefinition>
    where TDefinition : class, IDefinition
{
    private readonly (EntityId Holder, DefinitionId<TDefinition> Definition, long Amount)[] _entries;

    public StockBaseline(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _entries = new (EntityId, DefinitionId<TDefinition>, long)[capacity];
    }

    public int Count { get; private set; }

    public void Clear() => Count = 0;

    /// <summary>False when the baseline is full. A repeated pair keeps one entry with the newer amount.</summary>
    public bool TryKnow(EntityId holder, DefinitionId<TDefinition> definition, long amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        var entry = Find(holder, definition);
        if (entry < 0)
        {
            if (Count == _entries.Length)
            {
                return false;
            }

            entry = Count++;
        }

        _entries[entry] = (holder, definition, amount);
        return true;
    }

    public int Find(EntityId holder, DefinitionId<TDefinition> definition)
    {
        for (var i = 0; i < Count; i++)
        {
            if (_entries[i].Holder == holder && _entries[i].Definition == definition)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The amount of one branch, or false when the pair is unknown.</summary>
    public bool TryAmount(
        BranchSlices<StockDelta> deltas, int slot, EntityId holder, DefinitionId<TDefinition> definition, out long amount)
    {
        var entry = Find(holder, definition);
        amount = entry < 0 ? 0 : Amount(deltas, slot, entry);
        return entry >= 0;
    }

    /// <summary>Adds a signed change to one branch: never negative, never overflowing, never twice spent.</summary>
    public string? TryChange(
        BranchSlices<StockDelta> deltas, int slot, EntityId holder, DefinitionId<TDefinition> definition, long change)
    {
        var entry = Find(holder, definition);
        if (entry < 0)
        {
            return ProjectionRejection.Unknown;
        }

        return Check(deltas, slot, entry, change) ?? Apply(deltas, slot, entry, change);
    }

    /// <summary>Both legs or neither.</summary>
    public string? TryTransfer(
        BranchSlices<StockDelta> deltas,
        int slot,
        EntityId from,
        EntityId to,
        DefinitionId<TDefinition> definition,
        long amount)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        var source = Find(from, definition);
        var target = Find(to, definition);
        if (source < 0 || target < 0)
        {
            return ProjectionRejection.Unknown;
        }

        if (amount < 0)
        {
            return QuantityRejection.Negative;
        }

        var reason = Check(deltas, slot, source, -amount) ?? (source == target ? null : Check(deltas, slot, target, amount));
        if (reason is not null || source == target)
        {
            return reason;
        }

        var needed = (IndexOf(deltas, slot, source) < 0 ? 1 : 0) + (IndexOf(deltas, slot, target) < 0 ? 1 : 0);
        return deltas.Count(slot) + needed > deltas.PerSlot
            ? ProjectionRejection.Scratch
            : Apply(deltas, slot, source, -amount) ?? Apply(deltas, slot, target, amount);
    }

    private long Amount(BranchSlices<StockDelta> deltas, int slot, int entry)
    {
        var index = IndexOf(deltas, slot, entry);
        return _entries[entry].Amount + (index < 0 ? 0 : deltas.At(slot, index).Delta);
    }

    private string? Check(BranchSlices<StockDelta> deltas, int slot, int entry, long change)
    {
        var next = (Int128)Amount(deltas, slot, entry) + change;
        return next < 0 ? QuantityRejection.Insufficient : next > long.MaxValue ? QuantityRejection.Capacity : null;
    }

    private static int IndexOf(BranchSlices<StockDelta> deltas, int slot, int entry)
    {
        var items = deltas.Items(slot);
        for (var i = 0; i < items.Length; i++)
        {
            if (items[i].Entry == entry)
            {
                return i;
            }
        }

        return -1;
    }

    private static string? Apply(BranchSlices<StockDelta> deltas, int slot, int entry, long change)
    {
        var index = IndexOf(deltas, slot, entry);
        if (index >= 0)
        {
            ref var delta = ref deltas.At(slot, index);
            delta = delta with { Delta = delta.Delta + change };
            return null;
        }

        return deltas.TryAdd(slot, new StockDelta(entry, change)) ? null : ProjectionRejection.Scratch;
    }
}
