using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace M069.Scratchpad.Sp2;

internal enum ActorKind
{
    Mover,

    /// <summary>Holds movement control and never asks to move.</summary>
    Holder,

    /// <summary>Has an interaction circle and was never acquired.</summary>
    Standing,

    /// <summary>No interaction: its 40 cm mask stands.</summary>
    Passive,
}

internal sealed record Spec(int X, int Z, int GoalX, int GoalZ)
{
    public ActorKind Kind { get; init; } = ActorKind.Mover;

    public double Speed { get; init; } = 200;

    public int Radius { get; init; } = 30;

    /// <summary>Hard collision: whether this actor's interaction names others.</summary>
    public bool Hard { get; init; } = true;

    public double StartDelay { get; init; }

    public double? RemoveAt { get; init; }

    public string Context { get; init; } = "ground";

    public string GoalContext { get; init; } = "ground";

    public string Cohort { get; init; } = "";

    /// <summary>A scripted actor: it walks directly whatever policy the run gives the others.</summary>
    public bool Fixed { get; init; }
}

internal sealed record Case(string Name, int Width, int Height, double Seconds, Spec[] Actors)
{
    public (int X0, int Z0, int X1, int Z1)[] Walls { get; init; } = [];

    /// <summary>Adds an "upper" context reached by a connection at this point of both.</summary>
    public (int X, int Z)? Stairs { get; init; }

    /// <summary>World and intent changes by the clock alone, the same whatever anybody does.</summary>
    public Action<Session>? Script { get; init; }

    public Manifest Manifest()
    {
        var manifest = new Manifest().Domain("land", "ground", Engine.Navigation.Tests.Manifest.Box(0, 0, Width, Height));
        if (Stairs is { } at)
        {
            manifest.Context("upper").Domain("loft", "upper", Engine.Navigation.Tests.Manifest.Box(0, 0, Width, Height))
                .Connect("stairs", "ground", (at.X, at.Z), "upper", (at.X, at.Z));
        }

        foreach (var w in Walls)
        {
            manifest.Restrict("ground", w.X0, w.Z0, w.X1, w.Z1);
        }

        return manifest;
    }
}

/// <summary>One run's live world. Actor indices are those of <see cref="Case.Actors"/> whatever the creation order.</summary>
internal sealed class Session
{
    public required Case Case { get; init; }

    public required NavWorld World { get; init; }

    public required EntityId[] Ids { get; init; }

    public required MovementReceipt[] Receipts { get; init; }

    public required bool[] Sent { get; init; }

    public required bool[] Removed { get; init; }

    public int Tick { get; set; }

    public double Time { get; set; }

    /// <summary>Called before each tick's advancement: switching, cancellation and the like.</summary>
    public Action<Session>? Before { get; set; }

    /// <summary>Called after each tick's frame was recorded.</summary>
    public Action<Session, List<Pose[]>>? After { get; set; }

    /// <summary>Extra values of an actor for the frame just run.</summary>
    public Func<int, FrameExtra?>? Probe { get; set; }
}

/// <summary>What a locomotion strategy wanted and did, for one actor and frame.</summary>
internal sealed record FrameExtra(double WantX, double WantZ, string Note, int[]? Local)
{
    public int[]? Guide { get; init; }

    public int Leader { get; init; } = -1;

    public string Intent { get; init; } = "";
}

internal readonly record struct Pose(int X, int Z, MovementStatus Status, MovementReason Reason, int Context, bool Present);

internal sealed record RunResult(Case Case, int Hz, int IntervalMs, List<Pose[]> Frames, List<FrameExtra?[]> Extras)
{
    public double Dt => IntervalMs / 1000.0;
}

