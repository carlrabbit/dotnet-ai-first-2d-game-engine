using Engine.Navigation;

namespace M069.Scratchpad.Sp2;

/// <summary>What one actor did over a run.</summary>
internal sealed class ActorResult
{
    public int Actor;
    public string Policy = "";
    public string Cohort = "";
    public bool Arrived;
    public double? ArrivedAt;
    public double PathCm;
    public double StructuralCm;
    public double NetProgress;
    public double WaitingSeconds;
    public double LongestWaitSeconds;
    public double BlockedSeconds;
    public int Reversals;
    public int SharpTurns;
}

/// <summary>An independent closest distance check of the accepted timed paths, outside anything measured.</summary>
internal sealed class Oracle
{
    private readonly Dictionary<int, (TimedPoint[] Points, double Seconds, bool Refused)> _paths = [];

    public long Pairs { get; private set; }

    public long Violations { get; private set; }

    public long PermittedOverlaps { get; private set; }

    public double Deepest { get; private set; }

    public double PathsCm { get; private set; }

    public readonly Dictionary<int, double> Lengths = [];

    public readonly List<string> Repro = [];

    public void Path(int actor, IReadOnlyList<TimedPoint> points, double seconds, bool refused)
    {
        _paths[actor] = ([.. points], seconds, refused);
        if (refused)
        {
            return;
        }

        var length = 0.0;
        for (var i = 1; i < points.Count; i++)
        {
            length += Math.Sqrt(Square(points[i].X - points[i - 1].X, points[i].Z - points[i - 1].Z));
        }

        Lengths[actor] = Lengths.GetValueOrDefault(actor) + length;
    }

    public void Check(Session session, List<Pose[]> frames)
    {
        var scenario = session.Case;
        var before = frames[^2];
        var window = 0.0;
        foreach (var p in _paths.Values)
        {
            window = Math.Max(window, p.Seconds);
        }

        var n = scenario.Actors.Length;
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var (a, b) = (scenario.Actors[i], scenario.Actors[j]);
                if (session.Removed[i] || session.Removed[j] || before[i].Context != before[j].Context || !(a.Hard || b.Hard))
                {
                    continue;
                }

                if (a.Kind == ActorKind.Passive || b.Kind == ActorKind.Passive)
                {
                    Passive(session, i, j, before, window);
                    continue;
                }

                Pairs++;
                double separation = a.Radius + b.Radius;
                var times = Times(i, window).Concat(Times(j, window)).Append(0).Append(window).Distinct().Order().ToArray();
                for (var k = 1; k < times.Length; k++)
                {
                    var (ax, az) = At(i, times[k - 1], window, before[i]);
                    var (bx, bz) = At(j, times[k - 1], window, before[j]);
                    var (cx, cz) = At(i, times[k], window, before[i]);
                    var (dx, dz) = At(j, times[k], window, before[j]);
                    double rx = ax - bx, rz = az - bz, vx = cx - dx - rx, vz = cz - dz - rz;
                    var square = Square(vx, vz);
                    var u = square <= 0 ? 0 : Math.Clamp(-((rx * vx) + (rz * vz)) / square, 0, 1);
                    var closest = Math.Sqrt(Square(rx + (vx * u), rz + (vz * u)));
                    var start = Math.Sqrt(Square(rx, rz));
                    if (start < separation - 1e-3)
                    {
                        PermittedOverlaps++;
                    }

                    var short_ = Math.Min(separation, start) - closest;
                    if (short_ > 1e-3)
                    {
                        Violations++;
                        Deepest = Math.Max(Deepest, short_);
                        if (Repro.Count < 10)
                        {
                            Repro.Add($"{scenario.Name} tick {session.Tick} actors {i},{j} closest {closest:0.###} start {start:0.###} of {separation}");
                        }
                    }
                }
            }
        }

        _paths.Clear();
    }

    /// <summary>A passive body is a 40 cm square; the other's circle keeps out of it.</summary>
    private void Passive(Session session, int i, int j, Pose[] before, double window)
    {
        var (still, moving) = session.Case.Actors[i].Kind == ActorKind.Passive ? (i, j) : (j, i);
        if (session.Case.Actors[moving].Kind == ActorKind.Passive || !_paths.ContainsKey(moving))
        {
            return;
        }

        Pairs++;
        var times = Times(moving, window).Append(0).Append(window).Distinct().Order().ToArray();
        for (var k = 1; k < times.Length; k++)
        {
            var (ax, az) = At(moving, times[k - 1], window, before[moving]);
            var (bx, bz) = At(moving, times[k], window, before[moving]);
            for (var s = 0; s <= 40; s++)
            {
                double x = ax + ((bx - ax) * s / 40) - before[still].X, z = az + ((bz - az) * s / 40) - before[still].Z;
                var short_ = session.Case.Actors[moving].Radius -
                             Math.Sqrt(Square(Math.Max(0, Math.Abs(x) - 20), Math.Max(0, Math.Abs(z) - 20)));
                if (short_ > 1e-3)
                {
                    Violations++;
                    Deepest = Math.Max(Deepest, short_);
                    return;
                }
            }
        }
    }

    private IEnumerable<double> Times(int actor, double window) =>
        _paths.TryGetValue(actor, out var p) && !p.Refused ? p.Points.Select(q => q.T + window - p.Seconds).Prepend(window - p.Seconds) : [];

    private (double, double) At(int actor, double t, double window, Pose before)
    {
        if (!_paths.TryGetValue(actor, out var p) || p.Refused)
        {
            return (before.X, before.Z);
        }

        var shift = window - p.Seconds;
        var points = p.Points;
        if (t <= points[0].T + shift)
        {
            return (points[0].X, points[0].Z);
        }

        for (var i = 1; i < points.Length; i++)
        {
            if (t <= points[i].T + shift)
            {
                var span = points[i].T - points[i - 1].T;
                var u = span <= 0 ? 1 : (t - shift - points[i - 1].T) / span;
                return (points[i - 1].X + ((points[i].X - points[i - 1].X) * u), points[i - 1].Z + ((points[i].Z - points[i - 1].Z) * u));
            }
        }

        return (points[^1].X, points[^1].Z);
    }

    private static double Square(double x, double z) => (x * x) + (z * z);
}

