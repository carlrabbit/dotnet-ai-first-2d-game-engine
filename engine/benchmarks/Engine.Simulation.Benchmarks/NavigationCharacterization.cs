using System.Diagnostics;
using System.Text.Json;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Resource evidence for navigation: what construction builds and retains, what a local change rebuilds, and
/// process wide allocation and retention once warm. Times are diagnostic on a shared machine.
/// </summary>
internal static class NavigationCharacterization
{
    public static int Run(string[] args)
    {
        var report = new
        {
            sparse = Sparse(),
            dense = new[] { Dense(6400), Dense(3200), Dense(1600) },
            movement = new[] { Movement(100, false), Movement(1000, false), Movement(100, true), Movement(1000, true) },
            environment = new { Environment.OSVersion.VersionString, Environment.ProcessorCount, runtime = Environment.Version.ToString() },
        };
        var text = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(text);
        var at = Array.IndexOf(args, "--out");
        if (at >= 0 && at + 1 < args.Length)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[at + 1]))!);
            File.WriteAllText(args[at + 1], text);
        }

        return 0;
    }

    private static object Construct(NavigationWorkload world, NavigationQuery query, NavPoint from, NavPoint to)
    {
        var before = world.Navigation.Statistics;
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        var status = world.Find(from, to, query);
        clock.Stop();
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var after = world.Navigation.Statistics;
        return new
        {
            metres = Math.Round(Math.Sqrt(Math.Pow(to.X - (double)from.X, 2) + Math.Pow(to.Z - (double)from.Z, 2)) / 100),
            status = status.ToString(),
            query.Expanded,
            waypoints = query.Waypoints.Length,
            regionsBuilt = after.RegionsBuilt - before.RegionsBuilt,
            constructionBytes = allocated,
            coldMilliseconds = Math.Round(clock.Elapsed.TotalMilliseconds, 1),
            queryCapacity = query.Capacity,
        };
    }

    private static object Warm(NavigationWorkload world, NavigationQuery query, NavPoint from, NavPoint to)
    {
        const int Rounds = 200;
        for (var i = 0; i < Rounds; i++)
        {
            world.Find(from, to, query);
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < Rounds; i++)
        {
            world.Find(from, to, query);
        }

        clock.Stop();
        return new
        {
            queries = Rounds,
            processBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated,
            microsecondsEach = Math.Round(clock.Elapsed.TotalMicroseconds / Rounds, 1),
        };
    }

    private static object Statistics(NavigationWorkload world) => world.Navigation.Statistics;

    /// <summary>A 29 by 21 kilometre domain: only what queries reach is derived.</summary>
    private static object Sparse()
    {
        var world = new NavigationWorkload(2_900_000, 2_100_000);
        var query = new NavigationQuery();
        var empty = Statistics(world);
        NavPoint from = world.At(1_000_000, 1_000_000);
        var routes = new[] { 100, 500, 2_000 }
            .Select(m => Construct(world, query, from, world.At(1_000_000 + (m * 80), 1_000_000 + (m * 60)))).ToArray();
        var far = world.At(1_160_000, 1_120_000);
        return new
        {
            domain = "2,900,000 x 2,100,000 cm, region 3,200 cm (default)",
            regionsIfAllDerived = 907 * 657,
            empty,
            routes,
            warm = Warm(world, query, from, far),
            retained = Statistics(world),
        };
    }

    /// <summary>100 by 100 metres with a one metre crate every 4 metres.</summary>
    private static object Dense(int regionSize)
    {
        var world = new NavigationWorkload(10_000, 10_000, regionSize);
        var crates = world.Crates(10_000, 10_000, 400);
        var query = new NavigationQuery();
        var (from, to) = (world.At(200, 200), world.At(9_800, 9_800));
        var cold = Construct(world, query, from, to);
        var built = world.Navigation.Statistics;
        var warm = Warm(world, query, from, to);

        // One crate appears in the middle of a region, then leaves again.
        var crate = world.Crate(3_000, 3_000);
        var added = world.Navigation.Statistics.RegionsInvalidated - built.RegionsInvalidated;
        var rebuild = Construct(world, query, from, to);
        var mid = world.Navigation.Statistics;
        world.Move(crate, 5_000, 5_000);
        var moved = world.Navigation.Statistics.RegionsInvalidated - mid.RegionsInvalidated;
        var again = Construct(world, query, from, to);
        return new
        {
            domain = "10,000 x 10,000 cm",
            regionSize,
            crates,
            cold,
            built,
            warm,
            locality = new { regionsDroppedByAdd = added, afterAdd = rebuild, regionsDroppedByMove = moved, afterMove = again },
        };
    }

    private static object Movement(int movers, bool destinations)
    {
        var world = new NavigationWorkload(2_900_000, 2_100_000);
        var clock = Stopwatch.StartNew();
        var setup = GC.GetTotalAllocatedBytes(precise: true);
        world.Movers(movers, destinations, 20_000);

        // Derive the ground held directions will reach, so that the measured batches construct nothing.
        if (!destinations)
        {
            var side = 1_000 + ((int)Math.Ceiling(Math.Sqrt(movers)) * 400);
            var query = new NavigationQuery();
            for (var z = 100; z < side + 12_000; z += 1_600)
            {
                for (var x = 100; x < side + 1_600; x += 1_600)
                {
                    world.Find(world.At(x, z), world.At(x, z), query);
                }
            }
        }

        for (var i = 0; i < 100; i++)
        {
            world.Tick();
        }

        setup = GC.GetTotalAllocatedBytes(precise: true) - setup;
        var setupSeconds = clock.Elapsed.TotalSeconds;
        var retained = GC.GetTotalMemory(forceFullCollection: true);
        var routes = world.Movement.Routes;
        var built = world.Navigation.Statistics.RegionsBuilt;
        const int Ticks = 600;
        var gen0 = GC.CollectionCount(0);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        clock.Restart();
        for (var i = 0; i < Ticks; i++)
        {
            world.Tick();
        }

        clock.Stop();
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        return new
        {
            movers,
            intent = destinations ? "destination 200 m ahead" : "held direction",
            density = "one per 16 square metres",
            setupAndWarmupBytes = setup,
            setupAndWarmupSeconds = Math.Round(setupSeconds, 1),
            measuredBatches = Ticks,
            processBytes = allocated,
            gen0Collections = GC.CollectionCount(0) - gen0,
            regionsBuiltDuringMeasurement = world.Navigation.Statistics.RegionsBuilt - built,
            millisecondsPerBatch = Math.Round(clock.Elapsed.TotalMilliseconds / Ticks, 3),
            retainedBytesGrowth = GC.GetTotalMemory(forceFullCollection: true) - retained,
            routeBuffers = new { routes.Live, routes.Pooled, liveAfter = world.Movement.Routes.Live },
            navigation = Statistics(world),
        };
    }
}
