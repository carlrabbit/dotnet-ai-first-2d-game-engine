using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace M069.Scratchpad;

internal enum BodyKind
{
    Mover,

    /// <summary>A mover that holds movement control and never asks to move: a circle to the engine.</summary>
    Holder,

    /// <summary>An actor without any movement request: its mask (a 40 cm square) to the engine.</summary>
    Resting,
}

internal sealed record Body(int X, int Z, int GoalX, int GoalZ)
{
    public BodyKind Kind { get; init; } = BodyKind.Mover;

    public double Speed { get; init; } = 200;

    public double StartDelay { get; init; }

    /// <summary>False: this body's policy names no category, so it ignores others.</summary>
    public bool Hard { get; init; } = true;

    public double? RemoveAt { get; init; }
}

internal sealed record Scenario(string Name, Room Room, double Seconds, params Body[] Bodies)
{
    /// <summary>Agents for the detached simulation, guided by waypoints of a REAL route where there are walls.</summary>
    public Agent[] Agents(EngineStructure real, bool hard, Func<int, Strategy> strategy, Steering steering, bool reverseIds = false)
    {
        var agents = new Agent[Bodies.Length];
        for (var i = 0; i < Bodies.Length; i++)
        {
            var b = Bodies[i];
            var a = agents[i] = new Agent
            {
                Id = reverseIds ? Bodies.Length - i : i,
                X = b.X,
                Z = b.Z,
                Speed = b.Speed,
                StartDelay = b.StartDelay,
                Filter = hard && b.Hard ? uint.MaxValue : 0,
                Mover = b.Kind == BodyKind.Mover,
                Strategy = strategy(i),
                Steering = steering,
                Radius = b.Kind == BodyKind.Resting ? 20 : 30,
            };
            if (a.Mover)
            {
                a.Head(Room.Walls.Length == 0
                    ? [(b.GoalX, b.GoalZ)]
                    : real.Route(b.X, b.Z, b.GoalX, b.GoalZ) ?? [(b.GoalX, b.GoalZ)]);
            }
        }

        return agents;
    }
}

internal sealed record BaselineRun(
    List<(int X, int Z)[]> Positions, int Arrived, int Movers, double MinSeparationCm, double WaitingSeconds, double DistanceCm,
    string[] Terminal);

/// <summary>The REAL engine: NavigationService and MovementService driven by the SimulationCoordinator.</summary>
internal static class Baseline
{
    public static BaselineRun Run(Scenario scenario, int hz = 10, bool hard = true, int retries = 1_000_000, bool reverseIds = false)
    {
        var bodies = reverseIds ? scenario.Bodies.Reverse().ToArray() : scenario.Bodies;
        var policies = bodies
            .Select((b, i) => NavWorld.Walk($"p{i}", speed: b.Speed) with
            {
                BlockedRetries = retries,
            })
            .ToArray();
        var world = new NavWorld(scenario.Room.Manifest(), policies: policies, intervalMs: 1000 / hz);
        // Explicit ActorInteraction: resting bodies are passive maps, everyone else a circle with its own hard mask.
        var ids = bodies
            .Select(b => b.Kind == BodyKind.Resting
                ? world.Passive(b.X, b.Z, definition: "red")
                : world.Actor(b.X, b.Z, definition: "red", collides: hard && b.Hard ? uint.MaxValue : 0u))
            .ToArray();
        var receipts = new MovementReceipt[ids.Length];
        var sent = new bool[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            if (bodies[i].Kind == BodyKind.Holder)
            {
                world.Acquire(ids[i], $"p{i}");
            }
        }

        var removed = new bool[ids.Length];
        var positions = new List<(int X, int Z)[]> { Positions() };
        var tickMs = 1000 / hz;
        var ticks = (long)Math.Round(scenario.Seconds * 1000 / tickMs);
        var waiting = 0.0;
        var distance = 0.0;
        var minimum = double.MaxValue;
        for (long k = 0; k < ticks; k++)
        {
            var now = k * tickMs / 1000.0;
            for (var i = 0; i < ids.Length; i++)
            {
                var b = bodies[i];
                if (b.Kind == BodyKind.Mover && !sent[i] && now + 1e-9 >= b.StartDelay)
                {
                    receipts[i] = world.Go(ids[i], world.At(b.GoalX, b.GoalZ), $"p{i}");
                    sent[i] = true;
                }

                if (b.RemoveAt is { } at && !removed[i] && now + 1e-9 >= at)
                {
                    var id = ids[i];
                    world.Edit(c =>
                    {
                        c.DestroyEntity(id);
                        return true;
                    });
                    removed[i] = true;
                }
            }

            world.Run(tickMs / 1000.0);
            var next = Positions();
            var last = positions[^1];
            for (var i = 0; i < ids.Length; i++)
            {
                var step = Math.Sqrt(Math.Pow(next[i].X - last[i].X, 2) + Math.Pow(next[i].Z - last[i].Z, 2));
                distance += removed[i] ? 0 : step;
                if (sent[i] && step == 0 && !world.Inspect(receipts[i]).Terminal)
                {
                    waiting += tickMs / 1000.0;
                }

                for (var j = i + 1; j < ids.Length; j++)
                {
                    if (!removed[i] && !removed[j])
                    {
                        minimum = Math.Min(minimum, Math.Sqrt(
                            Math.Pow(next[i].X - next[j].X, 2) + Math.Pow(next[i].Z - next[j].Z, 2)));
                    }
                }
            }

            positions.Add(next);
        }

        var states = ids.Select((_, i) => sent[i] && !removed[i] ? world.Inspect(receipts[i]) : default).ToArray();
        return new BaselineRun(
            positions,
            states.Where((s, i) => sent[i] && s.Status == MovementStatus.Arrived).Count(),
            bodies.Count(b => b.Kind == BodyKind.Mover),
            minimum == double.MaxValue ? -1 : Math.Round(minimum, 2),
            Math.Round(waiting, 2),
            Math.Round(distance, 1),
            [.. states.Where((_, i) => sent[i] && !removed[i]).Select(s => $"{s.Status}/{s.Reason}")]);

        (int X, int Z)[] Positions() => [.. ids.Select((id, i) => removed[i] ? (0, 0) : world.Position(id))];
    }
}
