namespace Engine.Navigation.Tests;

/// <summary>Detail meshes live as long as something needs them; losing one changes no answer and no route.</summary>
public class RetentionTests
{
    private static NavWorld World(long retained = 0)
    {
        var world = new NavWorld(NavWorld.Square(20_000), options: new NavigationOptions(NavWorld.Small, retained));
        for (var x = 1000; x < 20_000; x += 1500)
        {
            for (var z = 1000; z < 20_000; z += 1500)
            {
                world.Structure("crate", x, z);
            }
        }

        return world;
    }

    private static NavigationStatistics Explore(NavWorld world, int i)
    {
        int x = 100 + (i % 10 * 1800), z = 100 + (i / 10 % 10 * 1800);
        world.Find(world.At(x, z), world.At(x + 1500, z + 1500));
        return world.Navigation.Statistics;
    }

    private static bool Current(NavWorld world, NavigationQuery query) =>
        world.Edit(c => world.Navigation.IsCurrent(c, 0, query.Dependencies));

    [Test]
    public async Task Finished_queries_leave_no_mesh_behind_and_keep_their_summaries()
    {
        var world = World();
        var after = default(NavigationStatistics);
        for (var i = 0; i < 100; i++)
        {
            after = Explore(world, i);
            await Assert.That(after.Meshes).IsEqualTo(0);
        }

        await Assert.That(after.MeshBytes).IsEqualTo(0);
        // Only the legs that cannot go straight need one.
        await Assert.That(after.MeshesBuilt).IsGreaterThan(5);
        await Assert.That(after.PeakMeshBytes).IsGreaterThan(0);
        await Assert.That(after.StrategicBytes).IsGreaterThan(0);

        // The same ground again costs no further summaries.
        for (var i = 0; i < 100; i++)
        {
            Explore(world, i);
        }

        await Assert.That(world.Navigation.Statistics.SummariesBuilt).IsEqualTo(after.SummariesBuilt);
        await Assert.That(world.Navigation.Statistics.StrategicBytes).IsEqualTo(after.StrategicBytes);
    }

