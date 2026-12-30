namespace Engine.Search;

public enum SearchStrategy
{
    /// <summary>Expands the best ranked frontier state first; a full frontier stops the search.</summary>
    BestFirst,

    /// <summary>Expands one depth at a time and keeps the best ranked of the next; dropping is lossy.</summary>
    Beam,
}

/// <summary>Why a search returned.</summary>
public enum SearchTermination
{
    Exhausted,
    Solution,
    Expansions,
    Attempts,
    History,
    Frontier,
    Branches,
    Table,
    Cancelled,
}

/// <summary>The fixed storage of one search engine.</summary>
public sealed record SearchCapacity
{
    public int Depth { get; init; } = 8;

    /// <summary>Admitted states besides the root.</summary>
    public int History { get; init; } = 512;

    public int Frontier { get; init; } = 64;

    public int Beam { get; init; } = 16;

    /// <summary>Live branch slots: at least the frontier plus two, or twice the beam plus one.</summary>
    public int Branches { get; init; } = 66;

    /// <summary>Entries of the duplicate table.</summary>
    public int Keys { get; init; } = 513;

    public static SearchCapacity BestFirst { get; } = new();

    public static SearchCapacity BeamSearch { get; } = new() { Branches = 33 };
}

/// <summary>The budgets and choices of one run. Every budget is deterministic; none is a time limit.</summary>
public readonly record struct SearchOptions
{
    public SearchOptions()
    {
    }

    public SearchStrategy Strategy { get; init; } = SearchStrategy.BestFirst;

    public int MaxExpansions { get; init; } = 128;

    /// <summary>Generations attempted, refused and duplicate ones included.</summary>
    public int MaxAttempts { get; init; } = 512;

    public int MaxDepth { get; init; } = 8;

    public bool StopAtFirst { get; init; }

    /// <summary>Prunes by the domain's optimistic bound once a solution is held.</summary>
    public bool Bound { get; init; }

    /// <summary>Drops a state whose key was reached at least as well and as shallowly.</summary>
    public bool Deduplicate { get; init; } = true;

    /// <summary>Additionally asks the domain's dominance proof. Scans the key table.</summary>
    public bool Dominance { get; init; }

    /// <summary>A full key table stops checking for duplicates instead of stopping the search.</summary>
    public bool ContinueWithoutKeys { get; init; }
}

public record struct SearchCounters
{
    public int Expansions;
    public int Attempts;
    public int Admitted;
    public int Refused;
    public int Duplicates;
    public int Reopened;
    public int Dominated;
    public int BoundQueries;
    public int BoundPruned;
    public int BeamPruned;
    public int Stale;
    public int DepthCut;
    public int Overflows;

    /// <summary>Successors whose possibility the gathered knowledge could not decide.</summary>
    public int Unknown;

    public int History;
    public int FrontierHighWater;
    public int BranchHighWater;
    public bool KeysDisabled;
}

/// <summary>
/// What a search found and why it stopped. <see cref="Complete"/> means every modeled alternative within the
/// depth limit was covered without loss. <see cref="Uncertain"/> means knowledge relevant to the problem was
/// missing. Only when <see cref="Conclusive"/> is a missing solution proof of none, and the incumbent the best.
/// A found incumbent is usable either way.
/// </summary>
public readonly record struct SearchResult<TScore>(
    bool Found,
    SearchTermination Termination,
    bool Complete,
    TScore Score,
    int PlanLength,
    SearchCounters Counters,
    bool Uncertain)
    where TScore : unmanaged
{
    public bool Conclusive => Complete && !Uncertain;
}

