using System.Diagnostics;
using System.Text.Json;
using Engine.Gameplay;
using Engine.Gameplay.Examples;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Cohort decisions of the compact composition: time, process wide allocation and work counts. Each decision
/// row asks a whole cohort at one instant on a fresh world; reactive rows measure sensing and movement periods
/// of a horde. Wall time is this machine's, not a promise.
/// </summary>
internal static class DecisionCharacterization
{
    private sealed record Row(
        string Shape, int Actors, long Evaluations, long Attempts, long Expansions, long RouteQueries, long Plans,
        double Milliseconds, double MicrosecondsPerUnit, long AllocatedBytes, long BytesPerUnit);

    public static int Run(string[] args)
    {
        if (args is ["plans", ..])
        {
            return Plans(args[1..]);
        }

        var rows = new List<Row>();

        // Warm up every path once before anything is measured.
        _ = Cohort("warm", 20, new DecisionOptions(), oneAtATime: false);
        _ = Evaluate("warm", DecisionWorkload.Clones(20), 2);

        rows.Add(Evaluate("evaluate clones best-first", DecisionWorkload.Clones(500), 3));
        rows.Add(Evaluate("evaluate clones beam", DecisionWorkload.Clones(500, new DecisionOptions(Engine.Search.SearchStrategy.Beam)), 3));
        rows.Add(Evaluate("evaluate clones best-first bounded", DecisionWorkload.Clones(500, new DecisionOptions(Bound: true)), 3));
        rows.Add(Evaluate("evaluate survivors", DecisionWorkload.Survivors(100), 3));
        rows.Add(Cohort("commit clones direct, one at a time", 500, new DecisionOptions(), oneAtATime: true));
        rows.Add(Cohort("commit clones direct, batched", 500, new DecisionOptions(), oneAtATime: false));
        rows.Add(Cohort("commit clones staged, 1 evaluator", 500, new DecisionOptions(Staged: true), oneAtATime: false));
        rows.Add(Cohort("commit clones staged, 4 evaluators", 500, new DecisionOptions(Staged: true, Leases: 4), oneAtATime: false));
        rows.AddRange(SkewedEvaluations());
        rows.Add(Recurring("recurring, 500 clones, direct one at a time", Clones(500, new()), oneAtATime: true));
        rows.Add(Recurring("recurring, 500 clones, direct batched", Clones(500, new())));
        rows.Add(Recurring("recurring, 500 clones, staged 1 evaluator", Clones(500, new(Staged: true))));
        rows.Add(Recurring("recurring, 500 clones, staged 4 evaluators", Clones(500, new(Staged: true, Leases: 4))));
        rows.Add(Recurring("recurring, 100 clones + 1 expensive, staged 4", Skewed(new(Staged: true, Leases: 4)), rounds: 100));
        rows.Add(Recurring("recurring, 100 survivors, direct", DecisionWorkload.Survivors(100), rounds: 100));
        foreach (var zombies in (int[])[100, 500, 1000])
        {
            rows.Add(Reactive(zombies, 100));
        }

        Print(rows);

        var index = Lookup();
        foreach (var line in index)
        {
            Console.WriteLine(line);
        }

        var churn = Churn();
        Console.WriteLine(churn);
        var faults = Faults();
        Console.WriteLine(faults);
        var retention = Retention();
        foreach (var line in retention)
        {
            Console.WriteLine(line);
        }

        if (args is ["--out", var path])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { rows, index, churn, faults, retention }, new JsonSerializerOptions { WriteIndented = true }));
        }

        return 0;
    }

    private static void Print(List<Row> rows)
    {
        Console.WriteLine($"{"shape",-40}{"actors",7}{"evals",8}{"attempts",10}{"routes",8}{"ms",10}{"us/unit",10}{"bytes/unit",12}");
        foreach (var row in rows)
        {
            Console.WriteLine(
                $"{row.Shape,-40}{row.Actors,7}{row.Evaluations,8}{row.Attempts,10}{row.RouteQueries,8}{row.Milliseconds,10:F1}{row.MicrosecondsPerUnit,10:F1}{row.BytesPerUnit,12}");
        }
    }

    // The plan commitment and progression paths alone: first commits, then warmed direct and staged rounds.
    private static int Plans(string[] args)
    {
        _ = Cohort("warm", 20, new DecisionOptions(), oneAtATime: false);
        List<Row> rows =
        [
            Cohort("commit clones direct, batched", 500, new DecisionOptions(), oneAtATime: false),
            Cohort("commit clones staged, 4 evaluators", 500, new DecisionOptions(Staged: true, Leases: 4), oneAtATime: false),
            Recurring("recurring, 500 clones, direct batched", Clones(500, new())),
            Recurring("recurring, 500 clones, staged 4 evaluators", Clones(500, new(Staged: true, Leases: 4))),
        ];
        Print(rows);
        if (args is ["--out", var path])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { WriteIndented = true }));
        }

        return 0;
    }

    private static Row Evaluate(string shape, (DecisionWorld World, EntityId[] Actors) population, int rounds)
    {
        var (world, actors) = population;
        foreach (var actor in actors.Take(20))
        {
            world.Consider(actor);
        }

        long attempts = 0, expansions = 0, plans = 0, evaluations = 0;
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        for (var round = 0; round < rounds; round++)
        {
            foreach (var actor in actors)
            {
                var (_, result, actions) = world.Consider(actor);
                attempts += result.Counters.Attempts;
                expansions += result.Counters.Expansions;
                plans += actions.Length != 0 ? 1 : 0;
                evaluations++;
            }
        }

        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        return Make(shape, actors.Length, evaluations, attempts, expansions, -1, plans, clock, allocated, evaluations);
    }

    private static Row Cohort(string shape, int count, DecisionOptions options, bool oneAtATime)
    {
        var (world, actors) = DecisionWorkload.Clones(count, options);

        // Let everything that runs once run before the window.
        world.Run(0.2);
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        if (oneAtATime)
        {
            foreach (var actor in actors)
            {
                world.Ask(actor);
                Check(world.Run(0.000_001));
            }
        }
        else
        {
            foreach (var actor in actors)
            {
                world.Ask(actor);
            }
        }

        // Staged dispatches sixty-four each tenth of a second.
        Check(world.Run(1));
        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var c = world.Counters;
        return Make(
            shape, count, c.Evaluations, c.Attempts, c.Expansions, c.RouteQueries, c.Accepted + c.Deferred, clock, allocated, count);
    }

    // One actor with every place to choose from among a hundred that know one.
    private static IEnumerable<Row> SkewedEvaluations()
    {
        var (world, actors) = DecisionWorkload.Clones(100);
        var expensive = world.SpawnSurvivor(2500, 2500, hunger: 40);
        for (var i = 0; i < 7; i++)
        {
            var place = world.SpawnPlace(2000 + (i * 200), 2200);
            world.Put(place, "grain", 1);
            world.Report(expensive, place, "grain", 1);
        }

        var cheap = world.SpawnSurvivor(2500, 2600, hunger: 40);
        var larder = world.SpawnPlace(2600, 2600);
        world.Put(larder, "meal", 1);
        world.Report(cheap, larder, "meal", 1);
        yield return Evaluate("skewed: seven places, no solution", (world, [expensive]), 200);
        yield return Evaluate("skewed: one ready meal", (world, [cheap]), 200);
    }

    private static (DecisionWorld World, EntityId[] Actors) Clones(int count, DecisionOptions options) =>
        DecisionWorkload.Clones(count, options);

    // A cohort with one member whose every evaluation searches seven places and finds nothing.
    private static (DecisionWorld World, EntityId[] Actors) Skewed(DecisionOptions options)
    {
        var (world, actors) = DecisionWorkload.Clones(100, options);
        var expensive = world.SpawnSurvivor(2500, 2500, hunger: 40);
        for (var i = 0; i < 7; i++)
        {
            var place = world.SpawnPlace(2000 + (i * 200), 2200);
            world.Put(place, "grain", 1);
            world.Report(expensive, place, "grain", 1);
        }

        return (world, [expensive, .. actors]);
    }

    // The same actors are made hungry again and again, so that every round decides, commits, walks, takes, cooks
    // and eats. The first rounds are warm-up: storage reaches its size. Twenty simulated seconds each.
    private static Row Recurring(string shape, (DecisionWorld World, EntityId[] Actors) population, bool oneAtATime = false, int rounds = 20)
    {
        var (world, actors) = population;
        const int Warm = 20;
        long before = 0;
        var clock = new Stopwatch();
        var start = (Attempts: 0L, Evaluations: 0L, Expansions: 0L, Routes: 0L, Plans: 0L, Steps: 0L);

        // Defined once, so that driving the loop adds nothing to what is measured.
        var access = AccessSet.Union(world.Reconsider.RequestAccess, AccessSet.Of(Access.Write(world.Hunger.Store)));
        var one = Composed.Atomic<int>("bench.hungry.one", access, (context, i) =>
        {
            Hungry(context, world, actors[i]);
            return Decision.Commit;
        });
        var all = Composed.Atomic<int>("bench.hungry", access, (context, _) =>
        {
            foreach (var actor in actors)
            {
                Hungry(context, world, actor);
            }

            return Decision.Commit;
        });
        for (var round = 0; round < Warm + rounds; round++)
        {
            if (round == Warm)
            {
                var c0 = world.Counters;
                start = (c0.Attempts, c0.Evaluations, c0.Expansions, c0.RouteQueries, c0.Accepted + c0.Deferred, c0.StepsStarted);
                before = GC.GetTotalAllocatedBytes(precise: true);
                clock.Start();
            }

            if (oneAtATime)
            {
                for (var i = 0; i < actors.Length; i++)
                {
                    world.Clock.Execute(one, i);
                    Check(world.Run(0.000_001));
                }
            }
            else
            {
                world.Clock.Execute(all, 0);
            }

            Check(world.Run(20));
        }

        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var c = world.Counters;
        var steps = c.StepsStarted - start.Steps;
        return Make(
            $"{shape} ({steps} steps)", actors.Length, c.Evaluations - start.Evaluations, c.Attempts - start.Attempts,
            c.Expansions - start.Expansions, c.RouteQueries - start.Routes, c.Accepted + c.Deferred - start.Plans, clock,
            allocated, Math.Max(1, steps));

        static void Hungry(SimContext context, DecisionWorld world, EntityId actor)
        {
            var hunger = context.Write(world.Hunger.Store);
            hunger.Set(actor, hunger.Get(actor) with { Value = 60, Since = context.Now });
            world.Reconsider.Request(context, actor, ReconsiderReason.Idle, context.Now);
        }
    }

    // The prey steps back and forth, so that the horde keeps being redirected while it is measured.
    private static Row Reactive(int zombies, int periods)
    {
        var world = DecisionWorkload.Horde(zombies);
        var prey = world.Clock.Setup(context =>
        {
            var found = new List<EntityId>();
            foreach (var entry in context.Read(world.Deciders))
            {
                found.Add(entry);
            }

            return found.ToArray();
        });
        var step = Composed.Atomic<int>("bench.flee", AccessSet.Of(Access.Structure(world.Goods.Bodies), Access.Structure(world.Navigation.Members)), (context, offset) =>
        {
            var bodies = context.Write(world.Goods.Bodies);
            foreach (var id in prey)
            {
                var body = bodies.Get(id);
                bodies.Set(id, body with { Position = new WorldPosition(body.Position.X + offset, body.Position.Y, body.Position.Z) });
            }

            return Decision.Commit;
        });
        void Period(int period)
        {
            if (period % 5 == 0)
            {
                world.Clock.Execute(step, period % 10 == 0 ? 150 : -150);
            }

            Check(world.Run(0.2));
        }

        const int Warm = 300;
        for (var period = 0; period < Warm; period++)
        {
            Period(period);
        }

        var redirects = world.Counters.Redirects;
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        for (var period = Warm; period < Warm + periods; period++)
        {
            Period(period);
        }

        clock.Stop();
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        return Make(
            $"reactive horde, {periods} periods ({world.Counters.Redirects - redirects} redirects)",
            zombies, 0, 0, 0, 0, 0, clock, allocated, periods);
    }

    private static Row Make(
        string shape, int actors, long evaluations, long attempts, long expansions, long routes, long plans,
        Stopwatch clock, long allocated, long units) =>
        new(
            shape, actors, evaluations, attempts, expansions, routes, plans, clock.Elapsed.TotalMilliseconds,
            clock.Elapsed.TotalMicroseconds / units, allocated, allocated / units);

    private static List<string> Lookup()
    {
        var goods = new GoodsWorld(GoodsModules.Standard.Append(DecisionContent.Goods));
        var lines = new List<string>();
        foreach (var size in (int[])[32, 256, 1024])
        {
            var recipes = new DefinitionCatalog<DecisionRecipe>(Enumerable.Range(0, size).Select(i => new DecisionRecipe(
                $"r{i}", goods.Catalog.Ids.ElementAt(i % 4), 1, default, 0, default, 0, 0, SimulationDuration.FromSeconds(1))));
            var index = new DefinitionIndex<DecisionRecipe, DefinitionId<GoodsDefinition>>(recipes, r => r.Output);
            var wanted = goods.Catalog.Ids.ElementAt(1);
            var ids = recipes.Ids.ToArray();
            foreach (var id in ids)
            {
                _ = index[recipes[id].Output].Length;
            }

            const int Rounds = 200_000;
            long hits = 0;
            var clock = Stopwatch.StartNew();
            for (var i = 0; i < Rounds; i++)
            {
                foreach (var id in index[wanted])
                {
                    hits += id == default ? 0 : 1;
                }
            }

            var indexed = clock.Elapsed.TotalNanoseconds / Rounds;
            clock.Restart();
            for (var i = 0; i < Rounds; i++)
            {
                foreach (var id in ids)
                {
                    hits -= recipes[id].Output == wanted ? 1 : 0;
                }
            }

            var scanned = clock.Elapsed.TotalNanoseconds / Rounds;
            lines.Add($"definitions {size,5}: index {indexed,8:F0} ns, scan {scanned,8:F0} ns, difference {hits}");
        }

        return lines;
    }

    // Urgent asks arriving again and again while staged cohorts are in flight and plans are being carried out.
    private static string Churn()
    {
        var (world, actors) = DecisionWorkload.Clones(200, new DecisionOptions(Staged: true, Leases: 4));
        for (var i = 0; i < 20; i++)
        {
            for (var a = i; a < actors.Length; a += 3)
            {
                if (world.Clock.Setup(context => context.IsAlive(actors[a])))
                {
                    world.Ask(actors[a], ReconsiderReason.Urgent);
                }
            }

            Check(world.Run(0.05));
        }

        var statistics = world.Handoff;
        var c = world.Counters;
        return $"churn: evaluations {c.Evaluations}, accepted {c.Accepted}, deferred {c.Deferred}, refused {c.Refused}, " +
            $"obsolete {c.Obsolete}, batches {statistics.Batches}, taken {statistics.Taken}, discarded {statistics.Discarded}, leases {statistics.Leases}";
    }

    // One producer in seven throws the first time: how much is faulted, retried and finally served.
    private static string Faults()
    {
        var thrown = new HashSet<EntityId>();
        var gate = new Lock();
        var (world, actors) = DecisionWorkload.Clones(200, new DecisionOptions(Staged: true, Leases: 4)
        {
            Probe = (stage, actor) =>
            {
                lock (gate)
                {
                    if (stage == DecisionStage.Evaluate && actor.Index % 7 == 0 && thrown.Add(actor))
                    {
                        throw new InvalidOperationException("injected");
                    }
                }
            },
        });
        foreach (var actor in actors)
        {
            world.Ask(actor);
        }

        var faults = 0;
        var target = world.Clock.Now + SimulationDuration.FromSeconds(3);
        for (var result = world.Clock.AdvanceTo(target); result.Status != AdvanceStatus.Reached; result = world.Clock.AdvanceTo(target))
        {
            if (result.Status == AdvanceStatus.Faulted)
            {
                faults += world.Clock.Fault!.Work.Count;
                world.Clock.Acknowledge();
            }
        }

        var c = world.Counters;
        return $"faults: injected {thrown.Count}, faulted executions {faults}, dispatched {c.Dispatched}, taken {c.Taken}, " +
            $"retried {c.Retried}, plans {c.Accepted + c.Deferred} of {actors.Length}, lease refusals {c.LeaseRefusals}, " +
            $"evaluator high water {c.EvaluatorHighWater}, leases {world.Handoff.Leases}";
    }

    // The same cohort over and over: what is retained must stop growing.
    private static List<string> Retention()
    {
        var (world, actors) = DecisionWorkload.Clones(200, new DecisionOptions(Staged: true, Leases: 4));
        var drive = Composed.Atomic<int>(
            "bench.hungry",
            AccessSet.Union(world.Reconsider.RequestAccess, AccessSet.Of(Access.Write(world.Hunger.Store))),
            (context, _) =>
            {
                var hunger = context.Write(world.Hunger.Store);
                foreach (var actor in actors)
                {
                    if (context.IsAlive(actor))
                    {
                        hunger.Set(actor, hunger.Get(actor) with { Value = 60, Since = context.Now });
                        world.Reconsider.Request(context, actor, ReconsiderReason.Idle, context.Now);
                    }
                }

                return Decision.Commit;
            });
        var lines = new List<string> { Scratch() };
        for (var round = 1; round <= 30; round++)
        {
            world.Clock.Execute(drive, 0);
            Check(world.Run(20));
            if (round % 10 != 0)
            {
                continue;
            }

            var plans = world.Plans.Measure();
            var c = world.Counters;
            lines.Add(
                $"retention after {round,2} rounds: plan owners {plans.Owners}, elements {plans.Elements}, blocks {plans.Blocks} " +
                $"(high {plans.HighWaterBlocks}, retained {plans.RetainedBlocks}), bytes {plans.RetainedBytes}; handoff {world.Handoff}; " +
                $"facts {c.Facts}, duplicates {c.Duplicates}, overflows {c.Overflows}, routes {c.RouteQueries}, expansions {c.Expansions}, " +
                $"attempts {c.Attempts}, plans {c.Accepted + c.Deferred}, refused {c.Refused}, obsolete {c.Obsolete}, steps {c.StepsStarted}, " +
                $"notices {c.Notices}");
        }

        return lines;
    }

    // Evaluators are made at composition, one per lease, so eight more leases cost eight workspaces.
    private static string Scratch()
    {
        static long Compose(int leases)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(new DecisionWorld(new DecisionOptions(Leases: leases)));
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        _ = Compose(1);
        var each = (Compose(9) - Compose(1)) / 8;
        var (world, actors) = DecisionWorkload.Clones(100);
        int frontier = 0, branches = 0, expansions = 0, attempts = 0;
        foreach (var actor in actors)
        {
            var counters = world.Consider(actor).Result.Counters;
            frontier = Math.Max(frontier, counters.FrontierHighWater);
            branches = Math.Max(branches, counters.BranchHighWater);
            expansions = Math.Max(expansions, counters.Expansions);
            attempts = Math.Max(attempts, counters.Attempts);
        }

        return $"scratch: {each} bytes per evaluator; most per evaluation: frontier {frontier}, live branches {branches}, " +
            $"expansions {expansions}, attempts {attempts}";
    }

    private static void Check(AdvanceResult result)
    {
        if (result.Status != AdvanceStatus.Reached)
        {
            throw new InvalidOperationException($"advancement {result}");
        }
    }
}
