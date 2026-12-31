namespace M069.Scratchpad.Sp3;

/// <summary>An admissible side of a line in velocity space: the left of its direction.</summary>
internal readonly record struct Plane(double Px, double Pz, double Dx, double Dz)
{
    /// <summary>How far a velocity is on the wrong side; not positive when admissible.</summary>
    public double Excess(double vx, double vz) => (Dx * (Pz - vz)) - (Dz * (Px - vx));
}

internal static class Motion
{
    /// <summary>
    /// Seconds until two circles whose centres are r apart and close at w come within R: the smallest entering root of
    /// |r - w t| = R. Zero when already there and closing; infinity when never.
    /// </summary>
    public static double TimeToContact(double rx, double rz, double wx, double wz, double combined)
    {
        var a = (wx * wx) + (wz * wz);
        var toward = (rx * wx) + (rz * wz);
        var c = (rx * rx) + (rz * rz) - (combined * combined);
        if (c <= 0)
        {
            return toward > 1e-9 ? 0 : double.PositiveInfinity;
        }

        if (a <= 1e-12 || toward <= 0)
        {
            return double.PositiveInfinity;
        }

        var b = -2 * toward;
        var discriminant = (b * b) - (4 * a * c);
        if (discriminant <= 0)
        {
            return double.PositiveInfinity;
        }

        // The stable form of the smaller root: both roots are positive here.
        return 2 * c / (-b + Math.Sqrt(discriminant));
    }

    /// <summary>
    /// The half plane one peer asks of a velocity. p and w are the peer relative to self and self's velocity relative
    /// to the peer; share is how much of the correction self takes. step is used only for an existing overlap.
    /// </summary>
    public static Plane Reciprocal(
        double px, double pz, double vx, double vz, double ovx, double ovz, double combined, double horizon, double step,
        double share, int side)
    {
        double wx = vx - ovx, wz = vz - ovz;
        var square = (px * px) + (pz * pz);
        var both = combined * combined;
        double dx, dz, ux, uz;
        if (square > both)
        {
            double cx = wx - (px / horizon), cz = wz - (pz / horizon);
            var length = (cx * cx) + (cz * cz);
            var dot = (cx * px) + (cz * pz);
            if (dot < 0 && dot * dot > both * length)
            {
                // Out through the round cap.
                var magnitude = Math.Sqrt(length);
                double nx = cx / magnitude, nz = cz / magnitude;
                (dx, dz) = (nz, -nx);
                (ux, uz) = (nx * ((combined / horizon) - magnitude), nz * ((combined / horizon) - magnitude));
            }
            else
            {
                var leg = Math.Sqrt(square - both);
                if ((px * cz) - (pz * cx) > 0)
                {
                    (dx, dz) = (((px * leg) - (pz * combined)) / square, ((px * combined) + (pz * leg)) / square);
                }
                else
                {
                    (dx, dz) = (-((px * leg) + (pz * combined)) / square, -((-px * combined) + (pz * leg)) / square);
                }

                var along = (wx * dx) + (wz * dz);
                (ux, uz) = ((along * dx) - wx, (along * dz) - wz);
            }
        }
        else
        {
            // Already overlapping: out of it within this step. Coincident and still parts along an axis of identity.
            double cx = wx - (px / step), cz = wz - (pz / step);
            var magnitude = Math.Sqrt((cx * cx) + (cz * cz));
            var (nx, nz) = magnitude > 1e-9 ? (cx / magnitude, cz / magnitude) : (side, 0d);
            (dx, dz) = (nz, -nx);
            (ux, uz) = (nx * ((combined / step) - magnitude), nz * ((combined / step) - magnitude));
        }

        return new Plane(vx + (share * ux), vz + (share * uz), dx, dz);
    }

    /// <summary>
    /// The velocity closest to the preferred one inside the speed disc and every half plane. False when there is none;
    /// the result is then the one whose worst excess is least.
    /// </summary>
    public static bool Solve(List<Plane> lines, double speed, double px, double pz, out double x, out double z, List<Plane> spare)
    {
        var square = (px * px) + (pz * pz);
        (x, z) = square > speed * speed ? (px * speed / Math.Sqrt(square), pz * speed / Math.Sqrt(square)) : (px, pz);
        var failed = Program(lines, speed, px, pz, false, ref x, ref z);
        if (failed == lines.Count)
        {
            return true;
        }

        // Relax: move the worst excess down line by line, keeping the earlier ones no worse than it.
        var distance = 0.0;
        for (var i = failed; i < lines.Count; i++)
        {
            if (lines[i].Excess(x, z) <= distance)
            {
                continue;
            }

            spare.Clear();
            for (var j = 0; j < i; j++)
            {
                var (a, b) = (lines[i], lines[j]);
                var det = (a.Dx * b.Dz) - (a.Dz * b.Dx);
                double qx, qz;
                if (Math.Abs(det) <= 1e-9)
                {
                    if ((a.Dx * b.Dx) + (a.Dz * b.Dz) > 0)
                    {
                        continue;
                    }

                    (qx, qz) = (0.5 * (a.Px + b.Px), 0.5 * (a.Pz + b.Pz));
                }
                else
                {
                    var t = ((b.Dx * (a.Pz - b.Pz)) - (b.Dz * (a.Px - b.Px))) / det;
                    (qx, qz) = (a.Px + (t * a.Dx), a.Pz + (t * a.Dz));
                }

                double ex = b.Dx - a.Dx, ez = b.Dz - a.Dz;
                var length = Math.Sqrt((ex * ex) + (ez * ez));
                spare.Add(new Plane(qx, qz, ex / length, ez / length));
            }

            var (kx, kz) = (x, z);
            if (Program(spare, speed, -lines[i].Dz, lines[i].Dx, true, ref x, ref z) < spare.Count)
            {
                (x, z) = (kx, kz);
            }

            distance = lines[i].Excess(x, z);
        }

        return false;
    }

    /// <summary>Takes the planes one at a time; the count of those satisfied before one could not be.</summary>
    private static int Program(List<Plane> lines, double speed, double px, double pz, bool direction, ref double x, ref double z)
    {
        if (direction)
        {
            (x, z) = (px * speed, pz * speed);
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Excess(x, z) <= 1e-9)
            {
                continue;
            }

            var line = lines[i];
            var dot = (line.Px * line.Dx) + (line.Pz * line.Dz);
            var discriminant = (dot * dot) + (speed * speed) - ((line.Px * line.Px) + (line.Pz * line.Pz));
            if (discriminant < 0)
            {
                return i;
            }

            var root = Math.Sqrt(discriminant);
            double low = -dot - root, high = -dot + root;
            for (var j = 0; j < i; j++)
            {
                var other = lines[j];
                var denominator = (line.Dx * other.Dz) - (line.Dz * other.Dx);
                var numerator = (other.Dx * (line.Pz - other.Pz)) - (other.Dz * (line.Px - other.Px));
                if (Math.Abs(denominator) <= 1e-9)
                {
                    if (numerator < 0)
                    {
                        return i;
                    }

                    continue;
                }

                var t = numerator / denominator;
                if (denominator >= 0)
                {
                    high = Math.Min(high, t);
                }
                else
                {
                    low = Math.Max(low, t);
                }

                if (low > high)
                {
                    return i;
                }
            }

            var at = direction
                ? (px * line.Dx) + (pz * line.Dz) > 0 ? high : low
                : Math.Clamp((line.Dx * (px - line.Px)) + (line.Dz * (pz - line.Pz)), low, high);
            (x, z) = (line.Px + (at * line.Dx), line.Pz + (at * line.Dz));
        }

        return lines.Count;
    }
}
