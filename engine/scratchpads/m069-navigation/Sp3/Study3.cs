using System.Text.Json;
using Engine.Navigation;
using Engine.Navigation.Tests;
using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Case = M069.Scratchpad.Sp2.Case;
using Locomotion = M069.Scratchpad.Sp2.Locomotion;
using Policy = M069.Scratchpad.Sp2.Policy;

/// <summary>
/// The SP3 study. The development pass (tune) runs only development fixtures and seeds; the full pass adds the
/// held-out layouts and seeds, reported in sets of their own.
/// </summary>
internal sealed class Study3(string output, string sha, bool tune)
{
    private const string Baseline = "db245dd57534d5a445924e9c1bcb998a1bce63db";

    private readonly List<string> _lines = [];
    private readonly List<string> _traces = [];
    private readonly List<string> _violations = [];
    private long _pairs;
    private long _passive;
    private long _overlaps;
    private long _jumps;
    private long _ambiguous;
    private int _runs;

    public void Run()
    {
        Directory.CreateDirectory(output);
        Focused();
        Masks();
        Mixed();
        Cadence();
        Budget();
        if (!tune)
        {
            Held();
        }

        File.WriteAllLines(Path.Combine(output, "summaries.jsonl"), _lines);
        File.WriteAllLines(Path.Combine(output, "traces.jsonl"), _traces);
        Viewer.Write(Path.Combine(output, "replay.html"), _traces, "M069-SP3 local navigation replays");
        File.WriteAllText(Path.Combine(output, "oracle.json"), JsonSerializer.Serialize(
            new
            {
                runs = _runs, circlePairTicks = _pairs, passivePairTicks = _passive, zeroDurationInstants = _jumps,
                permittedOverlapPairTicks = _overlaps, ambiguousPairTicks = _ambiguous, violations = _violations,
            }, Study.Json));
        Console.WriteLine($"{_runs} runs, {_traces.Count} traces, {_violations.Count} violation repros, {_ambiguous} ambiguous, {_pairs} pair ticks");
    }

    private void Focused()
    {
        string[] traced =
        [
            "opposing", "u-trap", "u-irregular", "cluster", "wall-corner", "stop-and-go", "fork", "stream", "transverse",
            "group-crossing", "door-180-two-way", "door-90-one-way",
        ];
        foreach (var scenario in Cases3.Focused)
        {
            foreach (var policy in Policies.Main)
            {
                Execute("focused", scenario, _ => policy, policy.Name, trace: traced.Contains(scenario.Name));
            }

            foreach (var policy in Policies.Variants)
            {
                Execute("variants", scenario, _ => policy, policy.Name);
            }
        }

        foreach (var scenario in new[]
                 { Cases.Opposing, Cases.CrossingUnsafe, Cases.Door(90, true), Cases.Door(180, true), Cases.GroupCrossing, Cases3.Transverse })
        {
            foreach (var policy in Policies.Main)
            {
                Execute("reversed", scenario, _ => policy, policy.Name, reverse: true);
            }
        }
    }

