namespace Engine.Search.Tests;

public class SearchTests
{
    private static readonly Coin[] Mixed = [new(1, 5), new(3, 9), new(4, 14), new(5, 12)];

    private static SearchEngine<CoinDomain, Coins, int, long, int> Engine(SearchCapacity? capacity = null) =>
        new(capacity);

    [Test]
    public async Task Best_first_with_keys_and_bounds_matches_the_exhaustive_oracle()
    {
        var engine = Engine();
        var plan = new int[8];
        for (var target = 1; target <= 14; target++)
        {
            var domain = new CoinDomain(target, Mixed);
            var oracle = domain.Oracle(8);
            foreach (var bound in new[] { false, true })
            {
                var result = engine.Run(domain, new SearchOptions { Bound = bound });
                await Assert.That(result.Found).IsEqualTo(oracle is not null);
                await Assert.That(result.Complete).IsTrue();
                await Assert.That((long?)(result.Found ? result.Score : null)).IsEqualTo(oracle);
                await Assert.That(engine.TryCopyPlan(plan, out var length)).IsTrue();
                await Assert.That(plan.Take(length).Sum(i => (long)Mixed[i].Price)).IsEqualTo(result.Score);
                await Assert.That(plan.Take(length).Sum(i => Mixed[i].Value)).IsEqualTo(target);
                await Assert.That(engine.LiveBranches).IsEqualTo(0);
            }
        }
    }

    [Test]
    public async Task A_shallower_path_to_a_known_key_is_not_lost_to_a_cheaper_deeper_one()
    {
        // Five is reached by two cheap coins or one dear one; the depth limit leaves room only after the dear one.
        var domain = new CoinDomain(10, new(2, 1), new(3, 1), new(5, 7));
        var engine = Engine();
        var result = engine.Run(domain, new SearchOptions { MaxDepth = 2 });
        await Assert.That(result.Found).IsTrue();
        await Assert.That(result.Score).IsEqualTo(domain.Oracle(2)!.Value);
        await Assert.That(result.Complete).IsFalse();
        await Assert.That(result.Counters.DepthCut).IsGreaterThan(0);
    }

    [Test]
    public async Task A_short_destination_receives_no_partial_plan()
    {
        var engine = Engine();
        var result = engine.Run(new CoinDomain(10, Mixed), default);
        var plan = new[] { -1 };
        await Assert.That(engine.TryCopyPlan(plan, out var required)).IsFalse();
        await Assert.That(required).IsEqualTo(result.PlanLength);
        await Assert.That(plan[0]).IsEqualTo(-1);
    }

    [Test]
    public async Task Each_budget_stops_the_search_and_releases_every_branch()
    {
        var domain = new CoinDomain(40, Mixed) { Keys = false };
        (SearchCapacity? Capacity, SearchOptions Options, SearchTermination Expected)[] cases =
        [
            (null, new() { MaxExpansions = 1 }, SearchTermination.Expansions),
            (null, new() { MaxAttempts = 3 }, SearchTermination.Attempts),
            (new() { History = 4 }, new(), SearchTermination.History),
            (new() { Frontier = 2 }, new(), SearchTermination.Frontier),
            (new() { Branches = 4 }, new(), SearchTermination.Branches),
        ];
        foreach (var (capacity, options, expected) in cases)
        {
            var engine = Engine(capacity);
            var result = engine.Run(domain, options);
            await Assert.That(result.Termination).IsEqualTo(expected);
            await Assert.That(result.Complete).IsFalse();
            await Assert.That(engine.LiveBranches).IsEqualTo(0);
        }
    }

    [Test]
    public async Task A_full_key_table_stops_or_continues_without_keys_as_asked()
    {
        var domain = new CoinDomain(12, Mixed);
        var engine = Engine(new SearchCapacity { Keys = 2 });
        await Assert.That(engine.Run(domain, default).Termination).IsEqualTo(SearchTermination.Table);
        var continued = engine.Run(domain, new SearchOptions { ContinueWithoutKeys = true });
        await Assert.That(continued.Counters.KeysDisabled).IsTrue();
        await Assert.That(continued.Score).IsEqualTo(domain.Oracle(8)!.Value);
    }

    [Test]
    public async Task A_beam_that_drops_states_reports_an_incomplete_search()
    {
        var domain = new CoinDomain(11, Mixed);
        var engine = Engine(SearchCapacity.BeamSearch with { Beam = 1, Branches = 3 });
        var result = engine.Run(domain, new SearchOptions { Strategy = SearchStrategy.Beam });
        await Assert.That(result.Counters.BeamPruned).IsGreaterThan(0);
        await Assert.That(result.Complete).IsFalse();
        await Assert.That(engine.LiveBranches).IsEqualTo(0);

        var wide = Engine(SearchCapacity.BeamSearch).Run(domain, new SearchOptions { Strategy = SearchStrategy.Beam });
        await Assert.That(wide.Complete).IsTrue();
        await Assert.That(wide.Score).IsEqualTo(domain.Oracle(8)!.Value);
    }

    [Test]
    public async Task Cancellation_stops_enumeration()
    {
        using var source = new CancellationTokenSource();
        var engine = Engine();
        var result = engine.Run(new CoinDomain(20, Mixed) { CancelOnExpand = source }, cancellation: source.Token);
        await Assert.That(result.Termination).IsEqualTo(SearchTermination.Cancelled);
        await Assert.That(result.Counters.Attempts).IsEqualTo(0);
        await Assert.That(engine.LiveBranches).IsEqualTo(0);
    }

    [Test]
    public async Task A_trace_reports_what_did_not_fit()
    {
        var engine = Engine();
        var summary = new SearchTrace(8, SearchTraceLevel.Summary);
        engine.Run(new CoinDomain(9, Mixed), default, summary);
        await Assert.That(summary.Truncated).IsFalse();
        await Assert.That(summary.Events[^1].Kind).IsEqualTo(SearchEventKind.Stopped);
        var detail = new SearchTrace(2, SearchTraceLevel.Detail);
        engine.Run(new CoinDomain(9, Mixed), default, detail);
        await Assert.That(detail.Truncated).IsTrue();
        await Assert.That(detail.Count).IsEqualTo(2);
    }

    [Test]
    [NotInParallel]
    public async Task Repeated_searches_allocate_nothing()
    {
        var domain = new CoinDomain(14, Mixed);
        var best = Engine();
        var beam = Engine(SearchCapacity.BeamSearch);
        var plan = new int[8];
        void Once()
        {
            best.Run(domain, new SearchOptions { Bound = true });
            best.TryCopyPlan(plan, out _);
            beam.Run(domain, new SearchOptions { Strategy = SearchStrategy.Beam });
        }

        Once();
        var allocated = long.MaxValue;
        for (var round = 0; round < 6; round++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 50; i++)
            {
                Once();
            }

            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        await Assert.That(allocated).IsLessThan(50);
    }
}