    [Test]
    public async Task A_host_may_retain_meshes_up_to_its_own_bound()
    {
        const long Bound = 20_000;
        var world = World(Bound);
        for (var i = 0; i < 100; i++)
        {
            await Assert.That(Explore(world, i).MeshBytes).IsLessThanOrEqualTo(Bound);
        }

        await Assert.That(world.Navigation.Statistics.Meshes).IsGreaterThan(0);
        world.Navigation.Trim();
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.MeshBytes).IsEqualTo(0);
    }

    [Test]
    public async Task A_route_outlives_its_meshes_but_not_a_change_in_one_of_its_leaves()
    {
        var world = World();
        var (_, held) = world.Find(world.At(100, 100), world.At(1600, 1600));
        world.Navigation.Trim();
        await Assert.That(Current(world, held)).IsTrue();

        world.Structure("crate", 15_000, 15_000);
        await Assert.That(Current(world, held)).IsTrue();

        world.Structure("crate", 800, 800);
        await Assert.That(Current(world, held)).IsFalse();
    }

    [Test]
    public async Task Any_number_of_changes_elsewhere_never_stales_a_route_falsely_or_hides_one()
    {
        var world = World();
        var (_, held) = world.Find(world.At(100, 100), world.At(1600, 1600));
        var far = world.Structure("crate", 15_100, 15_100);
        void Shift(int x, int z) => world.Edit(c =>
        {
            var bodies = c.Write(world.Bodies);
            bodies.Set(far, bodies.Get(far) with { Position = new WorldPosition(x, 0, z) });
            return true;
        });

        for (var i = 0; i < 2000; i++)
        {
            Shift(15_100 + (i % 2), 15_100);
        }

        await Assert.That(Current(world, held)).IsTrue();
        Shift(800, 800);
        Shift(15_100, 15_100);
        await Assert.That(Current(world, held)).IsFalse();
    }

    [Test]
    public async Task A_finished_query_keeps_no_leaf_alive()
    {
        var world = World();
        var (_, query) = world.Find(world.At(100, 100), world.At(1600, 1600));
        await Assert.That(query.Nodes).IsEmpty();
        await Assert.That(query.Near).IsEmpty();
        await Assert.That(query.Ends.All(e => e.From is null && e.To is null)).IsTrue();
    }

    /// <summary>A wall with a gap a mover must detour to, so that its legs need meshes.</summary>
    private static (NavWorld World, EntityId[] Actors, MovementReceipt[] Receipts) Movers(int count)
    {
        var manifest = NavWorld.Square().Restrict("ground", 1400, 300, 1500, 3000);
        var world = new NavWorld(manifest);
        world.Structure("crate", 700, 1500);
        world.Structure("crate", 2200, 1500);
        var actors = Enumerable.Range(0, count).Select(i => world.Actor(200, 1000 + (i * 200))).ToArray();
        var receipts = actors.Select((a, i) => world.Go(a, world.At(2800, 1000 + (i * 200)))).ToArray();
        return (world, actors, receipts);
    }

    private static int Demand(NavWorld world) => world.Navigation.Summaries().Sum(s => s.Demand);

    [Test]
    [Arguments("arrive")]
    [Arguments("cancel")]
    [Arguments("destroy")]
    [Arguments("replace")]
    public async Task Movers_demand_only_what_they_walk_and_give_it_up(string end)
    {
        var (world, actors, receipts) = Movers(4);
        var most = 0;
        for (var i = 0; i < 20; i++)
        {
            world.Run(1);
            most = Math.Max(most, world.Navigation.Statistics.Meshes);
        }

        await Assert.That(Demand(world)).IsGreaterThan(0);
        await Assert.That(most).IsGreaterThan(0);
        switch (end)
        {
            case "arrive":
                world.Run(80);
                await Assert.That(receipts.Count(r => world.Inspect(r).Status == MovementStatus.Arrived)).IsEqualTo(4);
                break;
            case "cancel":
                foreach (var receipt in receipts)
                {
                    world.Clock.Execute(world.Movement.Cancel, receipt);
                }

                break;
            case "destroy":
                foreach (var actor in actors)
                {
                    world.Edit(c =>
                    {
                        c.DestroyEntity(actor);
                        return true;
                    });
                }

                break;
            default:
                foreach (var actor in actors)
                {
                    world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Current(actor), 0, 0));
                }

                break;
        }

        world.Run(0.2);
        await Assert.That(Demand(world)).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    public async Task Movers_arrive_and_respect_new_structures_while_meshes_come_and_go()
    {
        var (world, _, receipts) = Movers(1);
        var actor = receipts[0].Actor;
        world.Run(2);
        var serial = world.Mover(actor).Route;
        world.Navigation.Trim();
        world.Run(2);

        // Losing meshes alone never forces a new route.
        await Assert.That(world.Mover(actor).Route).IsEqualTo(serial);

        world.Structure("crate", 1450, 150);
        world.Run(80);
        await Assert.That(world.Mover(actor).Route).IsNotEqualTo(serial);
        await Assert.That(world.Inspect(receipts[0]).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task Movers_crossing_one_leaf_share_its_mesh()
    {
        var (world, _, _) = Movers(4);
        var shared = 0;
        for (var i = 0; i < 300; i++)
        {
            world.Run(0.1);
            shared = Math.Max(shared, world.Navigation.Summaries().Max(s => s.Demand));
        }

        var statistics = world.Navigation.Statistics;
        await Assert.That(shared).IsGreaterThan(1);
        await Assert.That(statistics.PeakMeshBytes).IsGreaterThan(0);
        await Assert.That(statistics.Meshes).IsEqualTo(0);
    }

    [Test]
    public async Task Scratch_is_given_back_on_request()
    {
        var world = World();
        var query = new NavigationQuery();
        var corridor = new NavigationCorridor();
        var (a, b) = (world.At(100, 100), world.At(18_200, 18_200));
        world.Edit(c => world.Navigation.Plan(c, 0, a, b, query, corridor));
        var (used, legs) = (query.Capacity, corridor.Capacity);
        query.TrimExcess();
        corridor.Clear();
        corridor.TrimExcess();
        await Assert.That(used).IsGreaterThan(100);
        await Assert.That(query.Capacity).IsEqualTo(0);
        await Assert.That(legs).IsGreaterThan(4);
        await Assert.That(corridor.Capacity).IsEqualTo(0);
    }
}
