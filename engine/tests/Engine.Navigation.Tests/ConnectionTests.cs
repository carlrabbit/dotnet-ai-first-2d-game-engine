using Engine.Simulation;

namespace Engine.Navigation.Tests;

/// <summary>Connections are looked up where the search is, and resolved only when it would take them.</summary>
public class ConnectionTests
{
    private const int Size = 200_000;

    /// <summary>A walled square with one link over the wall, and many links far off and in another context.</summary>
    private static NavWorld World(int irrelevant, out NavigationProfile profile)
    {
        var manifest = new Manifest().Context("far")
            .Domain("land", "ground", Manifest.Box(0, 0, Size, Size))
            .Domain("away", "far", Manifest.Box(0, 0, Size, Size))
            .Restrict("ground", 5000, 0, 5100, Size)
            .Connect("over", "ground", (4900, 1000), "ground", (5300, 1000));
        var names = new List<string> { "over" };
        for (var i = 0; i < irrelevant; i++)
        {
            var (x, z) = (100_000 + (i % 40 * 2000), 100_000 + (i / 40 * 2000));
            manifest.Connect($"noise{i}", "ground", (x, z), "far", (x, z));
            names.Add($"noise{i}");
        }

        profile = NavWorld.Walker() with { Domains = ["land", "away"], Connections = [.. names] };
        return new NavWorld(manifest, [profile], options: new NavigationOptions());
    }

    [Test]
    public async Task Connections_out_of_reach_derive_nothing()
    {
        var alone = World(0, out _);
        var crowded = World(800, out _);
        foreach (var world in new[] { alone, crowded })
        {
            // Something to split the ground, so that derivation would show.
            for (var i = 0; i < 40; i++)
            {
                world.Structure("crate", 1000 + (i % 8 * 500), 2000 + (i / 8 * 500));
            }

            await Assert.That(world.Find(world.At(200, 1000), world.At(9000, 1000)).Status).IsEqualTo(RouteStatus.Success);
        }

        var (a, b) = (alone.Navigation.Statistics, crowded.Navigation.Statistics);
        await Assert.That(b.SummariesBuilt).IsEqualTo(a.SummariesBuilt);
        await Assert.That(b.MeshesBuilt).IsEqualTo(a.MeshesBuilt);
        await Assert.That(b.AnchorsResolved).IsEqualTo(a.AnchorsResolved);
        await Assert.That(b.AnchorsResolved).IsEqualTo(2);
    }

    [Test]
    public async Task A_resolved_end_is_reused_until_a_change_reaches_it()
    {
        var world = World(0, out _);
        var (a, b) = (world.At(200, 1000), world.At(9000, 1000));
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
        world.Find(a, b);
        await Assert.That(world.Navigation.Statistics.AnchorsResolved).IsEqualTo(2);
        await Assert.That(world.Find(b, a).Status).IsEqualTo(RouteStatus.Unreachable);

        var block = world.Structure("crate", 5300, 1000);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);
        world.Edit(c =>
        {
            c.DestroyEntity(block);
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task An_underivable_exit_is_unavailable_not_unreachable()
    {
        var manifest = new Manifest().Context("far")
            .Domain("land", "ground", Manifest.Box(0, 0, Size, Size))
            .Domain("away", "far", Manifest.Box(0, 0, Size, Size))
            .Connect("up", "ground", (4000, 1000), "far", (150_000, 150_000));
        var profile = NavWorld.Walker(connections: "up") with { Domains = ["land", "away"] };
        var world = new NavWorld(manifest, [profile], options: new NavigationOptions());

        // Enough on each side of the other context to cut it between the exit and the goal.
        for (var i = 0; i < 12; i++)
        {
            world.Structure("crate", 30_000 + (i * 500), 30_000, context: "far");
            world.Structure("crate", 160_000 + (i * 500), 160_000, context: "far");
        }

        var (a, b) = (world.At(200, 1000), world.At(20_000, 20_000, "far"));
        world.Navigation.Fault = (box, detail) => !detail && box.MinX >= 100_000;
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unavailable);
        world.Navigation.Fault = null;
        world.Navigation.Trim();
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task The_index_finds_exactly_the_departures_in_a_rectangle()
    {
        var random = new Random(9);
        var all = Enumerable.Range(0, 2000).Select(i => new Departure(i, 2 * i, (2 * i) + 1, random.Next(100), random.Next(100))).ToArray();
        var index = new DepartureIndex([.. all]);
        var found = new List<int>();
        for (var i = 0; i < 200; i++)
        {
            double x = random.Next(100), z = random.Next(100), w = random.Next(30), d = random.Next(30);
            found.Clear();
            index.Query(x, z, x + w, z + d, found);
            var actual = found.Select(f => index.Items[f].Connection).Order().ToArray();
            var expected = all.Where(p => p.X >= x && p.X <= x + w && p.Z >= z && p.Z <= z + d).Select(p => p.Connection).Order().ToArray();
            await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        }
    }
}
