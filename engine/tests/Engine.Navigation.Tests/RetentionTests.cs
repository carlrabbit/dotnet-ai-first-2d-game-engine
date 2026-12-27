namespace Engine.Navigation.Tests;

/// <summary>Derived regions are kept within a budget; losing one changes no answer and no route.</summary>
public class RetentionTests
{
    private const int Region = 400;
    private const long Budget = 20_000;

    private static NavWorld World(long budget) => new(NavWorld.Square(20_000), options: new NavigationOptions(Region, RegionBudget: budget));

    private static void Explore(NavWorld world, int x, int z) => world.Find(world.At(x, z), world.At(x + 1500, z + 1500));

    private static bool Current(NavWorld world, NavigationQuery query) =>
        world.Edit(c => world.Navigation.IsCurrent(c, 0, query.Dependencies));

    [Test]
    public async Task Sustained_exploration_stays_within_the_budget()
    {
        var world = World(Budget);
        var (slots, most) = (0, 0L);
        for (var i = 0; i < 200; i++)
        {
            Explore(world, 100 + (i % 10 * 1800), 100 + (i / 10 % 10 * 1800));
            var now = world.Navigation.Statistics;
            most = Math.Max(most, now.RetainedBytes);
            if (i == 99)
            {
                slots = now.RegionSlots;
            }
        }

        var statistics = world.Navigation.Statistics;
        await Assert.That(most).IsLessThanOrEqualTo(Budget);
        await Assert.That(statistics.RegionsEvicted).IsGreaterThan(1000);
        await Assert.That(statistics.Regions).IsEqualTo((int)(statistics.RegionsBuilt - statistics.RegionsEvicted));
        await Assert.That(statistics.RegionSlots).IsEqualTo(slots);
    }

    [Test]
    public async Task A_dropped_region_is_derived_again_to_the_same_answer()
    {
        var world = World(Budget);
        world.Structure("crate", 900, 900);
        var (a, b) = (world.At(100, 100), world.At(1600, 1600));
        var (_, first) = world.Find(a, b);
        for (var i = 0; i < 10; i++)
        {
            Explore(world, 4000 + (i * 1500), 10_000);
        }

        var built = world.Navigation.Statistics.RegionsBuilt;
        var (status, again) = world.Find(a, b);

        await Assert.That(world.Navigation.Statistics.RegionsBuilt).IsGreaterThan(built);
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        await Assert.That(again.Waypoints.SequenceEqual(first.Waypoints)).IsTrue();
    }

    [Test]
    public async Task A_route_outlives_its_regions_but_not_a_change_in_one_of_them()
    {
        var world = World(0);
        var (_, held) = world.Find(world.At(100, 100), world.At(1600, 1600));
        await Assert.That(world.Navigation.Statistics.Regions).IsEqualTo(0);
        await Assert.That(Current(world, held)).IsTrue();

        world.Structure("crate", 15_000, 15_000);
        await Assert.That(Current(world, held)).IsTrue();

        // Nothing was cached to be dropped there, and the route is stale all the same.
        world.Structure("crate", 800, 800);
        await Assert.That(Current(world, held)).IsFalse();
    }

    [Test]
    public async Task A_route_older_than_the_change_history_is_stale()
    {
        var world = World(Budget);
        var (_, held) = world.Find(world.At(100, 100), world.At(1600, 1600));
        var far = world.Structure("crate", 15_000, 15_000);
        void Shift(int i) => world.Edit(c =>
        {
            var bodies = c.Write(world.Bodies);
            bodies.Set(far, bodies.Get(far) with { Position = new WorldPosition(15_000 + (i % 2), 0, 15_000) });
            return true;
        });

        // The crate appearing is one change; each shift records where it was and where it is.
        for (var i = 1; i <= (NavigationService.ChangeHistory / 2) - 1; i++)
        {
            Shift(i);
        }

        await Assert.That(Current(world, held)).IsTrue();
        Shift(0);
        await Assert.That(Current(world, held)).IsFalse();
    }

    [Test]
    public async Task A_finished_query_keeps_no_region_alive()
    {
        var world = World(0);
        var (_, query) = world.Find(world.At(100, 100), world.At(1600, 1600));
        await Assert.That(query.Nodes).IsEmpty();
        await Assert.That(query.Ends.All(e => e.From is null && e.To is null)).IsTrue();
    }

    [Test]
    public async Task Movers_arrive_and_respect_new_structures_while_regions_come_and_go()
    {
        var world = World(0);
        var actor = world.Actor(200, 200);
        var receipt = world.Go(actor, world.At(2600, 200));
        world.Run(2);
        var serial = world.Mover(actor).Route;
        world.Run(2);

        // Eviction alone never forces a new route.
        await Assert.That(world.Mover(actor).Route).IsEqualTo(serial);
        await Assert.That(world.Navigation.Statistics.Regions).IsEqualTo(0);

        world.Structure("crate", 1500, 200);
        world.Run(40);
        await Assert.That(world.Mover(actor).Route).IsNotEqualTo(serial);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }
}
