namespace Engine.Search.Tests;

public record struct Walk(int Node);

/// <summary>A small authored tree: the edges leaving each node, what each node is worth, and what is unknown.</summary>
public sealed class TreeDomain : ISearchDomain<Walk, int, long, int>
{
    private readonly Dictionary<int, (int To, bool Known)[]> _edges = [];
    private readonly Dictionary<int, long> _goals = [];

    public HashSet<int> Continuing { get; } = [];

    public bool Unknowns { get; set; }

    public bool HasUnknowns => Unknowns;

    public TreeDomain Edge(int from, int to, bool known = true)
    {
        _edges[from] = [.. _edges.GetValueOrDefault(from, []), (to, known)];
        return this;
    }

    public TreeDomain Goal(int node, long price, bool continues = false)
    {
        _goals[node] = price;
        if (continues)
        {
            Continuing.Add(node);
        }

        return this;
    }

    public void Initialize(BranchWriter<Walk> root) => root.Scalar = default;

    public void Expand(BranchView<Walk> parent, SearchExpansion<Walk, int> expansion)
    {
        foreach (var (to, known) in _edges.GetValueOrDefault(parent.Scalar.Node, []))
        {
            if (!expansion.TryBegin(to, out var child))
            {
                return;
            }

            child.Scalar.Node = to;
            if (known)
            {
                expansion.Admit();
            }
            else
            {
                expansion.Unknown();
            }
        }
    }

    public bool IsGoal(BranchView<Walk> state) => _goals.ContainsKey(state.Scalar.Node);

    public bool ContinuesPast(BranchView<Walk> state) => Continuing.Contains(state.Scalar.Node);

    public long Rank(BranchView<Walk> state) => state.Scalar.Node;

    public long Score(BranchView<Walk> state) => _goals.GetValueOrDefault(state.Scalar.Node);

    public int CompareRank(in long left, in long right) => left.CompareTo(right);

    public int CompareScore(in long left, in long right) => left.CompareTo(right);

    // Sound: nothing anywhere is cheaper than the cheapest goal of the tree.
    public bool TryBound(BranchView<Walk> state, out long optimistic)
    {
        optimistic = _goals.Values.Min();
        return true;
    }

    public bool TryKey(BranchView<Walk> state, out int key)
    {
        key = state.Scalar.Node;
        return true;
    }

    /// <summary>Every known path within the depth, followed independently of the engine.</summary>
    public long? Oracle(int depth, bool firstOnly = false)
    {
        long? best = null;
        Visit(0, 0);
        return best;

        void Visit(int node, int at)
        {
            if (_goals.TryGetValue(node, out var price))
            {
                best = best is { } b ? Math.Min(b, price) : price;
                if (!Continuing.Contains(node))
                {
                    return;
                }
            }

            if (at < depth)
            {
                foreach (var (to, known) in _edges.GetValueOrDefault(node, []))
                {
                    if (known)
                    {
                        Visit(to, at + 1);
                    }
                }
            }
        }
    }
}

public class ContinuationTests
{
    private static SearchEngine<TreeDomain, Walk, int, long, int> Engine(SearchStrategy strategy, SearchCapacity? capacity = null) =>
        new(capacity ?? (strategy == SearchStrategy.Beam ? SearchCapacity.BeamSearch : SearchCapacity.BestFirst));

    private static TreeDomain Case(string name) => name switch
    {
        "root improvable" => new TreeDomain().Goal(0, 9, continues: true).Edge(0, 1).Edge(1, 2).Goal(2, 4),
        "successor improvable" => new TreeDomain().Edge(0, 1).Goal(1, 9, continues: true).Edge(1, 2).Goal(2, 4),
        "terminal" => new TreeDomain().Edge(0, 1).Goal(1, 9).Edge(1, 2).Goal(2, 4),
        "root terminal" => new TreeDomain().Goal(0, 9).Edge(0, 1).Goal(1, 4),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Test]
    [Arguments("root improvable", SearchStrategy.BestFirst)]
    [Arguments("root improvable", SearchStrategy.Beam)]
    [Arguments("successor improvable", SearchStrategy.BestFirst)]
    [Arguments("successor improvable", SearchStrategy.Beam)]
    [Arguments("terminal", SearchStrategy.BestFirst)]
    [Arguments("terminal", SearchStrategy.Beam)]
    [Arguments("root terminal", SearchStrategy.BestFirst)]
    [Arguments("root terminal", SearchStrategy.Beam)]
    public async Task Accepted_solutions_end_a_path_only_when_the_domain_says_so(string name, SearchStrategy strategy)
    {
        var domain = Case(name);
        var engine = Engine(strategy);
        var plan = new int[8];
        foreach (var bound in new[] { false, true })
        {
            var result = engine.Run(domain, new SearchOptions { Strategy = strategy, Bound = bound });
            await Assert.That(result.Score).IsEqualTo(domain.Oracle(8)!.Value);
            await Assert.That(result.Conclusive).IsTrue();
            await Assert.That(engine.TryCopyPlan(plan, out var length)).IsTrue();
            await Assert.That(length == 0 ? 0 : plan[length - 1]).IsEqualTo(length);
            await Assert.That(engine.LiveBranches).IsEqualTo(0);
        }
    }

