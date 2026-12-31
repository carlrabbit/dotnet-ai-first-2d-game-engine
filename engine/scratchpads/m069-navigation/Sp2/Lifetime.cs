using System.Text.Json;
using Engine.Gameplay;
using Engine.Navigation;
using Engine.Simulation;

namespace M069.Scratchpad.Sp2;

/// <summary>Disposable checks of the seam through the real boundary: switching, lifetime, rollback and authority.</summary>
internal static class Lifetime
{
    /// <summary>Asks for a point regardless of anybody or any wall: movement alone has to refuse it.</summary>
    private sealed class Rogue(double x, double z) : ILocomotion
    {
        public LocomotionDecision Decide(in LocomotionView view) => LocomotionDecision.Toward(x, z);

        public void Published(EntityId actor, long request, int px, int pz, bool refused)
        {
        }
    }

    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var lines = new List<string>();
        var failed = 0;

        // Switching while blocked keeps the request.
        {
            MovementReceipt before = default;
            var locomotion = new Locomotion();
            var run = Harness.Run(Cases.Blocker("permanent", ActorKind.Holder, null), setup: s =>
            {
                Attach(s, locomotion, Policy.A);
                s.Before = x =>
                {
                    if (x.Tick == 30)
                    {
                        before = x.Receipts[0];
                        locomotion.Assign(x.Ids[0], 0, Policy.L1);
                    }
                };
                s.After = (x, _) =>
                {
                    if (x.Tick == 31)
                    {
                        Check("switch keeps the receipt", x.World.Current(x.Ids[0]) == before && before.Token != 0);
                    }
                };
            });
            Check("blocked before the switch", run.Frames[30][0].Status == MovementStatus.Blocked);
            Check("arrives after switching A to L1", run.Frames[^1][0].Status == MovementStatus.Arrived);
        }

        // Switching away from a detour and back drops the remembered path.
        {
            var locomotion = new Locomotion();
            MovementReceipt before = default;
            var held = 0;
            var dropped = false;
            var run = Harness.Run(Cases.Trap, setup: s =>
            {
                Attach(s, locomotion, Policy.L2);
                s.Before = x =>
                {
                    if (x.Tick == 30)
                    {
                        before = x.Receipts[0];
                        held = locomotion[x.Ids[0]].Path.Count;
                        locomotion.Assign(x.Ids[0], 0, Policy.A);
                        dropped = locomotion[x.Ids[0]].Path.Count == 0;
                    }

                    if (x.Tick == 40)
                    {
                        locomotion.Assign(x.Ids[0], 0, Policy.L2);
                    }
                };
                s.After = (x, _) =>
                {
                    if (x.Tick == 41)
                    {
                        Check("switch during a detour keeps the receipt", x.World.Current(x.Ids[0]) == before);
                    }
                };
            });
            Check("a detour was held at the switch", held > 0);
            Check("switch drops the held detour", dropped);

            // Arrival is an observation, not a requirement: the remembered path was history that a search from the pose
            // part way round need not find again.
            var end = run.Frames[^1][0];
            var work = locomotion.States.First(x => x.Index == 0).Work;
            lines.Add(JsonSerializer.Serialize(new { observation = "L2 to A to L2", status = end.Status.ToString(), end.X, end.Z, work.Searches, work.Failures }));
        }

