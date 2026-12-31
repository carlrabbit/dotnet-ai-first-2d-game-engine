using Engine.Navigation;
using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

/// <summary>
/// An independent check of accepted timed paths. Between breakpoints both move linearly and the closest approach is
/// exact. A displacement in no time is swept whole against where the other is at that instant; where both displace at
/// one instant no order is defined, so only a conservative envelope is stated, apart, as ambiguous.
/// </summary>
internal sealed class Oracle3
{
    private const double Tolerance = 1e-3;

    private readonly Dictionary<int, (TimedPoint[] Points, double Seconds, bool Refused)> _paths = [];

    public readonly Dictionary<int, double> Lengths = [];
    public readonly List<string> Repro = [];

    public long Pairs { get; private set; }

    public long Violations { get; private set; }

    public long Ambiguous { get; private set; }

    public long Jumps { get; private set; }

    public long PermittedOverlaps { get; private set; }

    public long PassivePairs { get; private set; }

    public double Deepest { get; private set; }

    public void Path(int actor, IReadOnlyList<TimedPoint> points, double seconds, bool refused)
    {
        _paths[actor] = ([.. points], seconds, refused);
        if (!refused)
        {
            for (var i = 1; i < points.Count; i++)
            {
                Lengths[actor] = Lengths.GetValueOrDefault(actor) + Distance(points[i - 1].X - points[i].X, points[i - 1].Z - points[i].Z);
            }
        }
    }

    /// <summary>A path laid out in the window: standing until it starts.</summary>
    internal static List<TimedPoint> Laid(TimedPoint[] points, double seconds, double window)
    {
        var shift = window - seconds;
        var laid = new List<TimedPoint>(points.Length + 2) { new(points[0].X, points[0].Z, 0) };
        laid.AddRange(points.Select(p => new TimedPoint(p.X, p.Z, p.T + shift)));
        laid.Add(new TimedPoint(points[^1].X, points[^1].Z, window));
        return laid;
    }

    /// <summary>The positions held at an instant, in order: more than one where the path displaces in no time.</summary>
    private static List<(double X, double Z)> At(List<TimedPoint> path, double t)
    {
        const double same = 1e-9;
        var held = new List<(double, double)>(2);
        for (var i = 0; i < path.Count; i++)
        {
            if (Math.Abs(path[i].T - t) <= same)
            {
                held.Add((path[i].X, path[i].Z));
            }
            else if (i > 0 && path[i - 1].T < t - same && path[i].T > t + same)
            {
                var u = (t - path[i - 1].T) / (path[i].T - path[i - 1].T);
                held.Add((path[i - 1].X + ((path[i].X - path[i - 1].X) * u), path[i - 1].Z + ((path[i].Z - path[i - 1].Z) * u)));
            }
        }

        return held;
    }

