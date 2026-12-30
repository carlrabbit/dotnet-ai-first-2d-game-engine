namespace Engine.Navigation.Tests;

/// <summary>
/// Free space from first principles: authored shells, holes and restriction rectangles, and every occupied
/// cell of every structural mask as its own rotated rectangle. No polygon library takes part.
/// </summary>
internal sealed class Oracle
{
    private readonly List<(double X, double Z)[]> _shells = [];
    private readonly List<(double X, double Z)[]> _blocked = [];

    public Oracle Shell((int X, int Z)[] ring)
    {
        _shells.Add([.. ring.Select(p => ((double)p.X, (double)p.Z))]);
        return this;
    }

    public Oracle Block((int X, int Z)[] ring)
    {
        _blocked.Add([.. ring.Select(p => ((double)p.X, (double)p.Z))]);
        return this;
    }

    /// <summary>A mask given as occupied cells, placed like a body: relative to the baked heading.</summary>
    public Oracle Body(double cell, (int Column, int Row)[] cells, int x, int z, double yaw, double baked = 0)
    {
        var angle = (yaw - baked) * Math.PI / 180;
        var (sin, cos) = (Math.Sin(angle), Math.Cos(angle));
        foreach (var (column, row) in cells)
        {
            var corners = new (double, double)[] { (column, row), (column + 1, row), (column + 1, row + 1), (column, row + 1) };
            _blocked.Add([.. corners.Select(c => (x + (c.Item1 * cell * cos) + (c.Item2 * cell * sin), z + (c.Item2 * cell * cos) - (c.Item1 * cell * sin)))]);
        }

        return this;
    }

    private static bool Inside((double X, double Z)[] ring, double x, double z)
    {
        var inside = false;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            if ((ring[i].Z > z) != (ring[j].Z > z) && x < ring[i].X + ((z - ring[i].Z) / (ring[j].Z - ring[i].Z) * (ring[j].X - ring[i].X)))
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static double Edge((double X, double Z)[] ring, double x, double z)
    {
        var best = double.MaxValue;
        for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
        {
            double dx = ring[i].X - ring[j].X, dz = ring[i].Z - ring[j].Z;
            var t = Math.Clamp((((x - ring[j].X) * dx) + ((z - ring[j].Z) * dz)) / ((dx * dx) + (dz * dz)), 0, 1);
            best = Math.Min(best, Math.Sqrt(Math.Pow(ring[j].X + (t * dx) - x, 2) + Math.Pow(ring[j].Z + (t * dz) - z, 2)));
        }

        return best;
    }

    /// <summary>
    /// Distance to the nearest non free point; negative when the point itself is not free. Shells may overlap
    /// or share edges, so this holds for a single shell or for points away from shared seams.
    /// </summary>
    public double Clearance(double x, double z)
    {
        var shell = _shells.FindIndex(s => Inside(s, x, z));
        if (shell < 0 || _blocked.Any(b => Inside(b, x, z)))
        {
            return -1;
        }

        return Math.Min(
            _shells.Count == 1 ? Edge(_shells[0], x, z) : double.MaxValue,
            _blocked.Count == 0 ? double.MaxValue : _blocked.Min(b => Edge(b, x, z)));
    }

    /// <summary>The least clearance along a segment, sampled every centimetre.</summary>
    public double Sweep(double x0, double z0, double x1, double z1)
    {
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Math.Pow(x1 - x0, 2) + Math.Pow(z1 - z0, 2))));
        var least = double.MaxValue;
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            least = Math.Min(least, Clearance(x0 + ((x1 - x0) * t), z0 + ((z1 - z0) * t)));
        }

        return least;
    }
}
