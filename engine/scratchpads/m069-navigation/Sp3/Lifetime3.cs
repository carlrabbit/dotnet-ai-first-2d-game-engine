using System.Text.Json;
using Engine.Gameplay;
using Engine.Navigation;
using Engine.Simulation;
using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Case = M069.Scratchpad.Sp2.Case;
using Locomotion = M069.Scratchpad.Sp2.Locomotion;
using Policy = M069.Scratchpad.Sp2.Policy;

/// <summary>Lifetime of SP3 maneuver memory through the real boundary.</summary>
internal static class Lifetime3
{
    /// <summary>The fixture in which a policy holds something, and the walker that holds it.</summary>
    private static readonly (Policy Policy, Case Case, int Actor, Func<ActorState, bool> Holding)[] Holders =
    [
        (Policies.W, Cases.Trap, 0, s => s.Tracing),
        (Policies.Search, Cases.Trap, 0, s => s.Path.Count > 0),
        (Policies.HP, Cases.Trap, 0, s => s.Path.Count > 0),
        (Policies.PI600, Cases.Opposing, 0, s => s.Side != 0),
        (Policies.CI600, Cases.Opposing, 0, s => s.Side != 0),
        (Policies.F, Cases3.Stream, 2, s => s.Leading),
    ];

    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var lines = new List<string>();
        var failed = 0;

        foreach (var (policy, scenario, actor, holding) in Holders)
        {
            foreach (var action in new[] { "switch", "cancel", "replace", "retire" })
            {
                var locomotion = new Locomotion();
                MovementReceipt before = default;
                var tick = -1;
                (int X, int Z) stopped = default;
                var run = Harness.Run(scenario, setup: s =>
                {
                    Attach(s, locomotion, policy);
                    s.Before = x =>
                    {
                        // The first tick at which the walker is holding the memory.
                        if (tick >= 0 || !holding(locomotion[x.Ids[actor]]))
                        {
                            return;
                        }

                        tick = x.Tick;
                        before = x.Receipts[actor];
                        stopped = x.World.Position(x.Ids[actor]);
                        switch (action)
                        {
                            case "switch":
                                locomotion.Assign(x.Ids[actor], actor, Policy.A);
                                var state = locomotion[x.Ids[actor]];
                                Check($"{policy.Name}: a switch drops what was held", !holding(state) && state.Path.Count == 0 && state.Side == 0 && !state.Tracing && !state.Leading);
                                Check($"{policy.Name}: a switch keeps the receipt", x.World.Current(x.Ids[actor]) == before);
                                break;
                            case "cancel":
                                x.World.Clock.Execute(x.World.Movement.Cancel, before);
                                break;
                            case "replace":
                                x.World.Clock.Execute(x.World.Movement.Destination, new MoveDestination(before, x.World.At(200, 200)));
                                x.Receipts[actor] = x.World.Current(x.Ids[actor]);
                                break;
                            default:
                                var id = x.Ids[actor];
                                x.World.Edit(c =>
                                {
                                    c.DestroyEntity(id);
                                    return true;
                                });
                                x.Removed[actor] = true;
                                break;
                        }
                    };
                });
                Check($"{policy.Name}: the memory was held before {action}", tick >= 0);
                var end = run.Frames[^1][actor];
                switch (action)
                {
                    case "cancel":
                        Check($"{policy.Name}: cancellation stops the actor", end.Status == MovementStatus.Cancelled && (end.X, end.Z) == stopped);
                        break;
                    case "replace":
                        // Arrival is behaviour; that nothing stale steers it afterwards is what is checked.
                        lines.Add(JsonSerializer.Serialize(new { observation = $"{policy.Name} after replacement", status = end.Status.ToString(), end.X, end.Z }));
                        break;
                    case "retire":
                        Check($"{policy.Name}: retirement is clean", !end.Present);
                        break;
                }
            }

            // A composed operation that runs a movement batch and is then refused.
            {
                var locomotion = new Locomotion();
                var done = false;
                Harness.Run(scenario, setup: s =>
                {
                    Attach(s, locomotion, policy);
                    var movement = s.World.Movement;
                    var doomed = Operation.Define<int, CommitResult>("sp3.doomed", movement.Step.Access, (context, value) =>
                        context.Atomic((movement, value), static (scope, st) =>
                        {
                            st.movement.Step.Invoke(scope, default);
                            return Decision.Reject("sp3.doomed");
                        }));
                    s.Before = x =>
                    {
                        var state = locomotion[x.Ids[actor]];
                        if (done || !holding(state))
                        {
                            return;
                        }

                        done = true;
                        x.World.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(50));
                        var accepted = (state.X, state.Z, state.HeadX, state.HeadZ, state.Vx, state.Vz, state.Stuck, state.Travelled);
                        var decided = Memory(state);
                        var pose = x.World.Position(x.Ids[actor]);
                        var mover = x.World.Mover(x.Ids[actor]);
                        var result = x.World.Clock.Execute(doomed, 0);
                        Check($"{policy.Name}: the composed operation is rejected", result.Reason == "sp3.doomed");
                        Check($"{policy.Name}: rejection leaves pose and mover", x.World.Position(x.Ids[actor]) == pose && x.World.Mover(x.Ids[actor]) == mover);
                        Check(
                            $"{policy.Name}: rejection leaves accepted progress",
                            (state.X, state.Z, state.HeadX, state.HeadZ, state.Vx, state.Vz, state.Stuck, state.Travelled) == accepted);
                        lines.Add(JsonSerializer.Serialize(new
                        {
                            observation = $"{policy.Name} decision memory across a rejected batch",
                            before = decided,
                            after = Memory(state),
                            changed = decided != Memory(state),
                        }));
                    };
                });
                Check($"{policy.Name}: the rollback fixture ran", done);
            }

