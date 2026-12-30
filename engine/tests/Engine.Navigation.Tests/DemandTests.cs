namespace Engine.Navigation.Tests;

/// <summary>Caller owned demand: meshes live exactly as long as the owner's workload asks for them.</summary>
public class DemandTests
{
    private static NavWorld World()
    {
        var world = new NavWorld(NavWorld.Square(20_000));
        for (var x = 800; x < 20_000; x += 800)
        {
            for (var z = 800; z < 20_000; z += 800)
            {
                world.Structure("crate", x, z);
            }
        }

        return world;
    }

    private static RouteStatus Find(NavWorld world, NavigationDemand demand, int at, NavigationQuery? query = null)
    {
        // A route grazing a row of crates, which needs meshes.
        var (a, b) = (world.At(at + 100, at + 100), world.At(at + 3100, at + 3200));
        return world.Edit(c => world.Navigation.Find(c, 0, a, b, query ?? new NavigationQuery(), demand));
    }

    [Test]
    public async Task Repeating_held_work_derives_nothing_and_releasing_it_keeps_nothing()
    {
        var world = World();
        using var demand = world.Navigation.CreateDemand();
        await Assert.That(Find(world, demand, 0)).IsEqualTo(RouteStatus.Success);
        var first = world.Navigation.Statistics;
        await Assert.That(demand.Count).IsGreaterThan(0);
        await Assert.That(demand.Bytes).IsEqualTo(first.MeshBytes);
        for (var i = 0; i < 5; i++)
        {
            Find(world, demand, 0);
        }

        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(first.MeshesBuilt);
        demand.Reset();
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(demand.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Advancing_gives_up_what_the_round_did_not_use()
    {
        var world = World();
        using var demand = world.Navigation.CreateDemand();
        var most = 0L;
        for (var round = 0; round < 24; round++)
        {
            demand.Advance();
            Find(world, demand, round * 500);
            most = Math.Max(most, world.Navigation.Statistics.MeshBytes);
        }

        demand.Advance();
        demand.Advance();
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(most).IsGreaterThan(0);

        // Two rounds' worth at most, however much ground was covered.
        await Assert.That(most * 4).IsLessThan(world.Navigation.Statistics.MeshesBuilt * (world.Navigation.Statistics.PeakMeshBytes / 2));
    }

    [Test]
    public async Task Scopes_share_a_mesh_and_the_last_one_frees_it()
    {
        var world = World();
        var first = world.Navigation.CreateDemand();
        var second = world.Navigation.CreateDemand();
        Find(world, first, 0);
        var built = world.Navigation.Statistics.MeshesBuilt;
        Find(world, second, 0);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(built);
        await Assert.That(world.Navigation.Summaries().Max(s => s.Demand)).IsEqualTo(2);
        first.Dispose();
        first.Dispose();
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(second.Count);
        second.Dispose();
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(() => Find(world, first, 0)).Throws<Exception>();
    }

    [Test]
    public async Task A_change_drops_the_held_meshes_it_reaches_and_the_scope_lets_them_go()
    {
        var world = World();
        using var demand = world.Navigation.CreateDemand();
        var query = new NavigationQuery();
        Find(world, demand, 0, query);
        var held = demand.Count;
        var built = world.Navigation.Statistics.MeshesBuilt;
        world.Structure("crate", 1500, 1500);
        await Assert.That(demand.Count).IsLessThan(held);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(demand.Count);
        await Assert.That(world.Navigation.Summaries().All(s => !s.Retired)).IsTrue();
        await Assert.That(Find(world, demand, 0, query)).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsGreaterThan(built);
    }

    [Test]
    public async Task Without_a_scope_nothing_is_kept_and_a_scope_of_another_navigation_is_refused()
    {
        var (world, other) = (World(), World());
        world.Find(world.At(100, 100), world.At(3100, 3200));
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        using var foreign = other.Navigation.CreateDemand();
        await Assert.That(() => Find(world, foreign, 0)).Throws<Exception>();
    }

    [Test]
    public async Task Queries_admitted_in_parallel_share_one_mesh_per_leaf()
    {
        var world = World();
        var scopes = Enumerable.Range(0, 8).Select(_ => world.Navigation.CreateDemand()).ToArray();
        var find = Operation.Define<int, RouteStatus>(
            "test.parallel", world.Navigation.ReadAccess,
            (context, i) => world.Navigation.Find(context, 0, world.At(100, 100), world.At(3100, 3200), new NavigationQuery(), scopes[i]));
        using var batch = new ExecutionBatch();
        for (var i = 0; i < scopes.Length; i++)
        {
            batch.Add(find, i);
        }

        await Assert.That(world.Clock.Run(batch, default, ExecutionMode.Parallel).Failed).IsEqualTo(0);
        var statistics = world.Navigation.Statistics;
        await Assert.That(statistics.MeshesBuilt).IsEqualTo(scopes[0].Count);
        await Assert.That(world.Navigation.Summaries().Max(s => s.Demand)).IsEqualTo(scopes.Length);
        foreach (var scope in scopes)
        {
            scope.Dispose();
        }

        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
    }
}
