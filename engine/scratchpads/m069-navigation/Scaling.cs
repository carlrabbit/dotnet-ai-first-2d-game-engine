using System.Diagnostics;
using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace M069.Scratchpad;

/// <summary>
/// A sustained population: every actor walks to a new place when it arrives, or after two seconds without
/// progress (an authored retry). Nothing here allocates per tick after warmup.
/// </summary>
internal sealed class Crowd
{
    private readonly int _side;
    private readonly Random _random;
    private readonly double[] _stalled;

    public Crowd(int actors, int spacing, string strategy, ResolverKind resolver, int seed, Steering? steering = null)
    {
        var perRow = (int)Math.Ceiling(Math.Sqrt(actors));
        _side = (perRow * spacing) + 60;
        _random = new Random(seed);
        _stalled = new double[actors];
        var agents = new Agent[actors];
        for (var i = 0; i < actors; i++)
        {
            var a = agents[i] = new Agent
            {
                Id = i,
                X = 30 + (spacing / 2) + (i % perRow * spacing),
                Z = 30 + (spacing / 2) + (i / perRow * spacing),
                Strategy = strategy == "A" || (strategy == "mixed" && i % 2 == 0) ? Strategy.Direct : Strategy.Reactive,
                Steering = steering ?? new Steering(),
            };
            a.Head((a.X, a.Z));
            Retarget(a);
        }

        Sim = new Sim(agents, new RectStructure(_side, _side, 30), resolver);
    }

    public Sim Sim { get; }

    public int Side => _side;

    public long Retries { get; private set; }

    public void Step()
    {
        var agents = Sim.Agents;
        for (var i = 0; i < agents.Length; i++)
        {
            var a = agents[i];
            if (a.Arrived)
            {
                Retarget(a);
            }
            else if (_stalled[i] >= 2)
            {
                Retries++;
                Retarget(a);
                _stalled[i] = 0;
            }
        }

        Sim.Step(0.1);
        for (var i = 0; i < agents.Length; i++)
        {
            _stalled[i] = agents[i].Vx == 0 && agents[i].Vz == 0 ? _stalled[i] + 0.1 : 0;
        }
    }

    private void Retarget(Agent a)
    {
        a.Path[0] = (_random.Next(30, _side - 30), _random.Next(30, _side - 30));
        a.Next = 0;
        a.Arrived = false;
    }
}

internal sealed record DetachedScale(
    int Actors, string Density, int SideCm, string Strategy, string Resolver, double BytesPerTick, double BytesPerSimSecond, int Gen0,
    int Gen1, int Gen2, double MillisecondsPerTick, double CandidatePairsPerTick, double PairChecksPerTick, double ConflictsPerTick,
    double NeighborsPerTick, double SweepChecksPerTick, int MaxPairChecksInATick, int MaxRestrictionsInATick, double ProposalsPerTick,
    double RefusedPerTick, double CentimetresPerActorSecond, int Arrivals, long Retries, long OracleViolations, string CapacityByCycle,
    double WarmupBytes, long RetainedBytes);

internal sealed record RealScale(
    int Actors, string Density, double BytesPerTick, double MillisecondsPerTick, double BlockedShare, double CentimetresPerActorSecond,
    int Arrivals, long Retries, string Routes, int Gen0, int Gen1, int Gen2);

internal sealed record SeedRow(
    int Actors, string Density, string Strategy, int Seed, double CentimetresPerActorSecond, int Arrivals, long Retries,
    double WaitingShare);

internal static class Scaling
{
    private const int Warm = 200, Measured = 300;

    public static object Run()
    {
        var detached = new List<DetachedScale>();
        foreach (var (density, spacing) in new[] { ("sparse 4m²/actor", 200), ("dense 1m²/actor", 100) })
        {
            foreach (var actors in new[] { 32, 128, 512, 1024 })
            {
                foreach (var (strategy, resolver, steering) in new[]
                {
                    ("A", ResolverKind.Conservative, new Steering()),
                    ("A", ResolverKind.AlignedStop, new Steering()),
                    ("B", ResolverKind.AlignedStop, new Steering()),
                    ("mixed", ResolverKind.AlignedStop, new Steering()),
                    ("B-no-retreat", ResolverKind.AlignedStop, new Steering(NoRetreat: true)),
                })
                {
                    detached.Add(Detached(actors, spacing, density, strategy, resolver, steering));
                }

                Console.WriteLine($"detached {density} {actors}");
            }
        }