    private void Masks()
    {
        foreach (var scenario in new[]
                 { Cases.Opposing, Cases.Blocker("standing", ActorKind.Standing, null), Cases.Door(180, true), Cases3.Transverse })
        {
            foreach (var basis in new[] { Policy.C, Policies.P, Policies.D, Policies.W, Policies.F })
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
    }

    /// <summary>One capable actor in <paramref name="every"/>, the rest of the other policy.</summary>
    private static Policy[] Minority(Policy capable, Policy rest, int every) =>
        [capable, .. Enumerable.Repeat(rest, every - 1)];

    private static readonly (string Name, Policy[] Cycle)[] Populations =
    [
        ("A", [Policy.A]), ("C", [Policy.C]), ("H-C+L2", [Policy.HCL2]), ("P", [Policies.P]), ("D", [Policies.D]),
        ("D-resp", [Policies.DStationary]), ("W", [Policies.W]), ("F", [Policies.F]), ("P+I300", [Policies.PI]),
        ("P-snapshot", [Policies.PSnapshot]), ("P-h1.2", [Policies.PLong]),
        ("H-P+L2+", [Policies.HP]),
        ("A/P 50/50", [Policy.A, Policies.P]), ("A/D 50/50", [Policy.A, Policies.D]), ("A/D-resp 50/50", [Policy.A, Policies.DStationary]),
        ("P 10% of A", Minority(Policies.P, Policy.A, 10)), ("D 10% of A", Minority(Policies.D, Policy.A, 10)),
        ("D-resp 10% of A", Minority(Policies.DStationary, Policy.A, 10)),
        ("A/C/F", [Policy.A, Policy.C, Policies.F]),
        ("A/C/P/D/W/F/H-C+L2/H-P+L2+", [Policy.A, Policy.C, Policies.P, Policies.D, Policies.W, Policies.F, Policy.HCL2, Policies.HP]),
    ];

    private void Mixed()
    {
        foreach (var seed in new[] { 47, 48, 49 })
        {
            Population("mixed", seed, trace: seed == 47);
        }
    }

    private void Population(string set, int seed, bool trace)
    {
        foreach (var (name, cycle) in Populations)
        {
            var scenario = Study.Streams(seed);
            var order = Enumerable.Range(0, scenario.Actors.Length).ToArray();
            new Random(seed * 31).Shuffle(order);
            Policy Pick(int i) => cycle[order[i] % cycle.Length];
            Execute(set, scenario, Pick, name, trace: trace && name is "A" or "P" or "D 10% of A" or "A/C/P/D/W/F/H-C+L2/H-P+L2+");
            Execute($"{set}-reversed", scenario, Pick, name, reverse: true);
        }
    }

    private void Held()
    {
        foreach (var scenario in HeldOut.Focused)
        {
            foreach (var policy in (Policy[])[.. Policies.Main, Policy.B1, Policies.DStationary, Policies.HCI])
            {
                Execute("held-out", scenario, _ => policy, policy.Name, trace: policy.Name is "C" or "P" or "D" or "W" or "L2+" or "H-C+L2");
                Execute("held-out-reversed", scenario, _ => policy, policy.Name, reverse: true);
            }
        }

        foreach (var seed in HeldOut.Seeds)
        {
            Population("held-out-streams", seed, trace: false);
        }
    }

    private void Cadence()
    {
        foreach (var scenario in new[] { Cases.Opposing, Cases.Door(180, true), Cases.Trap, Cases.Overtaking, Cases.Following(60) })
        {
            foreach (var policy in (Policy[])
                     [Policy.A, Policy.C, Policies.CI, Policies.P, Policies.PI, Policies.D, Policies.W, Policies.F, Policies.Search])
            {
                foreach (var hz in new[] { 10, 20, 30 })
                {
                    Execute("cadence", scenario, _ => policy, policy.Name, hz: hz);
                }
            }
        }

        foreach (var scenario in new[] { Cases.Opposing, Cases.Following(60), Cases.GroupCrossing })
        {
            foreach (var policy in new[] { Policies.CI100, Policies.CI600, Policies.PI100, Policies.PI600 })
            {
                foreach (var hz in new[] { 10, 20, 30 })
                {
                    Execute("cadence", scenario, _ => policy, policy.Name, hz: hz);
                }
            }
        }
    }

    /// <summary>The shared allowance against no limit, on runs small enough to have none.</summary>
    private void Budget()
    {
        foreach (var scenario in new[] { Cases.Trap, Cases.Cluster, Cases.GroupCrossing, Cases.Door(90, true), Study.Streams(47) })
        {
            foreach (var (attempts, expansions) in new[] { (0, 0), (1, 0), (4, 0), (0, 3000), (4, 3000) })
            {
                Execute("budget", scenario, _ => Policies.Search, $"L2+ attempts={attempts} expansions={expansions}", allowance: (attempts, expansions));
            }

            foreach (var window in new double[] { 400, 800 })
            {
                var policy = Policies.Search with { Window = window };
                Execute("window", scenario, _ => policy, $"L2+ window={window}");
                var old = Policy.L2 with { Window = window };
                Execute("window", scenario, _ => old, $"L2 window={window}");
            }
        }
    }

    private void Execute(
        string set, Case scenario, Func<int, Policy> assigned, string config, bool trace = false, bool reverse = false, int hz = 10,
        (int Attempts, int Expansions) allowance = default)
    {
        Policy Pick(int i) => scenario.Actors[i].Fixed ? Policy.A : assigned(i);
        var oracle = new Oracle3();
        var locomotion = new Locomotion
        {
            Tracing = trace, AttemptsPerUpdate = allowance.Attempts, ExpansionsPerUpdate = allowance.Expansions,
        };
        var structural = new double[scenario.Actors.Length];
        var indices = new Dictionary<Engine.Simulation.EntityId, int>();
        MovementService movement = null!;
        var run = Harness.Run(scenario, hz, reverse, session =>
        {
            movement = session.World.Movement;
            for (var i = 0; i < session.Ids.Length; i++)
            {
                indices.Add(session.Ids[i], i);
                locomotion.Assign(session.Ids[i], i, Pick(i));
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
                        s.Path.Count == 0 ? null : [.. s.Path.Skip(s.Next).SelectMany(p => new[] { (int)p.X, (int)p.Z })])
                    {
                        Guide = s.Guide,
                        Leader = s.LeaderShown,
                        Intent = s.Intent,
                    };
                };
            }
        });

