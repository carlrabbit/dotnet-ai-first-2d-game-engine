namespace Engine.Navigation.Tests;

/// <summary>
/// Equal time separation of accepted trajectories, from first principles: between any two breakpoints of either
/// actor both move linearly, so their offset does too and its closest approach is that of a segment to the origin.
/// It shares no code with physical resolution.
/// </summary>
internal static class SweptOracle
{
    public readonly record struct Track(double Radius, uint Collides, uint Categories, (double At, double X, double Z)[] Points);

    /// <summary>
    /// The deepest unauthorized approach over a span, in centimetres: how far a protected pair got inside the lesser
    /// of its separation and the distance it had when that stretch began. Zero or less when there is none.
    /// </summary>
    public static double Penetration(IReadOnlyList<Track> tracks, double from, double to)
    {
        var worst = double.MinValue;
        for (var i = 0; i < tracks.Count; i++)
        {
            for (var j = i + 1; j < tracks.Count; j++)
            {
                var (a, b) = (tracks[i], tracks[j]);
                if ((a.Collides & b.Categories) == 0 && (b.Collides & a.Categories) == 0)
                {
                    continue;
                }

                var times = a.Points.Concat(b.Points).Select(p => p.At).Where(t => t > from && t < to)
                    .Append(from).Append(to).Distinct().Order().ToArray();
                for (var k = 1; k < times.Length; k++)
                {
                    var (x0, z0) = Offset(a, b, times[k - 1]);
                    var (x1, z1) = Offset(a, b, times[k]);
                    double dx = x1 - x0, dz = z1 - z0, length = (dx * dx) + (dz * dz);
                    var t = length > 0 ? Math.Clamp(-((x0 * dx) + (z0 * dz)) / length, 0, 1) : 0;
                    var closest = Math.Sqrt(Math.Pow(x0 + (dx * t), 2) + Math.Pow(z0 + (dz * t), 2));
                    var allowed = Math.Min(a.Radius + b.Radius, Math.Sqrt((x0 * x0) + (z0 * z0)));
                    worst = Math.Max(worst, allowed - closest);
                }
            }
        }

        return worst;
    }

    /// <summary>
    /// How far a circle got into its own radius of an axis aligned square, over the same span and with the same
    /// allowance for where each stretch began. Exact for straight stretches that do not cross the square.
    /// </summary>
    public static double IntoSquare(in Track track, (double X, double Z) centre, double half, double from, double to)
    {
        var worst = double.MinValue;
        var points = track.Points;
        var times = points.Select(p => p.At).Where(t => t > from && t < to).Append(from).Append(to).Distinct().Order().ToArray();
        for (var k = 1; k < times.Length; k++)
        {
            var (x0, z0) = Where(points, times[k - 1]);
            var (x1, z1) = Where(points, times[k]);
            (x0, z0, x1, z1) = (x0 - centre.X, z0 - centre.Z, x1 - centre.X, z1 - centre.Z);
            var closest = Math.Min(Box(x0, z0, half), Box(x1, z1, half));
            double dx = x1 - x0, dz = z1 - z0, length = (dx * dx) + (dz * dz);
            foreach (var (cx, cz) in ((double, double)[])[(-half, -half), (half, -half), (half, half), (-half, half)])
            {
                var t = length > 0 ? Math.Clamp((((cx - x0) * dx) + ((cz - z0) * dz)) / length, 0, 1) : 0;
                closest = Math.Min(closest, Math.Sqrt(Math.Pow(x0 + (dx * t) - cx, 2) + Math.Pow(z0 + (dz * t) - cz, 2)));
            }

            worst = Math.Max(worst, Math.Min(track.Radius, Box(x0, z0, half)) - closest);
        }

        return worst;
    }

    private static double Box(double x, double z, double half) =>
        Math.Sqrt(Math.Pow(Math.Max(0, Math.Abs(x) - half), 2) + Math.Pow(Math.Max(0, Math.Abs(z) - half), 2));

    private static (double X, double Z) Offset(in Track a, in Track b, double at)
    {
        var (ax, az) = Where(a.Points, at);
        var (bx, bz) = Where(b.Points, at);
        return (ax - bx, az - bz);
    }

    private static (double X, double Z) Where((double At, double X, double Z)[] points, double at)
    {
        if (at <= points[0].At)
        {
            return (points[0].X, points[0].Z);
        }

        for (var i = 1; i < points.Length; i++)
        {
            var (a, b) = (points[i - 1], points[i]);
            if (at <= b.At)
            {
                var t = b.At > a.At ? (at - a.At) / (b.At - a.At) : 1;
                return (a.X + ((b.X - a.X) * t), a.Z + ((b.Z - a.Z) * t));
            }
        }

        return (points[^1].X, points[^1].Z);
    }
}
