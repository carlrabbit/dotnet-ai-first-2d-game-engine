namespace Engine.Navigation.Tests;

/// <summary>Connectivity between leaves is derived once, follows every change, and is searched without repetition.</summary>
public class AdjacencyTests
{
    /// <summary>A wall of crates across a square with one gate.</summary>
    private static NavWorld Wall(out List<EntityId> gate)
    {
        var world = new NavWorld(NavWorld.Square(20_000));
        for (var x = 50; x < 20_000; x += 100)
        {
            if (x is < 15_000 or >= 15_300)
            {
                world.Structure("crate", x, 10_000);
            }
        }

        gate = [];
        return world;
    }

    [Test]
    public async Task A_repeated_search_derives_no_adjacency_and_weighs_each_exit_about_once()
    {
        var world = Wall(out _);
        var (a, b) = (world.At(2000, 2000), world.At(2000, 18_000));
        var (status, query) = world.Find(a, b);
        var first = world.Navigation.Statistics;
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        query = world.Find(a, b).Query;
        var after = world.Navigation.Statistics;
        await Assert.That(after.AdjacenciesBuilt).IsEqualTo(first.AdjacenciesBuilt);
        await Assert.That(after.Exits).IsEqualTo(first.Exits);
        await Assert.That(query.Dominated).IsGreaterThan(0);

        // Weighing every entry of every exit's leaf would cost many times this.
        await Assert.That((long)query.Crossings).IsLessThanOrEqualTo(after.Exits * 8);
    }

    [Test]
    public async Task Closing_and_reopening_a_gate_renews_only_the_lists_around_it()
    {
        var world = Wall(out var gate);
        var (a, b) = (world.At(2000, 2000), world.At(2000, 18_000));
        var open = world.Find(a, b);
        var built = world.Navigation.Statistics;
        for (var x = 15_050; x < 15_300; x += 100)
        {
            gate.Add(world.Structure("crate", x, 10_000));
        }

        var dropped = world.Navigation.Statistics;
        await Assert.That(dropped.Exits).IsLessThan(built.Exits);
        await Assert.That(dropped.Exits).IsGreaterThan(built.Exits / 2);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);

        foreach (var id in gate)
        {
            world.Edit(c =>
            {
                c.DestroyEntity(id);
                return true;
            });
        }

        var before = world.Navigation.Statistics.AdjacenciesBuilt;
        var reopened = world.Find(a, b);
        await Assert.That(reopened.Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(NavWorld.Length(a, reopened.Query.Waypoints))
            .IsBetween(NavWorld.Length(a, open.Query.Waypoints) - 1, NavWorld.Length(a, open.Query.Waypoints) + 1);
        await Assert.That(world.Navigation.Statistics.AdjacenciesBuilt - before).IsLessThan(built.AdjacenciesBuilt / 2);
    }

    [Test]
    public async Task No_list_refers_to_a_replaced_leaf()
    {
        var world = new NavWorld(NavWorld.Square());
        var random = new Random(5);
        var placed = new List<EntityId>();
        for (var round = 0; round < 40; round++)
        {
            if (placed.Count > 12)
            {
                var id = placed[random.Next(placed.Count)];
                placed.Remove(id);
                world.Edit(c =>
                {
                    c.DestroyEntity(id);
                    return true;
                });
            }
            else
            {
                placed.Add(world.Structure("fence", random.Next(200, 2800), random.Next(200, 2800), random.Next(360)));
            }

            world.Find(world.At(20, 20), world.At(2980, 2980));
            var live = world.Navigation.Summaries().ToHashSet();
            var lists = live.SelectMany(s => s.Adjacency).Where(l => l is not null).ToArray();
            await Assert.That(lists.SelectMany(l => l!.Around).All(live.Contains)).IsTrue();
            await Assert.That(live.SelectMany(s => s.Readers).All(live.Contains)).IsTrue();
        }
    }
}
