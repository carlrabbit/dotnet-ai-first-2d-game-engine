using Engine.Navigation;
using Engine.Navigation.Tests;

namespace M069.Scratchpad;

/// <summary>
/// E06, E08 and the guidance deviation case. Destination areas and waypoint refresh are DETACHED demonstrations
/// over REAL structural queries; material estimates and movement are the REAL engine.
/// </summary>
internal static class Guidance
{
    public static object Run(List<Trace> traces) => new
    {
        destinations = Destinations(),
        exactPointBaseline = ExactPoint(),
        deviation = Deviation(traces),
        material = Materials(),
        connection = Connection(),
    };

    private readonly record struct Area(int X0, int Z0, int X1, int Z1);

    private sealed record Choice(string Case, int SampleCm, string Outcome, int X, int Z, double RouteCm, string Executed);

    private static List<Choice> Destinations()
    {
        // A one metre machine with an acceptable 120 cm square on its west and on its east.
        var room = new Room(1000, 1000, (450, 450, 550, 550));
        Area west = new(300, 440, 420, 560), east = new(580, 440, 700, 560);
        var result = new List<Choice>
        {
            Pick("free", room, [west, east], [], 10),
            Pick("west-centre-occupied", room, [west, east], [(360, 500)], 10),
            Pick("west-full", room, [west, east], Grid(west), 10),
            Pick("both-full", room, [west, east], [.. Grid(west), .. Grid(east)], 10),
            Pick("target-gone", room, null, [], 10),
            Pick("target-moved-200cm-north", room, [west with { Z0 = 240, Z1 = 360 }, east with { Z0 = 240, Z1 = 360 }], [], 10),
            Pick("enclosed", new Room(1000, 1000, (500, 0, 540, 1000)), [east], [], 10),
        };

        // Four bodies leave only slivers: whether one is found depends on how finely candidates are sampled.
        (int, int)[] crowd = [(316, 456), (404, 456), (316, 544), (404, 544)];
        result.Add(Pick("slivers-coarse-sampling", room, [west], crowd, 40));
        result.Add(Pick("slivers-fine-sampling", room, [west], crowd, 2));
        return result;

        static (int, int)[] Grid(Area a) =>
            [(a.X0 + 30, a.Z0 + 30), (a.X0 + 90, a.Z0 + 30), (a.X0 + 30, a.Z0 + 90), (a.X0 + 90, a.Z0 + 90), (a.X0 + 60, a.Z0 + 60)];
    }

    private static Choice Pick(string name, Room room, Area[]? areas, (int X, int Z)[] bodies, int sample)
    {
        if (areas is null)
        {
            return new(name, sample, "InvalidTarget", 0, 0, 0, "not attempted");
        }

        var real = new EngineStructure(room);
        var best = double.MaxValue;
        var (bx, bz) = (0, 0);
        bool structural = false, free = false;
        foreach (var a in areas)
        {
            // One candidate per area: the free sample nearest the start; then the shortest real route among areas.
            var chosen = (X: 0, Z: 0, D: double.MaxValue);
            for (var x = a.X0; x <= a.X1; x += sample)
            {
                for (var z = a.Z0; z <= a.Z1; z += sample)
                {
                    if (!real.EngineClear(x, z, x, z))
                    {
                        continue;
                    }

                    structural = true;
                    var d = Math.Sqrt(Math.Pow(x - 100, 2) + Math.Pow(z - 500, 2));
                    if (d < chosen.D && bodies.All(b => Math.Pow(x - b.X, 2) + Math.Pow(z - b.Z, 2) >= 3600))
                    {
                        chosen = (x, z, d);
                    }
                }
            }

            if (chosen.D == double.MaxValue || real.Route(100, 500, chosen.X, chosen.Z) is not { } route)
            {
                continue;
            }

            free = true;
            var length = Length(100, 500, route);
            if (length < best)
            {
                (best, bx, bz) = (length, chosen.X, chosen.Z);
            }
        }

        if (!free)
        {
            var reachable = areas.Any(a => real.Route(100, 500, (a.X0 + a.X1) / 2, (a.Z0 + a.Z1) / 2) is not null);
            var outcome = !structural ? "StructurallyInvalid" : reachable ? "Occupied (structurally reachable)" : "Unreachable";
            return new(name, sample, outcome, 0, 0, 0, "not attempted");
        }

        var scenario = new Scenario(name, room, 10,
            [new Body(100, 500, bx, bz), .. bodies.Select(b => new Body(b.X, b.Z, b.X, b.Z) { Kind = BodyKind.Holder })]);
        var run = Baseline.Run(scenario);
        return new(name, sample, "Terminal", bx, bz, Math.Round(best, 1),
            $"REAL engine: {string.Join(",", run.Terminal.Take(1))} at {run.Positions[^1][0]}");
    }

    private static double Length(double x, double z, (double X, double Z)[] route)
    {
        var total = 0.0;
        foreach (var (px, pz) in route)
        {
            total += Math.Sqrt(Math.Pow(px - x, 2) + Math.Pow(pz - z, 2));
            (x, z) = (px, pz);
        }

        return total;
    }

    private static object ExactPoint()
    {
        var run = Baseline.Run(new Scenario("occupied-exact-point", new Room(1000, 1000, (450, 450, 550, 550)), 10,
            new Body(100, 500, 360, 500), new Body(360, 500, 360, 500) { Kind = BodyKind.Holder }));
        return new { run.Arrived, terminal = run.Terminal, position = run.Positions[^1][0].ToString(), run.WaitingSeconds };
    }

