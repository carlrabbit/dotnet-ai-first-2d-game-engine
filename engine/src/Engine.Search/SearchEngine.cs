namespace Engine.Search;

/// <summary>
/// A reusable best first or beam search with all storage allocated at construction. One run at a time.
/// History is append only and separate from the live frontier; ties break by the order of admission.
/// </summary>
public sealed class SearchEngine<TDomain, TScalar, TAction, TScore, TKey> : SearchHost<TScalar, TAction>
    where TDomain : class, ISearchDomain<TScalar, TAction, TScore, TKey>
    where TScalar : unmanaged
    where TAction : unmanaged
    where TScore : unmanaged
    where TKey : unmanaged, IEquatable<TKey>
{
    private readonly BranchWorkspace<TScalar> _workspace;
    private readonly int[] _parents;
    private readonly int[] _depths;
    private readonly int[] _keyOf;
    private readonly TAction[] _actions;
    private readonly FrontierHeap _best;
    private readonly FrontierHeap _next;
    private readonly Frontier[] _layer;
    private readonly KeyTable _keys;

    private TDomain _domain = null!;
    private SearchOptions _options;
    private SearchTrace? _trace;
    private CancellationToken _cancellation;
    private SearchCounters _counters;
    private SearchTermination? _stopped;
    private bool _running;
    private bool _found;
    private bool _lossy;
    private TScore _score;
    private int _incumbent;
    private long _ordinal;
    private BranchHandle _parent;
    private int _parentHistory;
    private BranchHandle _child;
    private TAction _action;

    public SearchEngine(SearchCapacity? capacity = null, IBranchStorage? storage = null)
    {
        Capacity = capacity ?? SearchCapacity.BestFirst;
        ArgumentOutOfRangeException.ThrowIfLessThan(Capacity.Depth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Capacity.History, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Capacity.Frontier, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Capacity.Beam, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(Capacity.Keys, 1);
        _workspace = new BranchWorkspace<TScalar>(Capacity.Branches, storage);
        _parents = new int[Capacity.History + 1];
        _depths = new int[Capacity.History + 1];
        _keyOf = new int[Capacity.History + 1];
        _actions = new TAction[Capacity.History + 1];
        _best = new FrontierHeap(this, Capacity.Frontier, worstFirst: false);
        _next = new FrontierHeap(this, Capacity.Beam, worstFirst: true);
        _layer = new Frontier[Capacity.Beam];
        _keys = new KeyTable(Capacity.Keys);
    }

    public SearchCapacity Capacity { get; }

    /// <summary>Branches held right now; zero between runs.</summary>
    public int LiveBranches => _workspace.Live;

    internal override bool IsStopped => _stopped is not null;

    public SearchResult<TScore> Run(
        TDomain domain, SearchOptions options = default, SearchTrace? trace = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(domain);
        if (_running)
        {
            throw new InvalidOperationException("The engine is already searching.");
        }

        if (options == default)
        {
            options = new SearchOptions();
        }

        if (options.MaxDepth > Capacity.Depth || options.MaxDepth < 1)
        {
            throw new ArgumentException("The options exceed the engine's capacity.", nameof(options));
        }

        _running = true;
        try
        {
            Reset(domain, options, trace, cancellation);
            Start();
            if (options.Strategy == SearchStrategy.Beam)
            {
                RunBeam();
            }
            else
            {
                RunBestFirst();
            }

            _counters.BranchHighWater = _workspace.HighWater;
            var termination = _stopped ?? SearchTermination.Exhausted;
            _trace?.Add(SearchEventKind.Stopped, _incumbent, 0, (int)termination);
            var complete = termination == SearchTermination.Exhausted && !_lossy &&
                _counters.DepthCut == 0 && _counters.Overflows == 0;
            return new SearchResult<TScore>(
                _found, termination, complete, _score, _found ? _depths[_incumbent] : 0, _counters,
                domain.HasUnknowns || _counters.Unknown != 0);
        }
        finally
        {
            _workspace.Clear();
            _best.Clear();
            _next.Clear();
            _running = false;
            _domain = null!;
            _trace = null;
        }
    }

    /// <summary>Copies the actions of the incumbent of the last run, or nothing when they do not fit.</summary>
    public bool TryCopyPlan(Span<TAction> destination, out int required)
    {
        if (!_found || _running)
        {
            required = 0;
            return false;
        }

        required = _depths[_incumbent];
        if (destination.Length < required)
        {
            return false;
        }

        for (var node = _incumbent; node != 0; node = _parents[node])
        {
            destination[_depths[node] - 1] = _actions[node];
        }

        return true;
    }

    internal override bool Begin(in TAction action, out BranchWriter<TScalar> child)
    {
        child = default;
        if (!_child.IsNone)
        {
            throw new InvalidOperationException("The previous successor was not settled.");
        }

        if (_parent.IsNone)
        {
            throw new InvalidOperationException("Successors are offered only during an expansion.");
        }

        if (_stopped is not null)
        {
            return false;
        }

        if (_cancellation.IsCancellationRequested)
        {
            _stopped = SearchTermination.Cancelled;
            return false;
        }

        if (_counters.Attempts >= _options.MaxAttempts)
        {
            _stopped = SearchTermination.Attempts;
            return false;
        }

        _counters.Attempts++;
        if (!_workspace.TryFork(_parent, out _child))
        {
            _stopped = SearchTermination.Branches;
            return false;
        }

        _action = action;
        child = _workspace.Write(_child);
        return true;
    }

    internal override void Settle(SuccessorDisposition disposition)
    {
        if (_child.IsNone)
        {
            throw new InvalidOperationException("No successor was begun.");
        }

        var child = _child;
        _child = default;
        var depth = _depths[_parentHistory] + 1;
        if (disposition == SuccessorDisposition.Overflow)
        {
            _counters.Overflows++;
            Discard(child, SearchEventKind.Overflow, depth);
            return;
        }

        if (disposition == SuccessorDisposition.Unknown)
        {
            _counters.Unknown++;
            Discard(child, SearchEventKind.Unknown, depth);
            return;
        }

        var state = _workspace.Read(child);
        if (disposition == SuccessorDisposition.Refuse || !_domain.IsViable(state))
        {
            _counters.Refused++;
            Discard(child, SearchEventKind.Refused, depth);
            return;
        }

        var score = _domain.Score(state);
        var goal = _domain.IsGoal(state) && _domain.Accepts(state);

        // A solution is offered whatever happens to its path; only going on from it costs depth and frontier.
        var expand = !goal || (!_options.StopAtFirst && _domain.ContinuesPast(state));
        var keyed = false;
        var replace = -1;
        var shadowed = false;
        TKey key = default;
        if (_options.Deduplicate && !_counters.KeysDisabled && _domain.TryKey(state, out key))
        {
            keyed = true;
            var entry = _keys.Find(key);
            if (entry >= 0)
            {
                ref var stored = ref _keys.At(entry);
                var order = _domain.CompareScore(stored.Score, score);
                if (order <= 0 && stored.Depth <= depth)
                {
                    _counters.Duplicates++;
                    Discard(child, SearchEventKind.Duplicate, depth);
                    return;
                }

                // Only a path at least as good and as shallow may take the stored one's place.
                if (order >= 0 && depth <= stored.Depth)
                {
                    replace = entry;
                }
                else
                {
                    shadowed = true;
                }
            }
            else if (_options.Dominance && Dominated(key, score, depth))
            {
                _counters.Dominated++;
                Discard(child, SearchEventKind.Dominated, depth);
                return;
            }
        }

        if (Prunes(state))
        {
            _counters.BoundPruned++;
            Discard(child, SearchEventKind.BoundPruned, depth);
            return;
        }

        var cut = expand && depth >= _options.MaxDepth;
        if (cut && !goal)
        {
            _counters.DepthCut++;
            _workspace.Release(child);
            return;
        }

        var frontier = new Frontier(0, child, expand && !cut ? _domain.Rank(state) : default, _ordinal);
        var beam = _options.Strategy == SearchStrategy.Beam;
        var outranked = expand && !cut && beam && _next.Count == Capacity.Beam && !_next.IsBetterThanTop(frontier);
        if (outranked && !goal)
        {
            _lossy = true;
            _counters.BeamPruned++;
            Discard(child, SearchEventKind.BeamPruned, depth);
            return;
        }

        if (_counters.History == Capacity.History)
        {
            _stopped = SearchTermination.History;
            _workspace.Release(child);
            return;
        }

        var full = expand && !cut && !beam && _best.Count == Capacity.Frontier;
        if (full && !goal)
        {
            _stopped = SearchTermination.Frontier;
            _workspace.Release(child);
            return;
        }

        if (keyed && !shadowed && replace < 0 && _keys.IsFull)
        {
            if (!_options.ContinueWithoutKeys)
            {
                _stopped = SearchTermination.Table;
                _workspace.Release(child);
                return;
            }

            _counters.KeysDisabled = true;
            keyed = false;
        }

        var history = ++_counters.History;
        _parents[history] = _parentHistory;
        _depths[history] = depth;
        _actions[history] = _action;
        _keyOf[history] = -1;
        if (keyed && !shadowed)
        {
            if (replace >= 0)
            {
                _counters.Reopened++;
                ref var stored = ref _keys.At(replace);
                stored.History = history;
                stored.Score = score;
                stored.Depth = depth;
                _keyOf[history] = replace;
            }
            else
            {
                _keyOf[history] = _keys.Add(key, history, score, depth);
            }
        }

        _counters.Admitted++;
        if (goal)
        {
            _trace?.Add(SearchEventKind.Goal, history, depth);
            Offer(score, history);
            if (!expand)
            {
                _workspace.Release(child);
                return;
            }

            // Recorded as a solution, but not going to be expanded: it must not count as visited.
            if (cut || outranked || full)
            {
                if (cut)
                {
                    _counters.DepthCut++;
                }
                else if (outranked)
                {
                    _lossy = true;
                    _counters.BeamPruned++;
                }
                else
                {
                    _stopped = SearchTermination.Frontier;
                }

                Forget(history);
                _workspace.Release(child);
                return;
            }
        }

        _trace?.Add(SearchEventKind.Admitted, history, depth);
        _ordinal++;
        frontier = frontier with { History = history };
        if (!beam)
        {
            _best.Push(frontier);
        }
        else
        {
            if (_next.Count == Capacity.Beam)
            {
                // The worst of the next depth gives way. It was never expanded, so it is not remembered.
                var evicted = _next.Pop();
                _lossy = true;
                _counters.BeamPruned++;
                Forget(evicted.History);
                _trace?.Add(SearchEventKind.BeamPruned, evicted.History, _depths[evicted.History]);
                _workspace.Release(evicted.Branch);
            }

            _next.Push(frontier);
        }

        _counters.FrontierHighWater = Math.Max(_counters.FrontierHighWater, beam ? _next.Count : _best.Count);
    }

    private void Reset(TDomain domain, SearchOptions options, SearchTrace? trace, CancellationToken cancellation)
    {
        _domain = domain;
        _options = options;
        _trace = trace;
        _cancellation = cancellation;
        _counters = default;
        _stopped = null;
        _found = false;
        _lossy = false;
        _score = default;
        _incumbent = 0;
        _ordinal = 0;
        _parent = default;
        _child = default;
        _keys.Clear();
        _best.Clear();
        _next.Clear();
        _workspace.Begin();
    }

    private void Start()
    {
        _trace?.Add(SearchEventKind.Started, 0, 0);
        _parents[0] = -1;
        _depths[0] = 0;
        _keyOf[0] = -1;
        if (!_workspace.TryRoot(out var root))
        {
            throw new InvalidOperationException("No branch for the root.");
        }

        _domain.Initialize(_workspace.Write(root));
        var state = _workspace.Read(root);
        if (_domain.IsGoal(state) && _domain.Accepts(state))
        {
            _trace?.Add(SearchEventKind.Goal, 0, 0);
            Offer(_domain.Score(state), 0);
            if (_options.StopAtFirst || !_domain.ContinuesPast(state))
            {
                _workspace.Release(root);
                return;
            }
        }

        if (_options.Deduplicate && _domain.TryKey(state, out var key))
        {
            _keyOf[0] = _keys.Add(key, 0, _domain.Score(state), 0);
        }

        var frontier = new Frontier(0, root, _domain.Rank(state), _ordinal++);
        if (_options.Strategy == SearchStrategy.Beam)
        {
            _next.Push(frontier);
        }
        else
        {
            _best.Push(frontier);
        }
    }

    private void RunBestFirst()
    {
        while (_stopped is null && _best.Count > 0)
        {
            Expand(_best.Pop());
        }
    }

    private void RunBeam()
    {
        while (_stopped is null && _next.Count > 0)
        {
            var count = _next.Count;
            for (var i = count - 1; i >= 0; i--)
            {
                _layer[i] = _next.Pop();
            }

            for (var i = 0; i < count && _stopped is null; i++)
            {
                Expand(_layer[i]);
            }
        }
    }

    private void Expand(in Frontier entry)
    {
        var history = entry.History;
        var depth = _depths[history];
        var state = _workspace.Read(entry.Branch);
        var key = _keyOf[history];
        if (key >= 0 && _keys.At(key).History != history)
        {
            _counters.Stale++;
            _trace?.Add(SearchEventKind.Stale, history, depth);
        }
        else if (Prunes(state))
        {
            _counters.BoundPruned++;
            _trace?.Add(SearchEventKind.BoundPruned, history, depth);
        }
        else if (_cancellation.IsCancellationRequested)
        {
            _stopped = SearchTermination.Cancelled;
        }
        else if (_counters.Expansions >= _options.MaxExpansions)
        {
            _stopped = SearchTermination.Expansions;
        }
        else
        {
            _counters.Expansions++;
            _trace?.Add(SearchEventKind.Expanded, history, depth);
            _parent = entry.Branch;
            _parentHistory = history;
            _domain.Expand(state, new SearchExpansion<TScalar, TAction>(this));
            if (!_child.IsNone)
            {
                Settle(SuccessorDisposition.Refuse);
            }

            _parent = default;
        }

        _workspace.Release(entry.Branch);
    }

    private bool Prunes(BranchView<TScalar> state)
    {
        if (!_options.Bound || !_found)
        {
            return false;
        }

        _counters.BoundQueries++;
        return _domain.TryBound(state, out var optimistic) && _domain.CompareScore(optimistic, _score) >= 0;
    }

    private bool Dominated(in TKey key, in TScore score, int depth)
    {
        for (var i = 0; i < _keys.Used; i++)
        {
            ref var stored = ref _keys.At(i);
            if (stored.History >= 0 && stored.Depth <= depth &&
                _domain.CompareScore(stored.Score, score) <= 0 && _domain.Dominates(stored.Key, key))
            {
                return true;
            }
        }

        return false;
    }

    private void Offer(in TScore score, int history)
    {
        if (!_found || _domain.CompareScore(score, _score) < 0)
        {
            _found = true;
            _score = score;
            _incumbent = history;
        }

        if (_options.StopAtFirst)
        {
            _stopped = SearchTermination.Solution;
        }
    }

    private void Discard(BranchHandle child, SearchEventKind kind, int depth)
    {
        _trace?.Add(kind, _parentHistory, depth);
        _workspace.Release(child);
    }

    private void Forget(int history)
    {
        var entry = _keyOf[history];
        if (entry >= 0 && _keys.At(entry).History == history)
        {
            _keys.Remove(entry);
        }

        _keyOf[history] = -1;
    }

    private readonly record struct Frontier(int History, BranchHandle Branch, TScore Rank, long Ordinal);

    /// <summary>A binary heap whose top is the best entry, or the worst one.</summary>
    private sealed class FrontierHeap(
        SearchEngine<TDomain, TScalar, TAction, TScore, TKey> owner, int capacity, bool worstFirst)
    {
        private readonly Frontier[] _items = new Frontier[capacity];

        public int Count { get; private set; }

        public void Clear() => Count = 0;

        public bool IsBetterThanTop(in Frontier entry) => owner.Before(entry, _items[0]);

        public void Push(in Frontier entry)
        {
            var i = Count++;
            while (i > 0)
            {
                var parent = (i - 1) / 2;
                if (!Above(entry, _items[parent]))
                {
                    break;
                }

                _items[i] = _items[parent];
                i = parent;
            }

            _items[i] = entry;
        }

        public Frontier Pop()
        {
            var top = _items[0];
            var last = _items[--Count];
            var i = 0;
            while ((2 * i) + 1 < Count)
            {
                var child = (2 * i) + 1;
                if (child + 1 < Count && Above(_items[child + 1], _items[child]))
                {
                    child++;
                }

                if (!Above(_items[child], last))
                {
                    break;
                }

                _items[i] = _items[child];
                i = child;
            }

            _items[i] = last;
            return top;
        }

        private bool Above(in Frontier a, in Frontier b) => worstFirst ? owner.Before(b, a) : owner.Before(a, b);
    }

    private bool Before(in Frontier a, in Frontier b)
    {
        var order = _domain.CompareRank(a.Rank, b.Rank);
        return order != 0 ? order < 0 : a.Ordinal < b.Ordinal;
    }

    /// <summary>Chained buckets over fixed entries.</summary>
    private sealed class KeyTable
    {
        private readonly int[] _buckets;
        private readonly Entry[] _entries;
        private int _free = -1;
        private int _count;

        public KeyTable(int capacity)
        {
            _buckets = new int[capacity];
            _entries = new Entry[capacity];
            Clear();
        }

        public int Used { get; private set; }

        public bool IsFull => _count == _entries.Length;

        public ref Entry At(int index) => ref _entries[index];

        public void Clear()
        {
            Array.Fill(_buckets, -1);
            _free = -1;
            _count = 0;
            Used = 0;
        }

        public int Find(in TKey key)
        {
            for (var i = _buckets[Bucket(key)]; i >= 0; i = _entries[i].Next)
            {
                if (_entries[i].Key.Equals(key))
                {
                    return i;
                }
            }

            return -1;
        }

        public int Add(in TKey key, int history, in TScore score, int depth)
        {
            int index;
            if (_free >= 0)
            {
                index = _free;
                _free = _entries[index].Next;
            }
            else
            {
                index = Used++;
            }

            var bucket = Bucket(key);
            _entries[index] = new Entry { Key = key, History = history, Score = score, Depth = depth, Next = _buckets[bucket] };
            _buckets[bucket] = index;
            _count++;
            return index;
        }

        public void Remove(int index)
        {
            var bucket = Bucket(_entries[index].Key);
            if (_buckets[bucket] == index)
            {
                _buckets[bucket] = _entries[index].Next;
            }
            else
            {
                var i = _buckets[bucket];
                while (_entries[i].Next != index)
                {
                    i = _entries[i].Next;
                }

                _entries[i].Next = _entries[index].Next;
            }

            _entries[index] = new Entry { History = -1, Next = _free };
            _free = index;
            _count--;
        }

        private int Bucket(in TKey key) => (int)((uint)EqualityComparer<TKey>.Default.GetHashCode(key) % (uint)_buckets.Length);

        public struct Entry
        {
            public TKey Key;
            public TScore Score;
            public int History;
            public int Depth;
            public int Next;
        }
    }
}