        var seeds = new List<SeedRow>();
        foreach (var (density, spacing) in new[] { ("sparse 4m²/actor", 200), ("dense 1m²/actor", 100) })
        {
            foreach (var strategy in new[] { "A", "B", "B-no-retreat" })
            {
                foreach (var seed in new[] { 47, 48, 49 })
                {
                    seeds.Add(Seeded(spacing, density, strategy, seed));
                }
            }
        }

        var real = new List<RealScale>();
        foreach (var (density, spacing) in new[] { ("sparse 4m²/actor", 200), ("dense 1m²/actor", 100) })
        {
            foreach (var actors in new[] { 32, 128, 512, 1024 })
            {
                real.Add(Real(actors, spacing, density));
                Console.WriteLine($"real {density} {actors}");
            }
        }

        return new { warmupTicks = Warm, measuredTicks = Measured, hz = 10, detached, seeds, realEngine = real };
    }

    private static SeedRow Seeded(int spacing, string density, string strategy, int seed)
    {
        var crowd = new Crowd(
            128, spacing, strategy == "A" ? "A" : "B", ResolverKind.AlignedStop, seed,
            new Steering(NoRetreat: strategy == "B-no-retreat"));
        for (var t = 0; t < Warm + Measured; t++)
        {
            crowd.Step();
        }

        var agents = crowd.Sim.Agents;
        var seconds = (Warm + Measured) / 10.0;
        return new SeedRow(
            128, density, strategy, seed, Math.Round(agents.Sum(a => a.Distance) / 128 / seconds, 1), agents.Sum(a => a.Arrivals),
            crowd.Retries, Math.Round(agents.Sum(a => a.Waiting) / (128 * seconds), 3));
    }

