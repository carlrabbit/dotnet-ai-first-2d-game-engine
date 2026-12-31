using System.Text.Json;
using Engine.Navigation;
using Engine.Navigation.Tests;

namespace M069.Scratchpad.Sp2;

/// <summary>The behavioural study: every run's summary as a JSON line, selected runs as traces.</summary>
internal sealed class Study(string output, string sha)
{
    private const string Baseline = "db245dd57534d5a445924e9c1bcb998a1bce63db";

    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, IncludeFields = true };

    private readonly List<string> _lines = [];
    private readonly List<object> _traces = [];
    private readonly List<string> _violations = [];
    private long _pairs;
    private long _overlaps;
    private int _runs;

    public void Run()
    {
        Directory.CreateDirectory(output);
        Focused();
        Masks();
        Mixed();
        Cadence();
        Sensitivity();
        File.WriteAllLines(Path.Combine(output, "summaries.jsonl"), _lines);
        File.WriteAllLines(Path.Combine(output, "traces.jsonl"), _traces.Select(t => JsonSerializer.Serialize(t, Json)));
        Viewer.Write(Path.Combine(output, "replay.html"), _traces);
        File.WriteAllText(Path.Combine(output, "oracle.json"), JsonSerializer.Serialize(
            new { runs = _runs, pairChecks = _pairs, permittedOverlapIntervals = _overlaps, violations = _violations }, Json));
        Console.WriteLine($"{_runs} runs, {_traces.Count} traces, {_violations.Count} oracle violation repros, {_pairs} pair ticks");
    }

    private void Focused()
    {
        string[] traced =
        [
            "follow-60", "opposing", "blocker-permanent", "moving-obstruction", "door-90-two-way", "door-180-two-way", "u-trap",
            "cluster", "group-crossing", "overtaking", "wall-corner",
        ];
        foreach (var scenario in Cases.Focused)
        {
            foreach (var policy in Policy.Main)
            {
                Execute("focused", scenario, _ => policy, policy.Name, trace: traced.Contains(scenario.Name));
            }

            foreach (var policy in Policy.Variants)
            {
                Execute("variants", scenario, _ => policy, policy.Name);
            }
        }

        foreach (var scenario in new[] { Cases.Opposing, Cases.CrossingUnsafe, Cases.Door(90, true), Cases.Door(180, true), Cases.GroupCrossing })
        {
            foreach (var policy in Policy.Main)
            {
                Execute("reversed", scenario, _ => policy, policy.Name, reverse: true);
            }
        }
    }

    /// <summary>Hard collision and soft avoidance independently, and the two directed combinations.</summary>
    private void Masks()
    {
        foreach (var scenario in new[] { Cases.Opposing, Cases.Blocker("standing", ActorKind.Standing, null), Cases.Door(180, true) })
        {
            foreach (var basis in new[] { Policy.A, Policy.B2All, Policy.C, Policy.HB1L1 })
            {
                foreach (var hard in new[] { true, false })
                {
                    foreach (var soft in new[] { true, false })
                    {
                        var changed = scenario with { Actors = [.. scenario.Actors.Select(a => a with { Hard = hard })] };
                        var policy = basis with { Soft = soft };
                        Execute("masks", changed, _ => policy, $"{basis.Name} hard={hard} soft={soft}");
                    }
                }
            }
        }

        foreach (var basis in new[] { Policy.B2All, Policy.C })
        {
            // Only the first of the pair names the other, physically; either name keeps them apart.
            var directed = Cases.Opposing with { Actors = [Cases.Opposing.Actors[0], Cases.Opposing.Actors[1] with { Hard = false }] };
            Execute("masks", directed, _ => basis, $"{basis.Name} directed-hard");

            // Only the first avoids the other, softly.
            Execute("masks", Cases.Opposing, _ => basis, $"{basis.Name} directed-soft", ignores: (self, _) => self == 1);
            var ghost = Cases.Opposing with { Actors = [.. Cases.Opposing.Actors.Select(a => a with { Hard = false })] };
            Execute("masks", ghost, _ => basis, $"{basis.Name} directed-soft no-hard", ignores: (self, _) => self == 1);
        }
    }

    public static readonly (string Name, Policy[] Cycle)[] Populations =
    [
        ("A", [Policy.A]), ("B1", [Policy.B1]), ("B2", [Policy.B2All]), ("C", [Policy.C]), ("H-B1+L1", [Policy.HB1L1]),
        ("A/B1 50/50", [Policy.A, Policy.B1]), ("A/C 50/50", [Policy.A, Policy.C]),
        ("C 10% of A", [Policy.C, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A]),
        ("H 10% of A", [Policy.HB1L1, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A, Policy.A]),
        ("A/B2/C/L2/H mix", [Policy.A, Policy.B2All, Policy.C, Policy.L2, Policy.HB1L1]),
    ];

    /// <summary>Two opposing streams of different speeds and radii among a few standing actors.</summary>
    public static Case Streams(int seed)
    {
        var random = new Random(seed);
        var actors = new List<Spec>();
        double[] speeds = [120, 200, 260];
        int[] radii = [25, 30, 40];
        for (var row = 0; row < 8; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                foreach (var east in new[] { true, false })
                {
                    var x = (east ? 200 + (column * 140) : 2200 - (column * 140)) + random.Next(-20, 21);
                    var z = 215 + (row * 110) + random.Next(-10, 11);
                    actors.Add(new Spec(x, z, x + (east ? 1600 : -1600), z)
                    {
                        Speed = speeds[random.Next(3)],
                        Radius = radii[random.Next(3)],
                        Cohort = east ? "east" : "west",
                    });
                }
            }
        }

        foreach (var (x, z) in new[] { (1100, 330), (1200, 700), (1300, 500) })
        {
            actors.Add(new Spec(x, z, x, z) { Kind = ActorKind.Standing });
        }

        return new Case($"streams-{seed}", 2400, 1200, 40, [.. actors]);
    }

    private void Mixed()
    {
        foreach (var seed in new[] { 47, 48, 49 })
        {
            foreach (var (name, cycle) in Populations)
            {
                // Assignment is by a seeded shuffle, so that a minority is not a row or a side.
                var scenario = Streams(seed);
                var order = Enumerable.Range(0, scenario.Actors.Length).ToArray();
                new Random(seed * 31).Shuffle(order);
                Policy Pick(int i) => cycle[order[i] % cycle.Length];
                Execute("mixed", scenario, Pick, name, trace: seed == 47 && name is "A" or "C 10% of A" or "A/B2/C/L2/H mix" or "H-B1+L1");
                Execute("mixed-reversed", scenario, Pick, name, reverse: true);
            }
        }

        foreach (var (name, cycle) in Populations)
        {
            Execute("mixed-door", Cases.Door(180, true), i => cycle[i % cycle.Length], name);
            Execute("mixed-group", Cases.GroupCrossing, i => cycle[i % cycle.Length], name);
        }
    }

    private void Cadence()
    {
        foreach (var scenario in new[] { Cases.Opposing, Cases.Door(180, true), Cases.Trap, Cases.Overtaking, Cases.Following(60) })
        {
            foreach (var policy in new[] { Policy.A, Policy.B1, Policy.B2All, Policy.C, Policy.HB1L1, Policy.L2 })
            {
                foreach (var hz in new[] { 5, 20, 30 })
                {
                    Execute("cadence", scenario, _ => policy, policy.Name, hz: hz);
                }
            }
        }
    }

    private void Sensitivity()
    {
        foreach (var scenario in new[] { Cases.Trap, Cases.Cluster, Cases.Door(90, true), Cases.Blocker("permanent", ActorKind.Holder, null) })
        {
            foreach (var cell in new double[] { 15, 20, 30 })
            {
                foreach (var window in new double[] { 400, 600, 800 })
                {
                    var policy = Policy.L2 with { Cell = cell, Window = window, Budget = 6000 };
                    Execute("grid", scenario, _ => policy, $"L2 cell={cell} window={window}");
                }
            }

            foreach (var budget in new[] { 300, 1500 })
            {
                var policy = Policy.L2 with { Budget = budget };
                Execute("grid", scenario, _ => policy, $"L2 budget={budget}");
            }

            foreach (var delay in new[] { 0.3, 1.0 })
            {
                var policy = Policy.HB1L1 with { Delay = delay };
                Execute("delay", scenario, _ => policy, $"H-B1+L1 delay={delay}");
            }
        }
    }

    private void Execute(
        string set, Case scenario, Func<int, Policy> pick, string config, bool trace = false, bool reverse = false, int hz = 10,
        Func<int, int, bool>? ignores = null)
    {
        var oracle = new Oracle();
        var locomotion = new Locomotion { Ignores = ignores, Tracing = trace };
        var structural = new double[scenario.Actors.Length];
        var indices = new Dictionary<Engine.Simulation.EntityId, int>();
        MovementService movement = null!;
        var run = Harness.Run(scenario, hz, reverse, session =>
        {
            movement = session.World.Movement;
            for (var i = 0; i < session.Ids.Length; i++)
            {
                indices.Add(session.Ids[i], i);
                locomotion.Assign(session.Ids[i], i, pick(i));
                var a = scenario.Actors[i];
                structural[i] = Math.Sqrt(Math.Pow(a.GoalX - a.X, 2) + Math.Pow(a.GoalZ - a.Z, 2));
                if (scenario.Walls.Length > 0 && a.Kind == ActorKind.Mover)
                {
                    var from = session.World.At(a.X, a.Z);
                    var (status, query) = session.World.Find(from, session.World.At(a.GoalX, a.GoalZ));
                    if (status == RouteStatus.Success)
                    {
                        structural[i] = NavWorld.Length(from, query.Waypoints);
                    }
                }
            }

            session.World.Movement.Locomotion = locomotion;
            session.World.Movement.PathObserver = (actor, points, seconds, refused) => oracle.Path(indices[actor], points, seconds, refused);
            session.After = oracle.Check;
            if (trace)
            {
                session.Probe = i =>
                {
                    var s = locomotion[session.Ids[i]];
                    return new FrameExtra(
                        Math.Round(s.WantX), Math.Round(s.WantZ), s.Note,
                        s.Path.Count == 0 ? null : [.. s.Path.Skip(s.Next).SelectMany(p => new[] { (int)p.X, (int)p.Z })]);
                };
            }
        });

        var routePlans = movement.RoutePlans;
        _runs++;
        _pairs += oracle.Pairs;
        _overlaps += oracle.PermittedOverlaps;
        _violations.AddRange(oracle.Repro.Select(r => $"[{set}/{config}] {r}"));
        var actors = Measure.Actors(run, i => pick(i).Name, oracle.Lengths, structural);
        var byPolicy = actors.GroupBy(a => a.Policy).ToDictionary(g => g.Key, g => Measure.Summary([.. g]));
        var cohorts = actors.Where(a => a.Cohort != "").GroupBy(a => a.Cohort).ToDictionary(g => g.Key, g => Measure.Summary([.. g]));
        var work = locomotion.States.GroupBy(s => s.Policy.Name).ToDictionary(g => g.Key, g =>
        {
            var total = new Work();
            foreach (var s in g)
            {
                total.Add(s.Work);
            }

            return total;
        });
        var header = new
        {
            type = "run",
            set,
            name = scenario.Name,
            config,
            hz,
            intervalMs = run.IntervalMs,
            reversed = reverse,
            seconds = scenario.Seconds,
            baselineRevision = Baseline,
            sourceRevision = sha,
            timestamp = DateTimeOffset.UtcNow,
            engine = "real MovementService",
        };
        _lines.Add(JsonSerializer.Serialize(new
        {
            header,
            total = actors.Count == 0 ? null : Measure.Summary(actors),
            byPolicy,
            cohorts,
            work,
            routePlans,
            oracle = new { oracle.Pairs, oracle.Violations, oracle.Deepest, oracle.PermittedOverlaps },
            actors,
        }, Json));
        if (trace)
        {
            _traces.Add(Traced(header, run, pick));
        }
    }

    private static object Traced(object header, RunResult run, Func<int, Policy> pick)
    {
        var scenario = run.Case;
        return new
        {
            header,
            width = scenario.Width,
            height = scenario.Height,
            walls = scenario.Walls.Select(w => new[] { w.X0, w.Z0, w.X1, w.Z1 }),
            dt = run.Dt,
            actors = scenario.Actors.Select((a, i) => new
            {
                id = i,
                kind = a.Kind.ToString(),
                policy = a.Kind == ActorKind.Mover ? pick(i).Name : a.Kind.ToString(),
                settings = a.Kind == ActorKind.Mover ? pick(i) : null,
                radius = a.Radius,
                context = a.Context,
                hard = a.Hard,
                soft = pick(i).Soft,
                goal = new[] { a.GoalX, a.GoalZ },
                cohort = a.Cohort,
            }),

            // Per actor: x, z, status, wanted velocity, accepted velocity.
            frames = run.Frames.Select((frame, k) => frame.Select((p, i) =>
            {
                var e = run.Extras[k][i];
                var previous = k == 0 ? p : run.Frames[k - 1][i];
                return new object[]
                {
                    p.X, p.Z, p.Status.ToString()[..2] + (p.Reason == MovementReason.None ? "" : ":" + p.Reason),
                    (int)(e?.WantX ?? 0), (int)(e?.WantZ ?? 0),
                    (int)Math.Round((p.X - previous.X) / run.Dt), (int)Math.Round((p.Z - previous.Z) / run.Dt),
                    e?.Note ?? "", e?.Local ?? [],
                };
            })),
        };
    }
}