internal static class Measure
{
    public static List<ActorResult> Actors(RunResult run, Func<int, string> policy, IReadOnlyDictionary<int, double> lengths, double[] structural)
    {
        var results = new List<ActorResult>();
        var scenario = run.Case;
        for (var i = 0; i < scenario.Actors.Length; i++)
        {
            var spec = scenario.Actors[i];
            if (spec.Kind != ActorKind.Mover)
            {
                continue;
            }

            var r = new ActorResult { Actor = i, Policy = policy(i), Cohort = spec.Cohort, StructuralCm = Math.Round(structural[i]) };
            double hx = 0, hz = 0, wait = 0;
            for (var k = 1; k < run.Frames.Count; k++)
            {
                var (p, q) = (run.Frames[k - 1][i], run.Frames[k][i]);
                if (r.Arrived || (k - 1) * run.Dt + 1e-9 < spec.StartDelay)
                {
                    continue;
                }

                if (q.Status == MovementStatus.Blocked)
                {
                    r.BlockedSeconds += run.Dt;
                }

                double dx = q.X - p.X, dz = q.Z - p.Z;
                var length = Math.Sqrt((dx * dx) + (dz * dz));
                if (q.Status == MovementStatus.Arrived)
                {
                    r.Arrived = true;
                    r.ArrivedAt = Math.Round(k * run.Dt, 3);
                }

                if (length == 0)
                {
                    wait += run.Dt;
                    r.WaitingSeconds += run.Dt;
                    r.LongestWaitSeconds = Math.Max(r.LongestWaitSeconds, wait);
                    continue;
                }

                wait = 0;
                (dx, dz) = (dx / length, dz / length);
                if (hx != 0 || hz != 0)
                {
                    var dot = (dx * hx) + (dz * hz);
                    r.Reversals += dot < -0.5 ? 1 : 0;
                    r.SharpTurns += dot < 0.5 ? 1 : 0;
                }

                (hx, hz) = (dx, dz);
            }

            var (start, end) = (run.Frames[0][i], run.Frames[^1][i]);
            double from = Math.Sqrt(Math.Pow(start.X - spec.GoalX, 2) + Math.Pow(start.Z - spec.GoalZ, 2));
            double left = Math.Sqrt(Math.Pow(end.X - spec.GoalX, 2) + Math.Pow(end.Z - spec.GoalZ, 2));
            r.NetProgress = from == 0 ? 1 : Math.Round(r.Arrived ? 1 : (from - left) / from, 3);
            r.PathCm = Math.Round(lengths.GetValueOrDefault(i));
            r.WaitingSeconds = Math.Round(r.WaitingSeconds, 2);
            r.LongestWaitSeconds = Math.Round(r.LongestWaitSeconds, 2);
            r.BlockedSeconds = Math.Round(r.BlockedSeconds, 2);
            results.Add(r);
        }

        return results;
    }

    /// <summary>One line for a group of actors: arrivals over eligible, the rest censored.</summary>
    public static object Summary(IReadOnlyCollection<ActorResult> actors)
    {
        var arrived = actors.Where(a => a.Arrived).ToArray();
        return new
        {
            eligible = actors.Count,
            arrived = arrived.Length,
            censored = actors.Count - arrived.Length,
            meanArrivalSeconds = arrived.Length == 0 ? (double?)null : Math.Round(arrived.Average(a => a.ArrivedAt!.Value), 2),
            meanWaitingSeconds = Math.Round(actors.Average(a => a.WaitingSeconds), 2),
            longestWaitSeconds = actors.Max(a => a.LongestWaitSeconds),
            meanBlockedSeconds = Math.Round(actors.Average(a => a.BlockedSeconds), 2),
            meanNetProgress = Math.Round(actors.Average(a => a.NetProgress), 3),
            pathToStructural = arrived.Length == 0 ? (double?)null : Math.Round(arrived.Sum(a => a.PathCm) / arrived.Sum(a => a.StructuralCm), 3),
            reversals = actors.Sum(a => a.Reversals),
            sharpTurns = actors.Sum(a => a.SharpTurns),
        };
    }
}
