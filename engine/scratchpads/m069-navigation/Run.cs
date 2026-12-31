using Engine.Navigation;
using Engine.Navigation.Tests;

namespace M069.Scratchpad;

/// <summary>A room authored through the test manifest: the REAL engine world, navigation and movement.</summary>
internal sealed record Room(int Width, int Height, params (int X0, int Z0, int X1, int Z1)[] Walls)
{
    public Manifest Manifest()
    {
        var manifest = new Manifest().Domain("land", "ground", Engine.Navigation.Tests.Manifest.Box(0, 0, Width, Height));
        foreach (var w in Walls)
        {
            manifest.Restrict("ground", w.X0, w.Z0, w.X1, w.Z1);
        }

        return manifest;
    }

    public RectStructure Detached(double radius = 30) =>
        new(Width, Height, radius, [.. Walls.Select(w => ((double)w.X0, (double)w.Z0, (double)w.X1, (double)w.Z1))]);
}

/// <summary>REAL structural clearance and routing, usable while a setup context is open.</summary>
internal sealed class EngineStructure : IStructure
{
    private readonly NavWorld _world;
    private readonly RectStructure? _open;

    public EngineStructure(Room room)
    {
        _world = new NavWorld(room.Manifest());

        // In a room without walls the rectangle test is the same answer without opening a context per query.
        _open = room.Walls.Length == 0 ? room.Detached() : null;
    }

    /// <summary>REAL structural clearance wherever there is a wall.</summary>
    public bool Clear(double x0, double z0, double x1, double z1) => _open?.Clear(x0, z0, x1, z1) ?? _world.Clear(x0, z0, x1, z1);

    public bool EngineClear(double x0, double z0, double x1, double z1) => _world.Clear(x0, z0, x1, z1);

    /// <summary>The waypoints of a REAL hierarchical route, or null when there is none.</summary>
    public (double X, double Z)[]? Route(int x0, int z0, int x1, int z1)
    {
        var (status, query) = _world.Find(_world.At(x0, z0), _world.At(x1, z1));
        if (status != RouteStatus.Success)
        {
            return null;
        }

        var points = new List<(double, double)>();
        foreach (var p in query.Waypoints)
        {
            points.Add((p.X, p.Z));
        }

        return [.. points];
    }
}

internal sealed record Outcome(
    string Scenario, string Variant, int Hz, double Seconds, int Actors, int Arrived, int Arrivals, double DistanceCm,
    double WaitingSeconds, int Reversals, long OracleViolations, double DeepestCm, long Refused, long Clipped,
    long Conflicts, long PairChecks, long Neighbors, int MaxRestrictionsPerTick, double MinSeparationCm, string Note = "")
{
    public double LastArrival { get; init; } = -1;
}

internal sealed record Trace(
    string Name, string Note, int Width, int Height, int[][] Walls, double[] Radii, string[] Kinds, List<int[]> Frames, double Dt);

internal static class Run
{
    /// <summary>Semantic tick k ends at floor(k * 1e6 / hz) microseconds, so that 30 Hz does not drift.</summary>
    public static Outcome Detached(
        string scenario, string variant, Sim sim, int hz, double seconds,
        Room? room = null, List<Trace>? traces = null, string? trace = null, Action<Sim, double>? between = null)
    {
        var oracle = new Oracle();
        var before = new (int, int)[sim.Agents.Length];
        var ticks = (long)Math.Round(seconds * hz);
        var frames = trace is null ? null : new List<int[]>();
        var minimum = double.MaxValue;
        Record();
        void Loop()
        {
            for (long k = 1; k <= ticks; k++)
            {
                var dt = ((k * 1_000_000 / hz) - ((k - 1) * 1_000_000 / hz)) / 1e6;
                between?.Invoke(sim, sim.Time);
                for (var i = 0; i < before.Length; i++)
                {
                    before[i] = (sim.Agents[i].X, sim.Agents[i].Z);
                }

                sim.Step(dt);
                oracle.Check(sim, before);
                if (sim.Agents.Length <= 64)
                {
                    for (var i = 0; i < before.Length; i++)
                    {
                        for (var j = i + 1; j < before.Length; j++)
                        {
                            var (a, b) = (sim.Agents[i], sim.Agents[j]);
                            minimum = Math.Min(minimum, Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Z - b.Z, 2)));
                        }
                    }
                }

                Record();
            }
        }

        Loop();

        if (frames is not null && room is not null)
        {
            traces!.Add(new Trace(
                trace!, $"{scenario} / {variant} / {hz} Hz (DETACHED simulation)", room.Width, room.Height,
                [.. room.Walls.Select(w => new[] { w.X0, w.Z0, w.X1, w.Z1 })],
                [.. sim.Agents.Select(a => a.Radius)],
                [.. sim.Agents.Select(a => !a.Mover ? "static" : a.Strategy.ToString())], frames, 1.0 / hz));
        }

        var movers = sim.Agents.Where(a => a.Mover).ToArray();
        var c = sim.Counters;
        return new Outcome(
            scenario, variant, hz, seconds, movers.Length, movers.Count(a => a.Arrived), movers.Sum(a => a.Arrivals),
            Math.Round(movers.Sum(a => a.Distance), 1), Math.Round(movers.Sum(a => a.Waiting), 2), movers.Sum(a => a.Reversals),
            oracle.Violations, Math.Round(oracle.Deepest, 4), c.Refused, c.Clipped, c.Conflicts, c.PairChecks, c.Neighbors,
            c.MaxChainPerTick, minimum == double.MaxValue ? -1 : Math.Round(minimum, 2))
        {
            LastArrival = movers.Length == 0 ? -1 : Math.Round(movers.Max(a => a.ArrivedAt), 3),
        };

        void Record()
        {
            if (frames is null)
            {
                return;
            }

            var frame = new int[sim.Agents.Length * 2];
            for (var i = 0; i < sim.Agents.Length; i++)
            {
                (frame[2 * i], frame[(2 * i) + 1]) = (sim.Agents[i].X, sim.Agents[i].Z);
            }

            frames.Add(frame);
        }
    }
}
