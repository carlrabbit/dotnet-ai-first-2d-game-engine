namespace M069.Scratchpad;

internal sealed record Reproduction(string Scenario, bool Hard, bool ReversedIds, int Ticks, int FirstDivergence, int MaxDivergenceCm);

internal sealed record BaselineRow(
    string Scenario, int Hz, bool Hard, bool ReversedIds, int Arrived, int Movers, double MinSeparationCm,
    double WaitingSeconds, double DistanceCm, string Terminal);

internal sealed record PropertyRow(
    string Resolver, int Cases, int Ticks, int Agents, bool Overlapping, bool AsymmetricPolicies, long Violations, double DeepestCm,
    double DistanceCm, long Refused, long Clipped, int MaxRestrictionsPerTick);

/// <summary>S1 to S3: the real baseline, its reproduction, the aligned resolvers, A against B and cadence.</summary>
internal static class Experiments
{
    private static readonly ResolverKind[] Resolvers =
        [ResolverKind.Conservative, ResolverKind.AlignedStop, ResolverKind.AlignedClip, ResolverKind.AlignedStopById, ResolverKind.AlignedSlide];

    public static object Simulate(List<Trace> traces)
    {
        var real = new Dictionary<Room, EngineStructure>();
        EngineStructure For(Room room) => real.TryGetValue(room, out var r) ? r : real[room] = new EngineStructure(room);

        // 1. The real engine, and how faithfully the detached conservative rule reproduces it.
        var baseline = new List<BaselineRow>();
        var reproduction = new List<Reproduction>();
        foreach (var scenario in Scenarios.All)
        {
            foreach (var hard in new[] { true, false })
            {
                foreach (var reversed in new[] { false, true })
                {
                    var run = Baseline.Run(scenario, 10, hard, reverseIds: reversed);
                    baseline.Add(new BaselineRow(
                        scenario.Name, 10, hard, reversed, run.Arrived, run.Movers, run.MinSeparationCm, run.WaitingSeconds,
                        run.DistanceCm, string.Join(",", run.Terminal.GroupBy(s => s).Select(g => $"{g.Key}x{g.Count()}"))));
                    if (scenario.Bodies.All(b => b.Kind != BodyKind.Resting))
                    {
                        reproduction.Add(Compare(For(scenario.Room), scenario, run, hard, reversed));
                    }
                }
            }
        }

        // Default tolerance: how long the shipped engine waits before it gives a request up.
        var defaults = new[] { Scenarios.Opposing, Scenarios.BlockerHolder, Scenarios.Door90 }.Select(s =>
        {
            var run = Baseline.Run(s, retries: 10);
            return new { s.Name, run.Arrived, run.Movers, Terminal = run.Terminal.ToArray() };
        }).ToList();

        // 2. S1 and S2: every resolver, both strategies, hard collision on and off, and a mixed population.
        var runs = new List<Outcome>();
        foreach (var scenario in Scenarios.All)
        {
            var structure = For(scenario.Room);
            var hz = 10;
            foreach (var resolver in Resolvers)
            {
                foreach (var hard in new[] { true, false })
                {
                    foreach (var (name, pick) in new (string, Func<int, Strategy>)[]
                    {
                        ("A", _ => Strategy.Direct), ("B", _ => Strategy.Reactive),
                        ("mixed", i => i % 2 == 0 ? Strategy.Direct : Strategy.Reactive),
                        ("B-no-retreat", _ => Strategy.Reactive),
                    })
                    {
                        if (name is "mixed" or "B-no-retreat" && resolver != ResolverKind.AlignedStop)
                        {
                            continue;
                        }

                        var agents = scenario.Agents(structure, hard, pick, new Steering(NoRetreat: name == "B-no-retreat"));
                        var variant = $"{name}/{resolver}/{(hard ? "hard" : "soft-only")}";
                        var replay = Replayed(scenario, name, resolver, hard);
                        runs.Add(Run.Detached(
                            scenario.Name, variant, new Sim(agents, structure, resolver), hz, scenario.Seconds,
                            scenario.Room, traces, replay, Removal(scenario)));
                    }
                }
            }

            // Reversed identifiers expose order bias in the recommended resolver.
            foreach (var strategy in new[] { Strategy.Direct, Strategy.Reactive })
            {
                var agents = scenario.Agents(structure, true, _ => strategy, new Steering(), reverseIds: true);
                runs.Add(Run.Detached(
                    scenario.Name, $"{Letter(strategy)}/AlignedStop/hard/reversed-ids", new Sim(agents, structure, ResolverKind.AlignedStop),
                    hz, scenario.Seconds, between: Removal(scenario)));
            }
        }