    /// <summary>The worst shortfall of two laid paths against a separation, certain and ambiguous apart.</summary>
    internal static (double Certain, double Ambiguous, bool StartedOverlapping, long Jumps) Compare(
        List<TimedPoint> a, List<TimedPoint> b, double separation)
    {
        var times = a.Concat(b).Select(p => p.T).Order().ToList();
        for (var i = times.Count - 1; i > 0; i--)
        {
            if (times[i] - times[i - 1] <= 1e-9)
            {
                times.RemoveAt(i);
            }
        }

        double certain = 0, ambiguous = 0;
        long jumps = 0;
        var overlapping = false;
        for (var k = 0; k < times.Count; k++)
        {
            var (pa, pb) = (At(a, times[k]), At(b, times[k]));
            bool aJumps = Moves(pa), bJumps = Moves(pb);
            if (aJumps || bJumps)
            {
                jumps++;
                var limit = Math.Min(separation, Distance(pa[0].X - pb[0].X, pa[0].Z - pb[0].Z));
                for (var i = 1; i < Math.Max(2, pa.Count); i++)
                {
                    for (var j = 1; j < Math.Max(2, pb.Count); j++)
                    {
                        var (a0, a1) = (pa[Math.Min(i - 1, pa.Count - 1)], pa[Math.Min(i, pa.Count - 1)]);
                        var (b0, b1) = (pb[Math.Min(j - 1, pb.Count - 1)], pb[Math.Min(j, pb.Count - 1)]);
                        var closest = aJumps && bJumps ? Segments(a0, a1, b0, b1)
                            : aJumps ? Geometry(b0.X, b0.Z, a0, a1) : Geometry(a0.X, a0.Z, b0, b1);
                        if (aJumps && bJumps)
                        {
                            ambiguous = Math.Max(ambiguous, limit - closest);
                        }
                        else
                        {
                            certain = Math.Max(certain, limit - closest);
                        }
                    }
                }
            }

            if (k + 1 == times.Count)
            {
                break;
            }

            var next = times[k + 1];
            var (na, nb) = (At(a, next), At(b, next));
            double rx = pa[^1].X - pb[^1].X, rz = pa[^1].Z - pb[^1].Z;
            double sx = na[0].X - nb[0].X, sz = na[0].Z - nb[0].Z;
            var start = Distance(rx, rz);
            overlapping |= start < separation - Tolerance;
            certain = Math.Max(certain, Math.Min(separation, start) - Geometry(0, 0, (rx, rz), (sx, sz)));
        }

        return (certain, ambiguous, overlapping, jumps);

        static bool Moves(List<(double X, double Z)> held) =>
            held.Count > 1 && held.Any(p => Math.Abs(p.X - held[0].X) > 1e-9 || Math.Abs(p.Z - held[0].Z) > 1e-9);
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

        if (window <= 0)
        {
            return;
        }

        var n = scenario.Actors.Length;
        var laid = new List<TimedPoint>?[n];
        for (var i = 0; i < n; i++)
        {
            if (!session.Removed[i])
            {
                laid[i] = _paths.TryGetValue(i, out var p) && !p.Refused
                    ? Laid(p.Points, p.Seconds, window)
                    : [new(before[i].X, before[i].Z, 0), new(before[i].X, before[i].Z, window)];
            }
        }

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var (a, b) = (scenario.Actors[i], scenario.Actors[j]);
                if (laid[i] is null || laid[j] is null || before[i].Context != before[j].Context || !(a.Hard || b.Hard))
                {
                    continue;
                }

                if (a.Kind == ActorKind.Passive || b.Kind == ActorKind.Passive)
                {
                    var (still, moving) = a.Kind == ActorKind.Passive ? (i, j) : (j, i);
                    if (scenario.Actors[moving].Kind != ActorKind.Passive)
                    {
                        PassivePairs++;
                        Note(
                            session, i, j,
                            Passive(laid[moving]!, before[still].X, before[still].Z, scenario.Actors[moving].Radius));
                    }

                    continue;
                }

                Pairs++;

                // Far apart for the whole window needs no closer look.
                double separation = a.Radius + b.Radius;
                if (Distance(before[i].X - before[j].X, before[i].Z - before[j].Z) > separation + (600 * window))
                {
                    continue;
                }

                var result = Compare(laid[i]!, laid[j]!, separation);
                Jumps += result.Jumps;
                PermittedOverlaps += result.StartedOverlapping ? 1 : 0;
                Ambiguous += result.Ambiguous > Tolerance ? 1 : 0;
                Note(session, i, j, result.Certain);
            }
        }

        _paths.Clear();
    }

    private void Note(Session session, int i, int j, double shortfall)
    {
        if (shortfall <= Tolerance)
        {
            return;
        }

        Violations++;
        Deepest = Math.Max(Deepest, shortfall);
        if (Repro.Count < 10)
        {
            Repro.Add($"{session.Case.Name} tick {session.Tick} actors {i},{j} short by {shortfall:0.###}");
        }
    }

    /// <summary>Exact sweep of a circle against the 40 cm square that a passive "person" is.</summary>
    internal static double Passive(List<TimedPoint> path, double x, double z, double radius)
    {
        var worst = 0.0;
        var start = Rectangle((path[0].X - x, path[0].Z - z), (path[0].X - x, path[0].Z - z), 20);
        for (var i = 1; i < path.Count; i++)
        {
            var closest = Rectangle((path[i - 1].X - x, path[i - 1].Z - z), (path[i].X - x, path[i].Z - z), 20);
            worst = Math.Max(worst, Math.Min(radius, start) - closest);
        }

        return worst;
    }

    /// <summary>Distance of a segment from a square of this half width about the origin.</summary>
    private static double Rectangle((double X, double Z) a, (double X, double Z) b, double half)
    {
        // Clip the segment to the square; anything left means it goes through it.
        double low = 0, high = 1;
        if (Clip(a.X, b.X - a.X, half, ref low, ref high) && Clip(a.Z, b.Z - a.Z, half, ref low, ref high))
        {
            return 0;
        }

        double Point((double X, double Z) p) => Distance(Math.Max(0, Math.Abs(p.X) - half), Math.Max(0, Math.Abs(p.Z) - half));
        var best = Math.Min(Point(a), Point(b));
        foreach (var (cx, cz) in new[] { (-half, -half), (-half, half), (half, -half), (half, half) })
        {
            best = Math.Min(best, Geometry(cx, cz, a, b));
        }

        return best;

        static bool Clip(double from, double delta, double half, ref double low, ref double high)
        {
            if (Math.Abs(delta) < 1e-12)
            {
                return Math.Abs(from) <= half;
            }

            double u = (-half - from) / delta, v = (half - from) / delta;
            (low, high) = (Math.Max(low, Math.Min(u, v)), Math.Min(high, Math.Max(u, v)));
            return low <= high;
        }
    }

    private static double Geometry(double x, double z, (double X, double Z) a, (double X, double Z) b)
    {
        double dx = b.X - a.X, dz = b.Z - a.Z;
        var square = (dx * dx) + (dz * dz);
        var u = square <= 0 ? 0 : Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / square, 0, 1);
        return Distance(a.X + (dx * u) - x, a.Z + (dz * u) - z);
    }

    private static double Segments((double X, double Z) a, (double X, double Z) b, (double X, double Z) c, (double X, double Z) d)
    {
        static double Cross((double X, double Z) o, (double X, double Z) p, (double X, double Z) q) =>
            ((p.X - o.X) * (q.Z - o.Z)) - ((p.Z - o.Z) * (q.X - o.X));

        if (Cross(a, b, c) * Cross(a, b, d) < 0 && Cross(c, d, a) * Cross(c, d, b) < 0)
        {
            return 0;
        }

        return Math.Min(
            Math.Min(Geometry(a.X, a.Z, c, d), Geometry(b.X, b.Z, c, d)),
            Math.Min(Geometry(c.X, c.Z, a, b), Geometry(d.X, d.Z, a, b)));
    }

    private static double Distance(double x, double z) => Math.Sqrt((x * x) + (z * z));
}