    [Test]
    [Arguments(SearchStrategy.BestFirst)]
    [Arguments(SearchStrategy.Beam)]
    public async Task Stopping_at_the_first_or_a_depth_limit_keeps_the_solution_held(SearchStrategy strategy)
    {
        var domain = Case("successor improvable");
        var engine = Engine(strategy);
        var first = engine.Run(domain, new SearchOptions { Strategy = strategy, StopAtFirst = true });
        await Assert.That((first.Score, first.Termination, first.Complete)).IsEqualTo((9L, SearchTermination.Solution, false));

        var shallow = engine.Run(domain, new SearchOptions { Strategy = strategy, MaxDepth = 1 });
        await Assert.That(shallow.Score).IsEqualTo(domain.Oracle(1)!.Value);
        await Assert.That((shallow.Complete, shallow.Counters.DepthCut, shallow.PlanLength)).IsEqualTo((false, 1, 1));
        await Assert.That(engine.LiveBranches).IsEqualTo(0);
    }

    [Test]
    public async Task A_full_frontier_or_beam_does_not_lose_the_solution_that_could_not_go_on()
    {
        // One beats two in rank, so two cannot enter a frontier of one, yet it is the solution.
        var domain = new TreeDomain().Edge(0, 1).Edge(0, 2).Goal(2, 5, continues: true).Edge(2, 3).Goal(3, 1);
        var best = Engine(SearchStrategy.BestFirst, new SearchCapacity { Frontier = 1 });
        var full = best.Run(domain, default);
        await Assert.That((full.Found, full.Score, full.Termination, full.Complete))
            .IsEqualTo((true, 5L, SearchTermination.Frontier, false));

        var beam = Engine(SearchStrategy.Beam, SearchCapacity.BeamSearch with { Beam = 1, Branches = 3 });
        var narrow = beam.Run(domain, new SearchOptions { Strategy = SearchStrategy.Beam });
        await Assert.That((narrow.Found, narrow.Score, narrow.Complete)).IsEqualTo((true, 5L, false));
        await Assert.That((best.LiveBranches, beam.LiveBranches)).IsEqualTo((0, 0));
    }

    [Test]
    [Arguments(SearchStrategy.BestFirst)]
    [Arguments(SearchStrategy.Beam)]
    public async Task Missing_knowledge_qualifies_the_result_without_hiding_the_solution_found(SearchStrategy strategy)
    {
        var engine = Engine(strategy);
        var options = new SearchOptions { Strategy = strategy };
        var only = new TreeDomain().Edge(0, 1, known: false).Goal(1, 3);
        var none = engine.Run(only, options);
        await Assert.That((none.Found, none.Complete, none.Uncertain, none.Conclusive, none.Counters.Unknown))
            .IsEqualTo((false, true, true, false, 1));
        await Assert.That(none.Counters.Refused).IsEqualTo(0);

        var both = new TreeDomain().Edge(0, 1).Goal(1, 7).Edge(0, 2, known: false).Goal(2, 3);
        var some = engine.Run(both, options);
        await Assert.That((some.Found, some.Score, some.Uncertain, some.Conclusive)).IsEqualTo((true, 7L, true, false));

        // Unknown in the gathered input, which no successor names.
        var gathered = new TreeDomain { Unknowns = true }.Edge(0, 1).Goal(1, 7);
        await Assert.That(engine.Run(gathered, options).Conclusive).IsFalse();
        gathered.Unknowns = false;
        await Assert.That(engine.Run(gathered, options).Conclusive).IsTrue();
        await Assert.That(engine.LiveBranches).IsEqualTo(0);
    }
}