    private sealed record Displaced(string Policy, bool Arrived, int Refreshes, long StructuralClips, double DistanceCm, int X, int Z);

    private static List<Displaced> Deviation(List<Trace> traces)
    {
        var room = new Room(1000, 1000, (500, 200, 540, 800));
        var real = new EngineStructure(room);
        var results = new List<Displaced>();
        foreach (var refresh in new[] { false, true })
        {
            var agent = new Agent { X = 100, Z = 400 };
            agent.Head(real.Route(100, 400, 900, 500)!);
            var sim = new Sim([agent], real, ResolverKind.AlignedStop);
            var frames = new List<int[]>();
            var refreshes = 0;
            for (var t = 0; t < 120; t++)
            {
                if (t == 8)
                {
                    // Something carries the actor to the other end of the obstruction.
                    (agent.X, agent.Z, agent.Fx, agent.Fz) = (450, 850, 0, 0);
                }

                if (refresh && !agent.Arrived && !real.Clear(agent.X, agent.Z, agent.Path[agent.Next].X, agent.Path[agent.Next].Z))
                {
                    agent.Head(real.Route(agent.X, agent.Z, 900, 500)!);
                    refreshes++;
                }

                sim.Step(0.1);
                frames.Add([agent.X, agent.Z]);
            }

            var name = refresh ? "refresh-when-next-waypoint-not-clear" : "keep-stale-waypoints";
            results.Add(new(name, agent.Arrived, refreshes, sim.Counters.StructuralClips, agent.Distance, agent.X, agent.Z));
            traces.Add(new Trace(
                $"deviation-{name}", "displaced at 0.8 s (DETACHED guidance over REAL routing)", room.Width, room.Height,
                [.. room.Walls.Select(w => new[] { w.X0, w.Z0, w.X1, w.Z1 })], [30], ["Direct"], frames, 0.1));
        }

        return results;
    }

    private sealed record Estimate(
        string Layout, int PartitionComplexity, double ReferenceSeconds, double CoarseSeconds, double RouteEstimateSeconds,
        int RouteWaypoints, double Integrated25CmSeconds, double RealArrivalSeconds, double RealLengthCm);

    private static List<Estimate> Materials()
    {
        var results = new List<Estimate>();
        (string Name, int From, int To)[] layouts =
        [
            ("E08: first 10 m plain, then 20 m mud", 1100, 3200),
            ("mud only under the segment midpoint", 1400, 1800),
            ("13 m mud that the midpoint misses", 100, 1400),
            ("no mud", 3150, 3200),
        ];
        foreach (var (name, from, to) in layouts)
        {
            foreach (var complexity in new[] { 8, 64 })
            {
                var manifest = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 3200, 600)).Material("mud", from, 0, to, 600);
                var policy = NavWorld.Walk(speed: 200) with { MaterialSpeeds = new Dictionary<string, double> { ["mud"] = 0.5 } };
                var world = new NavWorld(manifest, policies: [policy], options: new NavigationOptions(complexity));
                var (_, query) = world.Find(world.At(100, 300), world.At(3100, 300));
                var estimate = world.Movement.EstimateRoute(0, world.At(100, 300), query.Waypoints, default(NoConnectionDurations));
                var coarse = world.Movement.EstimateCoarse(0, world.At(100, 300), world.At(3100, 300));
                var inMud = Math.Max(0, Math.Min(to, 3100) - Math.Max(from, 100));
                var reference = ((3000 - inMud) / 200.0) + (inMud / 100.0);

                // The movement rule: at most 25 cm at the speed of the material under its middle.
                double x = 100, seconds = 0;
                while (x < 3100 - 1e-9)
                {
                    var length = Math.Min(25, 3100 - x);
                    var middle = (int)Math.Floor(x + (length / 2));
                    seconds += length / (world.Content.MaterialAt(world.Ground, middle, 300) < 0 ? 200.0 : 100.0);
                    x += length;
                }

                var actor = world.Actor(100, 300);
                var receipt = world.Go(actor, world.At(3100, 300));
                var ticks = 0;
                while (world.Inspect(receipt).Status != MovementStatus.Arrived && ticks < 400)
                {
                    world.Run(0.1);
                    ticks++;
                }

                results.Add(new(
                    name, complexity, reference, coarse.Duration.Microseconds / 1e6, estimate.Duration.Microseconds / 1e6,
                    query.Waypoints.Length, Math.Round(seconds, 3), ticks / 10.0, world.Position(actor).X - 100));
            }
        }

        return results;
    }

    private static object Connection()
    {
        var manifest = new Manifest().Context("upper")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 600))
            .Domain("up", "upper", Manifest.Box(0, 0, 1000, 600))
            .Connect("stairs", "ground", (500, 300), "upper", (500, 300));
        var world = new NavWorld(manifest, profiles: [NavWorld.Walker(connections: "stairs") with { Domains = ["land", "up"] }]);
        var (status, query) = world.Find(world.At(100, 300), world.At(900, 300, "upper"));
        var estimate = status == RouteStatus.Success
            ? world.Movement.EstimateRoute(0, world.At(100, 300), query.Waypoints, default(NoConnectionDurations))
            : default;
        return new
        {
            route = status.ToString(),
            waypoints = query.Waypoints.Length,
            basis = estimate.Basis.ToString(),
            seconds = estimate.Duration.Microseconds / 1e6,
            lengthCm = estimate.Length,
        };
    }
}
