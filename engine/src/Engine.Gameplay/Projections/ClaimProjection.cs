using Engine.Gameplay.Coordination;
using Engine.Search;

namespace Engine.Gameplay.Projections;

/// <summary>What one branch holds of one baseline pool.</summary>
public readonly record struct ClaimDelta(int Entry, long Held);

/// <summary>
/// The claims an evaluating actor knows of: per pool what it believes is available, what it knows others hold and
/// what its current plan holds. What is not listed is unknown. Filled during gather from whatever the actor may
/// see, and not changed while branches use it. Admission is judged as <see cref="ClaimRules"/> judges it live;
/// live commitment judges again.
/// </summary>
public sealed class ClaimBaseline<TPool>
    where TPool : unmanaged, IEquatable<TPool>
{
    private readonly (TPool Pool, PoolAvailability Available, long Others, long Held, long Replaceable)[] _entries;

    public ClaimBaseline(int capacity, bool exclusive = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _entries = new (TPool, PoolAvailability, long, long, long)[capacity];
        Exclusive = exclusive;
    }

    public bool Exclusive { get; }

    public int Count { get; private set; }

    public void Clear() => Count = 0;

    /// <summary>
    /// False when the baseline is full. A repeated pool keeps one entry with the newer knowledge.
    /// <paramref name="held"/> is what every branch starts holding. <paramref name="replaceable"/> is what an
    /// undertaking the branch's plan would replace holds now: it is not part of what the branch holds, but a branch
    /// total up to it is no growth, as for a live replacement. It must not also be counted in
    /// <paramref name="others"/>.
    /// </summary>
    public bool TryKnow(TPool pool, PoolAvailability available, long others, long held = 0, long replaceable = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(others);
        ArgumentOutOfRangeException.ThrowIfNegative(held);
        ArgumentOutOfRangeException.ThrowIfNegative(replaceable);
        var entry = Find(pool);
        if (entry < 0)
        {
            if (Count == _entries.Length)
            {
                return false;
            }

            entry = Count++;
        }

        _entries[entry] = (pool, available, others, held, replaceable);
        return true;
    }

    public int Find(TPool pool)
    {
        for (var i = 0; i < Count; i++)
        {
            if (_entries[i].Pool.Equals(pool))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>What the branch's plan holds of a known pool.</summary>
    public bool TryHeld(BranchSlices<ClaimDelta> deltas, int slot, TPool pool, out long held)
    {
        var entry = Find(pool);
        held = entry < 0 ? 0 : Held(deltas, slot, entry);
        return entry >= 0;
    }

    /// <summary>What a branch could still claim of a known pool: none when availability is not known.</summary>
    public bool TryFree(BranchSlices<ClaimDelta> deltas, int slot, TPool pool, out long free)
    {
        var entry = Find(pool);
        free = 0;
        if (entry < 0 || _entries[entry].Available.Status != PoolStatus.Known)
        {
            return false;
        }

        var (_, available, others, _, replaceable) = _entries[entry];
        var held = Held(deltas, slot, entry);

        // The largest total the branch may hold. Every term is made nonnegative before it is subtracted.
        var capacity = Math.Max(0, available.Amount);
        var most = Exclusive
            ? Math.Max(Math.Min(1, replaceable), others == 0 ? Math.Min(1, capacity) : 0)
            : Math.Max(replaceable, capacity > others ? capacity - others : 0);
        free = most > held ? most - held : 0;
        if (Exclusive && held != 0)
        {
            free = 0;
        }

        return true;
    }

    /// <summary>Adds to the branch's claim of one pool, as a live replacement that grows only that pool would.</summary>
    public string? TryAdd(BranchSlices<ClaimDelta> deltas, int slot, TPool pool, long amount)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        var entry = Find(pool);
        if (entry < 0)
        {
            return ProjectionRejection.Unknown;
        }

        var (_, available, others, initial, replaceable) = _entries[entry];
        var had = Held(deltas, slot, entry);
        if (long.MaxValue - had < amount)
        {
            return ClaimRejection.Amount;
        }

        if (ClaimRules.Judge(available, Exclusive, others, Math.Max(had, replaceable), had + amount) is { } refusal)
        {
            return refusal;
        }

        var index = IndexOf(deltas, slot, entry);
        if (index >= 0)
        {
            deltas.At(slot, index) = new(entry, had + amount);
        }
        else if (had + amount != initial && !deltas.TryAdd(slot, new(entry, had + amount)))
        {
            return ProjectionRejection.Scratch;
        }

        return null;
    }

    /// <summary>
    /// Makes the branch's claims exactly <paramref name="proposals"/>, as a live replacement would: all of it or,
    /// with a reason, nothing. A pool the baseline does not list is unknown.
    /// </summary>
    public string? TryReplace(BranchSlices<ClaimDelta> deltas, int slot, ReadOnlySpan<ClaimProposal<TPool>> proposals)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        foreach (var proposal in proposals)
        {
            if (proposal.Amount < 0)
            {
                return ClaimRejection.Amount;
            }

            if (proposal.Amount > 0 && Find(proposal.Pool) < 0)
            {
                return ProjectionRejection.Unknown;
            }
        }

        var needed = 0;
        for (var entry = 0; entry < Count; entry++)
        {
            if (Wanted(proposals, _entries[entry].Pool) is not { } next)
            {
                return ClaimRejection.Amount;
            }

            var had = Held(deltas, slot, entry);
            var (_, available, others, _, replaceable) = _entries[entry];
            if (ClaimRules.Judge(available, Exclusive, others, Math.Max(had, replaceable), next) is { } refusal)
            {
                return refusal;
            }

            needed += next != had && IndexOf(deltas, slot, entry) < 0 ? 1 : 0;
        }

        if (deltas.Count(slot) + needed > deltas.PerSlot)
        {
            return ProjectionRejection.Scratch;
        }

        for (var entry = 0; entry < Count; entry++)
        {
            var next = Wanted(proposals, _entries[entry].Pool)!.Value;
            var index = IndexOf(deltas, slot, entry);
            if (index >= 0)
            {
                deltas.At(slot, index) = new(entry, next);
            }
            else if (next != _entries[entry].Held)
            {
                deltas.TryAdd(slot, new(entry, next));
            }
        }

        return null;
    }

    // The total asked of one pool; null on overflow.
    private static long? Wanted(ReadOnlySpan<ClaimProposal<TPool>> proposals, TPool pool)
    {
        var total = 0L;
        foreach (var proposal in proposals)
        {
            if (proposal.Pool.Equals(pool))
            {
                if (long.MaxValue - total < proposal.Amount)
                {
                    return null;
                }

                total += proposal.Amount;
            }
        }

        return total;
    }

    private long Held(BranchSlices<ClaimDelta> deltas, int slot, int entry)
    {
        var index = IndexOf(deltas, slot, entry);
        return index < 0 ? _entries[entry].Held : deltas.At(slot, index).Held;
    }

    private static int IndexOf(BranchSlices<ClaimDelta> deltas, int slot, int entry)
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
}