            // A connection on the way, past a standing actor.
            {
                var locomotion = new Locomotion();
                var stairs = Cases.Stairs with
                {
                    Actors = [Cases.Stairs.Actors[0], new Spec(420, 500, 420, 500) { Kind = ActorKind.Standing }],
                };
                var run = Harness.Run(stairs, setup: s => Attach(s, locomotion, policy));
                var end = run.Frames[^1][0];
                if (policy == Policies.F)
                {
                    // F has no way round a standing actor by design.
                    lines.Add(JsonSerializer.Serialize(new { observation = "F past a standing actor to a connection", status = end.Status.ToString(), end.Context }));
                }
                else
                {
                    Check($"{policy.Name}: passes a standing actor and then the connection", end.Status == MovementStatus.Arrived && end.Context == 1);
                }
            }
        }

        File.WriteAllLines(Path.Combine(output, "lifetime.jsonl"), lines);
        Console.WriteLine($"sp3 lifetime: {lines.Count(l => l.Contains("\"check\""))} checks, {failed} failed");
        return failed == 0 ? 0 : 1;

        void Check(string name, bool passed)
        {
            lines.Add(JsonSerializer.Serialize(new { check = name, passed }));
            if (!passed)
            {
                failed++;
                Console.WriteLine($"FAIL {name}");
            }
        }
    }

    /// <summary>What a decision may write, as text.</summary>
    private static string Memory(ActorState s) =>
        $"side={s.Side} until={s.HeldUntil:0.###} trace={s.Tracing} turn={s.Turn} heading={s.TraceX:0.##},{s.TraceZ:0.##} " +
        $"leading={s.Leading} path={s.Path.Count} next={s.Next} tried={s.Tries} searches={s.Work.Searches}";

    private static void Attach(Session s, Locomotion locomotion, Policy walker)
    {
        for (var i = 0; i < s.Ids.Length; i++)
        {
            locomotion.Assign(s.Ids[i], i, s.Case.Actors[i].Fixed ? Policy.A : walker);
        }

        s.World.Movement.Locomotion = locomotion;
    }
}
