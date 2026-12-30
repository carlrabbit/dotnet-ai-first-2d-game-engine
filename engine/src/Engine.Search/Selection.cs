namespace Engine.Search;

/// <summary>A fixed capacity list of candidates. A full buffer refuses; it never grows.</summary>
public sealed class CandidateBuffer<T>
{
    private readonly T[] _items;

    public CandidateBuffer(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _items = new T[capacity];
    }

    public int Count { get; private set; }

    public int Capacity => _items.Length;

    /// <summary>Candidates refused since the last <see cref="Clear"/> because the buffer was full.</summary>
    public int Refused { get; private set; }

    public ReadOnlySpan<T> Items => _items.AsSpan(0, Count);

    public ref readonly T this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Count, nameof(index));
            return ref _items[index];
        }
    }

    public bool TryAdd(in T candidate)
    {
        if (Count == _items.Length)
        {
            Refused++;
            return false;
        }

        _items[Count++] = candidate;
        return true;
    }

    /// <summary>Copies every candidate, or nothing when <paramref name="destination"/> is too short.</summary>
    public bool TryCopyTo(Span<T> destination, out int required)
    {
        required = Count;
        return Items.TryCopyTo(destination);
    }

    public void Clear()
    {
        _items.AsSpan(0, Count).Clear();
        Count = 0;
        Refused = 0;
    }
}

/// <summary>A side effect free test of one value.</summary>
public interface IPredicate<T>
{
    bool Matches(in T value);
}

/// <summary>Orders two values; a negative result means <paramref name="left"/> is preferred.</summary>
public interface IRank<T>
{
    int Compare(in T left, in T right);
}

/// <summary>The ordering key of one value.</summary>
public interface IKeySelector<T, TKey>
{
    TKey Select(in T value);
}

public readonly struct Always<T> : IPredicate<T>
{
    public bool Matches(in T value) => true;
}

public readonly struct And<T, TLeft, TRight>(TLeft left, TRight right) : IPredicate<T>
    where TLeft : IPredicate<T>
    where TRight : IPredicate<T>
{
    public bool Matches(in T value) => left.Matches(value) && right.Matches(value);
}

public readonly struct Or<T, TLeft, TRight>(TLeft left, TRight right) : IPredicate<T>
    where TLeft : IPredicate<T>
    where TRight : IPredicate<T>
{
    public bool Matches(in T value) => left.Matches(value) || right.Matches(value);
}

public readonly struct Not<T, TInner>(TInner inner) : IPredicate<T>
    where TInner : IPredicate<T>
{
    public bool Matches(in T value) => !inner.Matches(value);
}

/// <summary>Smaller keys are preferred.</summary>
public readonly struct Ascending<T, TKey, TSelector>(TSelector selector) : IRank<T>
    where TKey : IComparable<TKey>
    where TSelector : IKeySelector<T, TKey>
{
    public int Compare(in T left, in T right) => selector.Select(left).CompareTo(selector.Select(right));
}

/// <summary>Larger keys are preferred.</summary>
public readonly struct Descending<T, TKey, TSelector>(TSelector selector) : IRank<T>
    where TKey : IComparable<TKey>
    where TSelector : IKeySelector<T, TKey>
{
    public int Compare(in T left, in T right) => selector.Select(right).CompareTo(selector.Select(left));
}

/// <summary>Lexicographic order: <typeparamref name="TSecond"/> only separates what the first holds equal.</summary>
public readonly struct Then<T, TFirst, TSecond>(TFirst first, TSecond second) : IRank<T>
    where TFirst : IRank<T>
    where TSecond : IRank<T>
{
    public int Compare(in T left, in T right)
    {
        var result = first.Compare(left, right);
        return result != 0 ? result : second.Compare(left, right);
    }
}

/// <summary>Direct selection over a finite set, without planning. Ties keep the earliest candidate.</summary>
public static class Selection
{
    public static bool TryBest<T, TFilter, TRank>(
        ReadOnlySpan<T> candidates, TFilter filter, TRank rank, out int index)
        where TFilter : IPredicate<T>
        where TRank : IRank<T>
    {
        index = -1;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (filter.Matches(candidates[i]) && (index < 0 || rank.Compare(candidates[i], candidates[index]) < 0))
            {
                index = i;
            }
        }

        return index >= 0;
    }
}