/// <summary>
/// The authored meaning of a search. Every member is a synchronous, side effect free function of detached
/// values and of the data gathered for the evaluation.
/// </summary>
public interface ISearchDomain<TScalar, TAction, TScore, TKey>
    where TScalar : unmanaged
    where TAction : unmanaged
    where TScore : unmanaged
    where TKey : unmanaged, IEquatable<TKey>
{
    void Initialize(BranchWriter<TScalar> root);

    /// <summary>Offers each successor through <paramref name="expansion"/> until it refuses to begin one.</summary>
    void Expand(BranchView<TScalar> parent, SearchExpansion<TScalar, TAction> expansion);

    bool IsGoal(BranchView<TScalar> state);

    /// <summary>A further condition a goal state must meet to be a solution.</summary>
    bool Accepts(BranchView<TScalar> state) => true;

    /// <summary>
    /// Whether a solution is still expanded, because something beyond it may be better. False ends the path
    /// there. Asked only of accepted goal states.
    /// </summary>
    bool ContinuesPast(BranchView<TScalar> state) => false;

    /// <summary>
    /// True when the gathered input lacks a fact that could change the outcome of this problem. The domain
    /// decides what is relevant; asked once per run.
    /// </summary>
    bool HasUnknowns => false;

    /// <summary>A sound intermediate constraint: false only when no continuation can be a solution.</summary>
    bool IsViable(BranchView<TScalar> state) => true;

    /// <summary>The order of exploration.</summary>
    TScore Rank(BranchView<TScalar> state);

    /// <summary>The value of a solution, or of the path that led to a state.</summary>
    TScore Score(BranchView<TScalar> state);

    /// <summary>Negative when <paramref name="left"/> should be explored first.</summary>
    int CompareRank(in TScore left, in TScore right);

    /// <summary>Negative when <paramref name="left"/> is the better solution.</summary>
    int CompareScore(in TScore left, in TScore right);

    /// <summary>A score no solution reachable from the state can improve on. Unavailable never prunes.</summary>
    bool TryBound(BranchView<TScalar> state, out TScore optimistic)
    {
        optimistic = default;
        return false;
    }

    /// <summary>A detached identity of everything about a state that its future depends on.</summary>
    bool TryKey(BranchView<TScalar> state, out TKey key)
    {
        key = default;
        return false;
    }

    /// <summary>
    /// True only when every continuation of <paramref name="worse"/> is matched by one of
    /// <paramref name="better"/> at least as good.
    /// </summary>
    bool Dominates(in TKey better, in TKey worse) => false;
}

/// <summary>Receives the successors of one expansion.</summary>
public abstract class SearchHost<TScalar, TAction>
    where TScalar : unmanaged
    where TAction : unmanaged
{
    internal abstract bool IsStopped { get; }

    internal abstract bool Begin(in TAction action, out BranchWriter<TScalar> child);

    internal abstract void Settle(SuccessorDisposition disposition);
}

internal enum SuccessorDisposition
{
    Admit,
    Refuse,
    Overflow,
    Unknown,
}

/// <summary>
/// Begin charges the attempt budget and forks the parent; the domain applies its changes to the child and
/// then admits or discards it. An unsettled child is refused.
/// </summary>
public readonly ref struct SearchExpansion<TScalar, TAction>
    where TScalar : unmanaged
    where TAction : unmanaged
{
    private readonly SearchHost<TScalar, TAction> _host;

    internal SearchExpansion(SearchHost<TScalar, TAction> host) => _host = host;

    /// <summary>A budget or capacity was reached: further enumeration is wasted.</summary>
    public bool Stopped => _host.IsStopped;

    public bool TryBegin(in TAction action, out BranchWriter<TScalar> child) => _host.Begin(action, out child);

    public void Admit() => _host.Settle(SuccessorDisposition.Admit);

    /// <summary>The action is not possible in the child's state.</summary>
    public void Refuse() => _host.Settle(SuccessorDisposition.Refuse);

    /// <summary>The child did not fit its scratch storage: the search is no longer complete.</summary>
    public void Overflow() => _host.Settle(SuccessorDisposition.Overflow);

    /// <summary>
    /// A fact the action needs is not known: it is neither offered nor ruled out, and the result is uncertain.
    /// </summary>
    public void Unknown() => _host.Settle(SuccessorDisposition.Unknown);
}

public enum SearchTraceLevel
{
    Disabled,
    Summary,
    Detail,
}

public enum SearchEventKind
{
    Started,
    Expanded,
    Admitted,
    Goal,
    Refused,
    Overflow,
    Duplicate,
    Dominated,
    BoundPruned,
    BeamPruned,
    Stale,
    Stopped,
    Unknown,
}

/// <summary><see cref="History"/> is the state concerned or, for a discarded successor, its parent.</summary>
public readonly record struct SearchEvent(SearchEventKind Kind, int History, int Depth, int Detail);

/// <summary>Optional evidence in storage the caller owns. What does not fit is reported, not dropped silently.</summary>
public sealed class SearchTrace
{
    private readonly SearchEvent[] _events;

    public SearchTrace(int capacity, SearchTraceLevel level)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        _events = new SearchEvent[capacity];
        Level = level;
    }

    public SearchTraceLevel Level { get; set; }

    public ReadOnlySpan<SearchEvent> Events => _events.AsSpan(0, Count);

    public int Count { get; private set; }

    public bool Truncated { get; private set; }

    public void Clear()
    {
        Count = 0;
        Truncated = false;
    }

    internal void Add(SearchEventKind kind, int history, int depth, int detail = 0)
    {
        var summary = kind is SearchEventKind.Started or SearchEventKind.Goal or SearchEventKind.Stopped;
        if (Level == SearchTraceLevel.Disabled || (Level == SearchTraceLevel.Summary && !summary))
        {
            return;
        }

        if (Count == _events.Length)
        {
            Truncated = true;
            return;
        }

        _events[Count++] = new SearchEvent(kind, history, depth, detail);
    }
}