        // 3. S2: modest parameter variation and the two named anti symmetry variants, on discriminating cases.
        var variants = new (string Name, Steering S)[]
        {
            ("default", new()), ("gap60", new(SensingGap: 60)), ("gap180", new(SensingGap: 180)),
            ("weight0.4", new(Weight: 0.4)), ("weight1.2", new(Weight: 1.2)),
            ("headway0.25", new(Headway: 0.25)), ("headway0.75", new(Headway: 0.75)),
            ("side-bias0.5", new(SideBias: 0.5)), ("continuity0.5", new(Continuity: 0.5)),
            ("bias+continuity", new(SideBias: 0.5, Continuity: 0.5)),
            ("no-retreat", new(NoRetreat: true)), ("no-retreat+bias", new(SideBias: 0.5, NoRetreat: true)),
        };
        var sweeps = new List<Outcome>();
        foreach (var scenario in new[]
        {
            Scenarios.Following, Scenarios.Opposing, Scenarios.CrossingSame, Scenarios.Door90, Scenarios.Door180,
            Scenarios.BlockerHolder, Scenarios.Door90OneWay, Scenarios.Door180OneWay,
        })
        {
            foreach (var (name, steering) in variants)
            {
                var structure = For(scenario.Room);
                var agents = scenario.Agents(structure, true, _ => Strategy.Reactive, steering);
                var replay = name == "side-bias0.5" && scenario == Scenarios.Opposing ? "E02-B-side-bias" :
                    name == "no-retreat" && scenario == Scenarios.Door180 ? "E04-180-B-no-retreat" : null;
                sweeps.Add(Run.Detached(
                    scenario.Name, name, new Sim(agents, structure, ResolverKind.AlignedStop), 10, scenario.Seconds,
                    scenario.Room, traces, replay, Removal(scenario)));
            }
        }

        // 4. S3: cadence at equal semantic duration and preferred speed.
        var cadence = new List<Outcome>();
        var realCadence = new List<BaselineRow>();
        var clear = new Scenario("clear-route", new Room(3000, 1000), 15, new Body(100, 500, 2900, 500));
        var blocked = new Scenario("blocked-then-released", new Room(3000, 1000), 25,
            new Body(100, 500, 2900, 500), new Body(500, 500, 500, 500) { Kind = BodyKind.Holder, RemoveAt = 10 });
        foreach (var scenario in new[] { clear, blocked, Scenarios.Following, Scenarios.CrossingSame, Scenarios.CrossingFast, Scenarios.Door180, Scenarios.Door180OneWay })
        {
            foreach (var hz in new[] { 5, 10, 20, 30 })
            {
                var structure = For(scenario.Room);
                foreach (var strategy in new[] { Strategy.Direct, Strategy.Reactive })
                {
                    var slid = scenario.Agents(structure, true, _ => strategy, new Steering());
                    cadence.Add(Run.Detached(
                        scenario.Name, $"{Letter(strategy)}/AlignedSlide", new Sim(slid, structure, ResolverKind.AlignedSlide),
                        hz, scenario.Seconds, between: Removal(scenario)));
                    foreach (var noRetreat in strategy == Strategy.Direct ? new[] { false } : [false, true])
                    {
                        var agents = scenario.Agents(structure, true, _ => strategy, new Steering(NoRetreat: noRetreat));
                        cadence.Add(Run.Detached(
                            scenario.Name, $"{Letter(strategy)}{(noRetreat ? "-no-retreat" : "")}/AlignedStop",
                            new Sim(agents, structure, ResolverKind.AlignedStop), hz, scenario.Seconds, between: Removal(scenario)));
                    }
                }

                var run = Baseline.Run(scenario, hz);
                realCadence.Add(new BaselineRow(
                    scenario.Name, hz, true, false, run.Arrived, run.Movers, run.MinSeparationCm, run.WaitingSeconds,
                    run.DistanceCm, ArrivalTimes(run, scenario, hz)));
            }
        }

        // 5. S1: random small populations, checked by the independent oracle.
        var property = new List<PropertyRow>();
        foreach (var overlapping in new[] { false, true })
        {
            foreach (var asymmetric in new[] { false, true })
            {
                foreach (var resolver in Resolvers)
                {
                    property.Add(Random(resolver, overlapping, asymmetric));
                }
            }
        }

        return new
        {
            baseline,
            reproduction,
            defaultTolerance = defaults,
            runs,
            parameterSweep = sweeps,
            cadence,
            engineCadence = realCadence,
            property,
            s1Cases = Focused.Cases(),
        };
    }

    private static string Letter(Strategy s) => s == Strategy.Direct ? "A" : "B";

    private static string ArrivalTimes(BaselineRun run, Scenario scenario, int hz)
    {
        var parts = new List<string>();
        for (var i = 0; i < scenario.Bodies.Length; i++)
        {
            var b = scenario.Bodies[i];
            if (b.Kind != BodyKind.Mover)
            {
                continue;
            }

            var tick = run.Positions.FindIndex(p => p[i] == (b.GoalX, b.GoalZ));
            parts.Add(tick < 0 ? "-" : $"{tick * (1000 / hz) / 1000.0:0.###}s");
        }

        return $"tick={1000 / hz}ms arrivals={string.Join(" ", parts.Take(4))}{(parts.Count > 4 ? " …" : "")}";
    }