    private static DetachedScale Detached(
        int actors, int spacing, string density, string strategy, ResolverKind resolver, Steering steering)
    {
        var kind = strategy == "B-no-retreat" ? "B" : strategy;
        GC.Collect();
        var held = GC.GetTotalMemory(true);
        var crowd = new Crowd(actors, spacing, kind, resolver, 47, steering);
        var cold = GC.GetAllocatedBytesForCurrentThread();
        for (var t = 0; t < Warm; t++)
        {
            crowd.Step();
        }

        cold = GC.GetAllocatedBytesForCurrentThread() - cold;
        var sim = crowd.Sim;
        sim.Counters.Clear();
        var distance = sim.Agents.Sum(a => a.Distance);
        var arrivals = sim.Agents.Sum(a => a.Arrivals);
        var retries = crowd.Retries;
        var (g0, g1, g2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (var t = 0; t < Measured; t++)
        {
            crowd.Step();
        }

        clock.Stop();
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        var (d0, d1, d2) = (GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1, GC.CollectionCount(2) - g2);
        var c = sim.Counters;
        var moved = sim.Agents.Sum(a => a.Distance) - distance;
        var arrived = sim.Agents.Sum(a => a.Arrivals) - arrivals;
        var row = (c.CandidatePairs, c.PairChecks, c.Conflicts, c.Neighbors, c.SweepChecks, c.MaxChecksPerTick,
            c.MaxChainPerTick, c.Proposals, c.Refused);
        var retained = GC.GetTotalMemory(true) - held;
        var measuredRetries = crowd.Retries - retries;

        // Repeated cycles: capacities must settle, not grow with time.
        var capacities = new List<string>();
        for (var cycle = 0; cycle < 4; cycle++)
        {
            for (var t = 0; t < Measured; t++)
            {
                crowd.Step();
            }

            var (pairs, queue, links, cells, segments) = sim.Capacities;
            capacities.Add($"{pairs}/{queue}/{links}/{cells}/{segments}");
        }

        // The oracle runs on its own replica, outside every measurement.
        var oracle = new Oracle();
        var checkedCrowd = new Crowd(actors, spacing, kind, resolver, 47, steering);
        var poses = new (int, int)[actors];
        for (var t = 0; t < (actors > 128 ? 60 : Measured); t++)
        {
            for (var i = 0; i < actors; i++)
            {
                poses[i] = (checkedCrowd.Sim.Agents[i].X, checkedCrowd.Sim.Agents[i].Z);
            }

            checkedCrowd.Step();
            oracle.Check(checkedCrowd.Sim, poses);
        }

        double per = Measured;
        return new DetachedScale(
            actors, density, crowd.Side, strategy, resolver.ToString(), bytes / per, bytes / (per / 10), d0, d1, d2,
            Math.Round(clock.Elapsed.TotalMilliseconds / per, 4), row.CandidatePairs / per, row.PairChecks / per, row.Conflicts / per,
            row.Neighbors / per, row.SweepChecks / per, row.MaxChecksPerTick, row.MaxChainPerTick, row.Proposals / per,
            row.Refused / per, Math.Round(moved / actors / (per / 10), 1), arrived, measuredRetries, oracle.Violations,
            string.Join(" ", capacities), cold, retained);
    }

    private static RealScale Real(int actors, int spacing, string density)
    {
        var perRow = (int)Math.Ceiling(Math.Sqrt(actors));
        var side = (perRow * spacing) + 60;
        var world = new NavWorld(
            NavWorld.Square(side),
            policies: [NavWorld.Walk(speed: 200) with { BlockedRetries = 1_000_000 }],
            options: new NavigationOptions());
        var random = new Random(47);
        var ids = new EntityId[actors];
        var receipts = new MovementReceipt[actors];
        var last = new (int X, int Z)[actors];
        var stalled = new int[actors];
        for (var i = 0; i < actors; i++)
        {
            last[i] = (30 + (spacing / 2) + (i % perRow * spacing), 30 + (spacing / 2) + (i / perRow * spacing));
            ids[i] = world.Actor(last[i].X, last[i].Z, definition: "red");
            receipts[i] = world.Go(ids[i], world.At(random.Next(30, side - 30), random.Next(30, side - 30)));
        }

        long bytes = 0, blocked = 0, retries = 0;
        var arrivals = 0;
        double milliseconds = 0, distance = 0;
        var tick = SimulationDuration.FromMilliseconds(100);
        var (g0, g1, g2) = (0, 0, 0);
        for (var t = 0; t < Warm + Measured; t++)
        {
            var measuring = t >= Warm;
            if (t == Warm)
            {
                (g0, g1, g2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            }

            var clock = Stopwatch.GetTimestamp();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var advanced = world.Clock.AdvanceBy(tick);
            var spent = GC.GetAllocatedBytesForCurrentThread() - before;
            if (advanced.Rejected != 0)
            {
                throw new InvalidOperationException($"movement rejected: {advanced}");
            }

            if (measuring)
            {
                bytes += spent;
                milliseconds += Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
            }

            // Observation and new intentions lie outside the measured step.
            for (var i = 0; i < actors; i++)
            {
                var now = world.Position(ids[i]);
                var state = world.Inspect(receipts[i]);
                var step = Math.Sqrt(Math.Pow(now.X - last[i].X, 2) + Math.Pow(now.Z - last[i].Z, 2));
                last[i] = now;
                stalled[i] = step == 0 ? stalled[i] + 1 : 0;
                if (measuring)
                {
                    distance += step;
                    blocked += state.Status == MovementStatus.Blocked ? 1 : 0;
                }

                var arrived = state.Status == MovementStatus.Arrived;
                if (arrived || stalled[i] >= 20 || state.Terminal)
                {
                    arrivals += measuring && arrived ? 1 : 0;
                    retries += measuring && !arrived ? 1 : 0;
                    stalled[i] = 0;
                    world.Clock.Execute(
                        world.Movement.Destination,
                        new MoveDestination(receipts[i], world.At(random.Next(30, side - 30), random.Next(30, side - 30))));
                    receipts[i] = world.Current(ids[i]);
                }
            }
        }

        return new RealScale(
            actors, density, bytes / (double)Measured, Math.Round(milliseconds / Measured, 4),
            Math.Round(blocked / (double)(Measured * actors), 3), Math.Round(distance / actors / (Measured / 10.0), 1), arrivals,
            retries, world.Movement.Routes.ToString(), GC.CollectionCount(0) - g0, GC.CollectionCount(1) - g1,
            GC.CollectionCount(2) - g2);
    }
}
