using System.Diagnostics;
using System.Text.Json;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Resource evidence for navigation: what a query constructs and retains, what a local change rebuilds, and
/// process wide allocation and retention under sustained demand. Times are diagnostic on a shared machine.
/// </summary>
internal static class NavigationCharacterization
{
    public static int Run(string[] args)
    {
        // An island without partitions to reuse is slow and large to search exhaustively; --island adds it.
        var island = args.Contains("--island");
        var only = Array.IndexOf(args, "--only") is var at0 and >= 0 ? args[at0 + 1].Split(',') : null;
        var report = new Dictionary<string, object>();
        void Add(string name, Func<object> scenario)
        {
            if (only is not null && !only.Contains(name))
            {
                return;
            }

            // Progress goes to the error stream: the report is the output.
            var clock = Stopwatch.StartNew();
            Console.Error.WriteLine($"{name}...");
            report[name] = scenario();
            Console.Error.WriteLine($"{name} {clock.Elapsed.TotalSeconds:F1} s");
        }

        Add("open", Open);
        Add("enclosedGoal", () => island
            ? new[] { Enclosed(200_000, 200_000), Enclosed(2_900_000, 2_100_000) }
            : [Enclosed(200_000, 200_000)]);
        Add("scattered", Scattered);
        Add("gate", Gate);
        Add("dense", () => args.Contains("--sensitivity")
            ? new[] { Dense(16), Dense(32), Dense(64), Dense(128), Dense(256), Dense(32, 4 << 20) }
            : [Dense(32), Dense(32, 4 << 20)]);
        Add("clearanceClasses", Classes);
        Add("connections", Connections);
        Add("weighted", Weighted);
        Add("demand", () => new[] { Demand(false), Demand(true) });
        Add("movement", () => new[]
        {
            Movement(100, false, false), Movement(1000, false, false), Movement(100, true, false), Movement(1000, true, false),
            Movement(100, true, true),
        });
        Add("sustained", NavigationSustained.Run);
        Add("irrelevantConnections", NavigationSustained.Irrelevant);
        Add("environment", () => new { Environment.OSVersion.VersionString, Environment.ProcessorCount, runtime = Environment.Version.ToString() });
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

    /// <summary>One cold query, then the same again.</summary>
    private static object Measure(NavigationWorkload world, NavigationQuery query, NavPoint from, NavPoint to, int profile = 0)
    {
        var (areas, meshes) = world.Built;
        var bytes = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        var status = world.Find(from, to, query, profile);
        clock.Stop();
        bytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
        var (nowAreas, nowMeshes) = world.Built;
        var (crossings, dominated) = (query.Crossings, query.Dominated);
        var (expanded, detailed, waypoints) = (query.Expanded, NavigationWorkload.Detailed(query), query.Waypoints.Length);
        var cost = Math.Round(query.Cost);

        var warmMeshes = world.Built.Meshes;
        var again = GC.GetTotalAllocatedBytes(precise: true);
        var warm = Stopwatch.StartNew();
        world.Find(from, to, query, profile);
        warm.Stop();
        again = GC.GetTotalAllocatedBytes(precise: true) - again;
        return new
        {
            status = status.ToString(),
            expanded,
            detailed,
            crossings,
            dominated,
            waypoints,
            cost,
            areasBuilt = nowAreas - areas,
            meshesBuilt = nowMeshes - meshes,
            coldBytes = bytes,
            coldMs = Math.Round(clock.Elapsed.TotalMilliseconds, 1),
            repeatBytes = again,
            repeatMeshes = world.Built.Meshes - warmMeshes,
            repeatMs = Math.Round(warm.Elapsed.TotalMilliseconds, 2),
            queryCapacity = query.Capacity,
        };
    }

    /// <summary>Long routes over empty ground.</summary>
    private static object Open() => new[] { (200_000, 200_000), (2_900_000, 2_100_000) }.Select(size =>
    {
        var world = new NavigationWorkload(size.Item1, size.Item2);
        var route = Measure(world, new NavigationQuery(), world.At(1_000, 1_000), world.At(161_000, 121_000));
        return new { domain = $"{size.Item1} x {size.Item2} cm", route, retained = world.Snapshot };
    }).ToArray();

    /// <summary>A goal walled in: the answer is Unreachable.</summary>
    private static object Enclosed(int width, int depth)
    {
        var world = new NavigationWorkload(width, depth);
        var (x, z) = (width - 50_000, depth - 50_000);
        world.Enclose(x, z);
        var query = new NavigationQuery();
        return new
        {
            domain = $"{width} x {depth} cm",
            query = Measure(world, query, world.At(1_000, 1_000), world.At(x, z)),
            retainedBytes = world.RetainedBytes,
            retained = world.Snapshot,
        };
    }

    private static object Scattered()
    {
        var world = new NavigationWorkload(200_000, 200_000);
        var crates = world.Crates(200_000, 200_000, 4_000);
        var route = Measure(world, new NavigationQuery(), world.At(1_000, 1_000), world.At(199_000, 199_000));
        return new { domain = "2 x 2 km, a crate every 40 m", crates, route, retainedBytes = world.RetainedBytes, retained = world.Snapshot };
    }

    /// <summary>A wall of crates across a 400 m square with one gate of 3 m, closed and opened again.</summary>
    private static object Gate()
    {
        var world = new NavigationWorkload(40_000, 40_000);
        for (var x = 50; x < 40_000; x += 100)
        {
            if (x is < 30_000 or >= 30_300)
            {
                world.Crate(x, 20_000);
            }
        }

        var query = new NavigationQuery();
        var (a, b) = (world.At(5_000, 5_000), world.At(5_000, 35_000));
        var open = Measure(world, query, a, b);
        var before = world.Dropped;
        var gate = new List<EntityId>();
        for (var x = 30_050; x < 30_300; x += 100)
        {
            gate.Add(world.Crate(x, 20_000));
        }

        var droppedByClosing = world.Dropped - before;
        var closed = Measure(world, query, a, b);
        before = world.Dropped;
        for (var i = 0; i < gate.Count; i++)
        {
            world.Move(gate[i], 1_000 + (i * 200), 1_000);
        }

        var droppedByOpening = world.Dropped - before;
        return new { open, droppedByClosing, closed, droppedByOpening, reopened = Measure(world, query, a, b), retained = world.Snapshot };
    }

    /// <summary>100 by 100 metres with a one metre crate every 4 metres.</summary>
    private static object Dense(int complexity, long retention = 0)
    {
        var world = new NavigationWorkload(10_000, 10_000, complexity, retention);
        var crates = world.Crates(10_000, 10_000, 400);
        var query = new NavigationQuery();
        var (from, to) = (world.At(200, 200), world.At(9_800, 9_800));
        var cold = Measure(world, query, from, to);
        var built = world.Snapshot;
        var before = world.Dropped;
        var crate = world.Crate(3_000, 3_000);
        var droppedByAdd = world.Dropped - before;
        var afterAdd = Measure(world, query, from, to);
        before = world.Dropped;
        world.Move(crate, 5_000, 5_000);
        var droppedByMove = world.Dropped - before;
        return new
        {
            complexity, retention, crates, cold, built, droppedByAdd, afterAdd, droppedByMove, afterMove = Measure(world, query, from, to),
        };
    }

    private static object Classes()
    {
        var world = new NavigationWorkload(20_000, 20_000);
        var crates = world.Crates(20_000, 20_000, 400);
        var query = new NavigationQuery();
        var (from, to) = (world.At(200, 200), world.At(19_800, 19_800));
        var walker = Measure(world, query, from, to);
        var cart = Measure(world, query, from, to, profile: 1);
        return new { domain = "200 x 200 m, a crate every 4 m", crates, walker, cart, retainedBytes = world.RetainedBytes, retained = world.Snapshot };
    }

    /// <summary>A one way connection from the ground to a roof over the same 200 m square.</summary>
    private static object Connections()
    {
        var world = new NavigationWorkload(20_000, 20_000, scene: new NavigationScene { Roof = true });
        world.Crates(20_000, 20_000, 2_000);
        var query = new NavigationQuery();
        var roof = new NavPoint(world.Roof, 19_000, 19_500);
        var up = Measure(world, query, world.At(19_000, 19_500), roof);
        var down = Measure(world, query, roof, world.At(19_000, 19_500));
        return new { up, down, retainedBytes = world.RetainedBytes };
    }

    /// <summary>Costly ground across the straight way, with a way round at one end.</summary>
    private static object Weighted()
    {
        var world = new NavigationWorkload(20_000, 20_000, scene: new NavigationScene { Mud = (0, 8_000, 17_000, 12_000) });
        world.Crates(20_000, 20_000, 2_000);
        var route = Measure(world, new NavigationQuery(), world.At(9_000, 1_000), world.At(9_000, 19_000));
        return new
        {
            route,
            straightCost = 18_000 + (4_000 * 3),
            note = "mud costs 4 from x 0 to 17,000; the way round its end is cheaper than through it",
            retainedBytes = world.RetainedBytes,
        };
    }

    /// <summary>
    /// Demand that keeps moving: routes of about 100 m, each further along a lattice of 2,500 places, three
    /// times over. Retention is read between queries.
    /// </summary>
    private static object Demand(bool dense)
    {
        // Obstructed queries derive their meshes each time, so that lattice is smaller.
        var places = dense ? 27 : 50;
        var queries = places * places * 3;
        var world = new NavigationWorkload(800_000, 800_000);
        var crates = dense ? world.Crates(60_000, 60_000, 800) : 0;
        var query = new NavigationQuery();
        var points = new List<object>();
        var clock = Stopwatch.StartNew();
        var succeeded = 0;
        for (var i = 0; i < queries; i++)
        {
            var step = dense ? 1_000 : 15_000;
            int x = 500 + (i % places * step), z = 500 + (i / places % places * step);
            succeeded += world.Find(world.At(x, z), world.At(x + 7_000, z + 7_000), query) == RouteStatus.Success ? 1 : 0;
            if ((i + 1) % (places * places / 2) == 0 || i + 1 == queries)
            {
                var (areas, meshes) = world.Built;
                points.Add(new
                {
                    queries = i + 1,
                    retainedBytes = world.RetainedBytes,
                    areasBuilt = areas,
                    meshesBuilt = meshes,
                    heapBytes = GC.GetTotalMemory(forceFullCollection: true),
                    queryCapacity = query.Capacity,
                });
            }
        }

        return new
        {
            domain = dense ? "crates every 8 m over 600 x 600 m" : "8 x 8 km without structures",
            crates,
            succeeded,
            queries,
            millisecondsPerQuery = Math.Round(clock.Elapsed.TotalMilliseconds / queries, 2),
            seconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
            final = world.Snapshot,
            checkpoints = points,
        };
    }

    private static object Movement(int movers, bool destinations, bool obstructed)
    {
        var world = new NavigationWorkload(2_900_000, 2_100_000);

        // Crates between the lanes, so that destination movers cross many partition leaves.
        var crates = 0;
        if (obstructed)
        {
            for (var z = 1_200; z < 26_000; z += 800)
            {
                for (var x = 800; x < 5_600; x += 800)
                {
                    world.Crate(x, z);
                    crates++;
                }
            }
        }

        var clock = Stopwatch.StartNew();
        var setup = GC.GetTotalAllocatedBytes(precise: true);
        world.Movers(movers, destinations, 20_000);
        for (var i = 0; i < 100; i++)
        {
            world.Tick();
        }

        setup = GC.GetTotalAllocatedBytes(precise: true) - setup;
        var setupSeconds = clock.Elapsed.TotalSeconds;
        var retained = GC.GetTotalMemory(forceFullCollection: true);
        var routes = world.Movement.Routes;
        var (areas, meshes) = world.Built;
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
            crates,
            density = "one per 16 square metres",
            setupAndWarmupBytes = setup,
            setupAndWarmupSeconds = Math.Round(setupSeconds, 1),
            measuredBatches = Ticks,
            processBytes = allocated,
            gen0Collections = GC.CollectionCount(0) - gen0,
            areasBuiltDuringMeasurement = world.Built.Areas - areas,
            meshesBuiltDuringMeasurement = world.Built.Meshes - meshes,
            millisecondsPerBatch = Math.Round(clock.Elapsed.TotalMilliseconds / Ticks, 3),
            retainedBytesGrowth = GC.GetTotalMemory(forceFullCollection: true) - retained,
            routeBuffers = new { routes.Live, routes.Pooled, liveAfter = world.Movement.Routes.Live },
            navigation = world.Snapshot,
        };
    }
}