        var routePlans = movement.RoutePlans;
        _runs++;
        _pairs += oracle.Pairs;
        _passive += oracle.PassivePairs;
        _overlaps += oracle.PermittedOverlaps;
        _jumps += oracle.Jumps;
        _ambiguous += oracle.Ambiguous;
        _violations.AddRange(oracle.Repro.Select(r => $"[{set}/{config}] {r}"));
        var actors = Measure.Actors(run, i => Pick(i).Name, oracle.Lengths, structural);
        var counted = actors.Where(a => !scenario.Actors[a.Actor].Fixed).ToList();
        var byPolicy = counted.GroupBy(a => a.Policy).ToDictionary(g => g.Key, g => Measure.Summary([.. g]));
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
            total = counted.Count == 0 ? null : Measure.Summary(counted),
            byPolicy,
            cohorts,
            work,
            routePlans,
            mostSearchesInAnUpdate = locomotion.MostAttempts,
            mostExpansionsInAnUpdate = locomotion.MostExpansions,
            oracle = new { oracle.Pairs, oracle.PassivePairs, oracle.Violations, oracle.Deepest, oracle.PermittedOverlaps, oracle.Jumps, oracle.Ambiguous },
            actors,
        }, Study.Json));
        if (trace)
        {
            _traces.Add(JsonSerializer.Serialize(Traced(header, run, Pick), Study.Json));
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
            times = Enumerable.Range(0, run.Frames.Count).Select(k => k * run.IntervalMs / 1000.0),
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

            // Per actor: x, z, status, wanted velocity, accepted velocity, note, local way, structural target and
            // look ahead, leader, held intention, context.
            frames = run.Frames.Select((frame, k) => frame.Select((p, i) =>
            {
                var e = run.Extras[k][i];
                var previous = k == 0 ? p : run.Frames[k - 1][i];
                return new object[]
                {
                    p.X, p.Z, p.Status.ToString()[..2] + (p.Reason == MovementReason.None ? "" : ":" + p.Reason),
                    (int)(e?.WantX ?? 0), (int)(e?.WantZ ?? 0),
                    (int)Math.Round((p.X - previous.X) / run.Dt), (int)Math.Round((p.Z - previous.Z) / run.Dt),
                    e?.Note ?? "", e?.Local ?? [], e?.Guide ?? [], e?.Leader ?? -1, e?.Intent ?? "", p.Context,
                };
            })),
        };
    }
}