        // A rejected operation that ran a movement batch publishes nothing to the strategy.
        {
            var locomotion = new Locomotion();
            var checkedOnce = false;
            var run = Harness.Run(Cases.Trap, setup: s =>
            {
                Attach(s, locomotion, Policy.L2);
                var movement = s.World.Movement;
                var doomed = Operation.Define<int, CommitResult>("sp2.doomed", movement.Step.Access, (context, value) =>
                    context.Atomic((movement, value), static (scope, st) =>
                    {
                        st.movement.Step.Invoke(scope, default);
                        return Decision.Reject("sp2.doomed");
                    }));
                s.Before = x =>
                {
                    if (x.Tick != 30)
                    {
                        return;
                    }

                    // Half a step has passed, so the composed batch has movement to propose.
                    x.World.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(50));
                    var state = locomotion[x.Ids[0]];
                    var memory = (state.X, state.Z, state.Next, state.Path.Count, state.HeadX, state.HeadZ, state.Stuck);
                    var pose = x.World.Position(x.Ids[0]);
                    var mover = x.World.Mover(x.Ids[0]);
                    var decisions = state.Work.Decisions;
                    var result = x.World.Clock.Execute(doomed, 0);
                    Check("the composed batch asked the strategy", state.Work.Decisions > decisions);
                    Check("the composed operation is rejected", result.Reason == "sp2.doomed");
                    Check("rejected batch leaves pose and mover", x.World.Position(x.Ids[0]) == pose && x.World.Mover(x.Ids[0]) == mover);
                    Check(
                        "rejected batch leaves accepted strategy progress",
                        (state.X, state.Z, state.HeadX, state.HeadZ, state.Stuck) == (memory.X, memory.Z, memory.HeadX, memory.HeadZ, memory.Stuck));
                    checkedOnce = true;
                };
            });
            Check("rollback fixture ran", checkedOnce);
            Check("arrives after a rejected batch", run.Frames[^1][0].Status == MovementStatus.Arrived);
        }

        // Cancellation and replacement during a detour.
        foreach (var replace in new[] { false, true })
        {
            var locomotion = new Locomotion();
            var held = 0;
            var run = Harness.Run(Cases.Trap, setup: s =>
            {
                Attach(s, locomotion, Policy.L2);
                s.Before = x =>
                {
                    if (x.Tick != 30)
                    {
                        return;
                    }

                    held = locomotion[x.Ids[0]].Path.Count;
                    if (replace)
                    {
                        x.World.Clock.Execute(x.World.Movement.Destination, new MoveDestination(x.Receipts[0], x.World.At(200, 200)));
                        x.Receipts[0] = x.World.Current(x.Ids[0]);
                    }
                    else
                    {
                        x.World.Clock.Execute(x.World.Movement.Cancel, x.Receipts[0]);
                    }
                };
            });
            var (at, end) = (run.Frames[30][0], run.Frames[^1][0]);
            if (replace)
            {
                Check("replacement during a detour arrives at the new goal", held > 0 && end.Status == MovementStatus.Arrived && (end.X, end.Z) == (200, 200));
            }
            else
            {
                Check("cancellation during a detour stops the actor", held > 0 && end.Status == MovementStatus.Cancelled && (end.X, end.Z) == (at.X, at.Z));
            }
        }

        // Retiring an actor mid detour.
        {
            var locomotion = new Locomotion();
            var scenario = Cases.Trap with { Actors = [Cases.Trap.Actors[0] with { RemoveAt = 3 }, .. Cases.Trap.Actors[1..]] };
            var run = Harness.Run(scenario, setup: s => Attach(s, locomotion, Policy.L2));
            Check("retiring a detouring actor leaves no route", !run.Frames[^1][0].Present);
        }

        // A context change on the way.
        foreach (var policy in new[] { Policy.L1, Policy.L2, Policy.C, Policy.HB1L1 })
        {
            var locomotion = new Locomotion();
            var scenario = Cases.Stairs with
            {
                Actors = [Cases.Stairs.Actors[0], new Spec(420, 500, 420, 500) { Kind = ActorKind.Standing }],
            };
            var run = Harness.Run(scenario, setup: s => Attach(s, locomotion, policy));
            var end = run.Frames[^1][0];
            Check($"{policy.Name} passes a standing actor and then the connection", end.Status == MovementStatus.Arrived && end.Context == 1);
        }

        // Physical authority does not depend on the strategy being sensible.
        foreach (var (name, x, z, walled) in new[] { ("into an actor", 900.0, 500.0, false), ("through a wall", 900.0, 300.0, true) })
        {
            var oracle = new Oracle();
            var scenario = walled
                ? new Case("rogue-wall", 1200, 1000, 8, [new(200, 300, 1000, 300)]) { Walls = [(580, 0, 620, 700)] }
                : Cases.Blocker("permanent", ActorKind.Holder, null);
            var run = Harness.Run(scenario, setup: s =>
            {
                var indices = s.Ids.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
                s.World.Movement.Locomotion = new Rogue(x, z);
                s.World.Movement.PathObserver = (actor, points, seconds, refused) => oracle.Path(indices[actor], points, seconds, refused);
                s.After = oracle.Check;
            });
            var end = run.Frames[^1][0];
            Check(
                $"a strategy heading {name} is refused",
                end.Status == MovementStatus.Blocked && oracle.Violations == 0 && (walled ? end.X <= 550 : end.X <= 440));
        }

        File.WriteAllLines(Path.Combine(output, "lifetime.jsonl"), lines);
        Console.WriteLine($"lifetime: {lines.Count} checks, {failed} failed");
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

    private static void Attach(Session s, Locomotion locomotion, Policy first)
    {
        for (var i = 0; i < s.Ids.Length; i++)
        {
            locomotion.Assign(s.Ids[i], i, i == 0 ? first : Policy.A);
        }

        s.World.Movement.Locomotion = locomotion;
    }
}