internal static class Harness
{
    public static RunResult Run(Case scenario, int hz = 10, bool reverseIds = false, Action<Session>? setup = null)
    {
        var intervalMs = 1000 / hz;
        var order = Enumerable.Range(0, scenario.Actors.Length).ToArray();
        if (reverseIds)
        {
            Array.Reverse(order);
        }

        var speeds = scenario.Actors.Select(a => a.Speed).Distinct().ToArray();
        var walker = NavWorld.Walker(connections: scenario.Stairs is null ? [] : ["stairs"]);
        if (scenario.Stairs is not null)
        {
            walker = walker with { Domains = ["land", "loft"] };
        }

        var world = new NavWorld(
            scenario.Manifest(),
            profiles: [walker],
            policies: [.. speeds.Select((s, i) => NavWorld.Walk($"s{i}", speed: s) with { BlockedRetries = 1_000_000 })],
            intervalMs: intervalMs);
        var n = scenario.Actors.Length;
        var ids = new EntityId[n];
        foreach (var i in order)
        {
            var a = scenario.Actors[i];
            ids[i] = world.Passive(a.X, a.Z, a.Context, "red");
            if (a.Kind != ActorKind.Passive)
            {
                world.Interact(ids[i], a.Hard ? uint.MaxValue : 0u, a.Radius);
            }
        }

        var session = new Session
        {
            Case = scenario, World = world, Ids = ids, Receipts = new MovementReceipt[n], Sent = new bool[n], Removed = new bool[n],
        };
        foreach (var i in order)
        {
            if (scenario.Actors[i].Kind == ActorKind.Holder)
            {
                world.Acquire(ids[i], Policy(i));
            }
        }

        setup?.Invoke(session);
        var frames = new List<Pose[]> { Poses(session) };
        var extras = new List<FrameExtra?[]> { new FrameExtra?[n] };
        var ticks = (int)Math.Round(scenario.Seconds * 1000 / intervalMs);
        for (var k = 0; k < ticks; k++)
        {
            session.Tick = k;
            session.Time = k * intervalMs / 1000.0;
            foreach (var i in order)
            {
                var a = scenario.Actors[i];
                if (a.Kind == ActorKind.Mover && !session.Sent[i] && session.Time + 1e-9 >= a.StartDelay)
                {
                    session.Receipts[i] = world.Go(ids[i], world.At(a.GoalX, a.GoalZ, a.GoalContext), Policy(i));
                    session.Sent[i] = true;
                }

                if (a.RemoveAt is { } at && !session.Removed[i] && session.Time + 1e-9 >= at)
                {
                    var id = ids[i];
                    world.Edit(c =>
                    {
                        c.DestroyEntity(id);
                        return true;
                    });
                    session.Removed[i] = true;
                }
            }

            scenario.Script?.Invoke(session);
            session.Before?.Invoke(session);
            var result = world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(intervalMs));
            if (result.Status != AdvanceStatus.Reached || result.Rejected != 0)
            {
                throw new InvalidOperationException($"advancement {result}");
            }

            // The game completes transitions; one refused for an occupied exit is asked again next tick.
            if (scenario.Stairs is not null)
            {
                for (var i = 0; i < n; i++)
                {
                    if (session.Sent[i] && world.Inspect(session.Receipts[i]) is { Status: MovementStatus.AwaitingTransition } state)
                    {
                        world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(session.Receipts[i], state.Transition));
                    }
                }
            }

            frames.Add(Poses(session));
            session.After?.Invoke(session, frames);
            extras.Add(session.Probe is null ? new FrameExtra?[n] : [.. Enumerable.Range(0, n).Select(session.Probe)]);
        }

        return new RunResult(scenario, hz, intervalMs, frames, extras);

        string Policy(int i) => $"s{Array.IndexOf(speeds, scenario.Actors[i].Speed)}";
    }

    private static Pose[] Poses(Session s) => s.World.Edit(c =>
    {
        var bodies = c.Read(s.World.Bodies);
        var movers = c.Read(s.World.Movement.Movers);
        var members = c.Read(s.World.Navigation.Members);
        var poses = new Pose[s.Ids.Length];
        for (var i = 0; i < s.Ids.Length; i++)
        {
            if (s.Removed[i])
            {
                continue;
            }

            var id = s.Ids[i];
            var p = bodies.Get(id).Position;
            var context = System.Numerics.BitOperations.TrailingZeroCount(members.Get(id).Contexts);
            poses[i] = movers.TryGet(id, out var m)
                ? new Pose(p.X, p.Z, m.Status, m.Reason, context, true)
                : new Pose(p.X, p.Z, MovementStatus.Released, MovementReason.None, context, true);
        }

        return poses;
    });
}