    private static string? Replayed(Scenario scenario, string strategy, ResolverKind resolver, bool hard)
    {
        var chosen = scenario == Scenarios.Following || scenario == Scenarios.Opposing || scenario == Scenarios.Door90 ||
            scenario == Scenarios.Door180 || scenario == Scenarios.BlockerHolder || scenario == Scenarios.Door180OneWay;
        var interesting = hard && (resolver == ResolverKind.AlignedStop || (resolver == ResolverKind.AlignedSlide && strategy == "A") || (resolver == ResolverKind.Conservative && strategy == "A"));
        return chosen && interesting && (strategy is "A" or "B") ? $"{scenario.Name}-{strategy}-{resolver}" : null;
    }

    public static Action<Sim, double>? Removal(Scenario scenario)
    {
        var bodies = scenario.Bodies;
        if (bodies.All(b => b.RemoveAt is null))
        {
            return null;
        }

        return (sim, now) =>
        {
            for (var i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].RemoveAt is { } at && now + 1e-9 >= at)
                {
                    // Removal: the body moves to a context of its own, where nothing meets it.
                    var agent = sim.Agents.Single(a => a.Id == i || a.Id == bodies.Length - i);
                    agent.Context = -1;
                }
            }
        };
    }

    private static Reproduction Compare(EngineStructure structure, Scenario scenario, BaselineRun engine, bool hard, bool reversed)
    {
        // With reversed identifiers the engine received the bodies in the other order.
        var ordered = reversed ? scenario with { Bodies = [.. scenario.Bodies.Reverse()] } : scenario;
        var sim = new Sim(
            ordered.Agents(structure, hard, _ => Strategy.Direct, new Steering()), structure, ResolverKind.Conservative);
        var between = Removal(ordered);
        var first = -1;
        var worst = 0;
        {
            for (var k = 1; k < engine.Positions.Count; k++)
            {
                between?.Invoke(sim, sim.Time);
                sim.Step(0.1);
                for (var i = 0; i < sim.Agents.Length; i++)
                {
                    if (sim.Agents[i].Context < 0)
                    {
                        continue;
                    }

                    var (x, z) = engine.Positions[k][i];
                    var off = Math.Max(Math.Abs(x - sim.Agents[i].X), Math.Abs(z - sim.Agents[i].Z));
                    worst = Math.Max(worst, off);
                    if (off > 0 && first < 0)
                    {
                        first = k;
                    }
                }
            }
        }

        return new Reproduction(scenario.Name, hard, reversed, engine.Positions.Count - 1, first, worst);
    }

    private static PropertyRow Random(ResolverKind resolver, bool overlapping, bool asymmetric)
    {
        const int cases = 200, ticks = 20, count = 24;
        var structure = new RectStructure(600, 600, 30);
        var oracle = new Oracle();
        double distance = 0;
        long refused = 0, clipped = 0;
        var chain = 0;
        var before = new (int, int)[count];
        for (var c = 0; c < cases; c++)
        {
            var random = new Random(4700 + c);
            var agents = new Agent[count];
            for (var i = 0; i < count; i++)
            {
                var a = agents[i] = new Agent { Id = i, Speed = random.Next(50, 800) };
                do
                {
                    (a.X, a.Z) = (random.Next(30, 571), random.Next(30, 571));
                }
                while (!overlapping && agents.Take(i).Any(o => Math.Pow(o.X - a.X, 2) + Math.Pow(o.Z - a.Z, 2) < 3600));
                a.Head((random.Next(30, 571), random.Next(30, 571)));
                if (asymmetric)
                {
                    // Half collide with nobody; a few have no movement at all.
                    a.Filter = i % 2 == 0 ? 0u : uint.MaxValue;
                    a.Mover = i % 7 != 0;
                }
            }

            var sim = new Sim(agents, structure, resolver);
            for (var t = 0; t < ticks; t++)
            {
                for (var i = 0; i < count; i++)
                {
                    before[i] = (agents[i].X, agents[i].Z);
                }

                sim.Step(0.1);
                oracle.Check(sim, before);
            }

            distance += agents.Sum(a => a.Distance);
            refused += sim.Counters.Refused;
            clipped += sim.Counters.Clipped;
            chain = Math.Max(chain, sim.Counters.MaxChainPerTick);
        }

        return new PropertyRow(
            resolver.ToString(), cases, ticks, count, overlapping, asymmetric, oracle.Violations,
            Math.Round(oracle.Deepest, 3), Math.Round(distance), refused, clipped, chain);
    }
}
