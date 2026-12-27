namespace Engine.Navigation;

/// <summary>A way out of a triangle: to a neighbour, or to whatever adjoins the region on a side.</summary>
/// <param name="To">Neighbour triangle, or <c>-1 - side</c> for a region border (west, east, south, north).</param>
/// <param name="Rx">Right end as seen leaving the triangle, region local.</param>
internal readonly record struct Link(int To, double Rx, double Rz, double Lx, double Lz);

/// <summary>A stretch of a region side covered by one triangle, along Z for west and east, X otherwise.</summary>
internal readonly record struct Border(int Triangle, double Lo, double Hi);

internal readonly record struct Segment(double Ax, double Az, double Bx, double Bz);

/// <summary>
/// The derived mesh of one square region of one context for one geometry. Coordinates are local to the
/// region's least corner. It is immutable; a change replaces it under a new revision.
/// </summary>
internal sealed class Region
{
    private const int Cells = 16;

    private int[] _cellStart = [];
    private int[] _cellItems = [];

    public required double OriginX { get; init; }

    public required double OriginZ { get; init; }

    public required double Size { get; init; }

    /// <summary>Unique per derivation; identifies this instance within one search.</summary>
    public required long Revision { get; init; }

    /// <summary>When it was last asked for, to choose what to drop. Written under the cache's lock.</summary>
    public long LastUsed { get; set; }

    public int Context { get; init; }

    /// <summary>Why it could not be derived; such a region has no triangles.</summary>
    public string? Failure { get; init; }

    public double[] Vx { get; init; } = [];

    public double[] Vz { get; init; } = [];

    /// <summary>Material index per triangle, -1 where none is declared.</summary>
    public int[] Material { get; init; } = [];

    public int[] First { get; init; } = [0];

    public Link[] Links { get; init; } = [];

    public Border[][] Sides { get; init; } = [[], [], [], []];

    /// <summary>Boundary of the unshrunk free space around the region, for exact clearance tests.</summary>
    public Segment[] Walls { get; init; } = [];

    public int Triangles => Material.Length;

    /// <summary>Approximate retained size, fixed when the region is indexed.</summary>
    public long Bytes { get; private set; }

    /// <summary>Completes a derived region: its size, and a grid over the triangles of a busy one.</summary>
    public void Index()
    {
        if (Triangles > 48)
        {
            Grid();
        }

        Bytes = ((long)Vx.Length * 16) + (Material.Length * 4L) + (First.Length * 4L) + (Links.Length * 40L) +
            (Sides.Sum(s => (long)s.Length) * 24) + (Walls.Length * 32L) + (_cellStart.Length * 4L) + (_cellItems.Length * 4L) +
            (Failure?.Length * 2L ?? 0) + 256;
    }

    private void Grid()
    {

        var lists = new List<int>[Cells * Cells];
        for (var t = 0; t < Triangles; t++)
        {
            var i = t * 3;
            var x0 = Cell(Math.Min(Vx[i], Math.Min(Vx[i + 1], Vx[i + 2])));
            var x1 = Cell(Math.Max(Vx[i], Math.Max(Vx[i + 1], Vx[i + 2])));
            var z0 = Cell(Math.Min(Vz[i], Math.Min(Vz[i + 1], Vz[i + 2])));
            var z1 = Cell(Math.Max(Vz[i], Math.Max(Vz[i + 1], Vz[i + 2])));
            for (var z = z0; z <= z1; z++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    (lists[(z * Cells) + x] ??= []).Add(t);
                }
            }
        }

        _cellStart = new int[(Cells * Cells) + 1];
        var items = new List<int>();
        for (var c = 0; c < lists.Length; c++)
        {
            _cellStart[c] = items.Count;
            items.AddRange(lists[c] ?? []);
        }

        _cellStart[^1] = items.Count;
        _cellItems = [.. items];
    }

    private int Cell(double local) => Math.Clamp((int)(local / Size * Cells), 0, Cells - 1);

    /// <summary>The nearest triangle within a distance of a local point, or -1.</summary>
    public int Locate(double x, double z, double tolerance, out double distance)
    {
        var best = -1;
        distance = double.MaxValue;
        if (_cellStart.Length == 0)
        {
            for (var t = 0; t < Triangles; t++)
            {
                Consider(t, x, z, ref best, ref distance);
            }
        }
        else
        {
            for (var cz = Cell(z - tolerance); cz <= Cell(z + tolerance); cz++)
            {
                for (var cx = Cell(x - tolerance); cx <= Cell(x + tolerance); cx++)
                {
                    var c = (cz * Cells) + cx;
                    for (var i = _cellStart[c]; i < _cellStart[c + 1]; i++)
                    {
                        Consider(_cellItems[i], x, z, ref best, ref distance);
                    }
                }
            }
        }

        return distance <= tolerance ? best : -1;
    }

    private void Consider(int t, double x, double z, ref int best, ref double distance)
    {
        var i = t * 3;
        var inside = true;
        var near = double.MaxValue;
        for (var e = 0; e < 3; e++)
        {
            int a = i + e, b = i + ((e + 1) % 3);
            inside &= ((Vx[b] - Vx[a]) * (z - Vz[a])) - ((Vz[b] - Vz[a]) * (x - Vx[a])) >= 0;
            near = Math.Min(near, Geometry2.PointSegment(x, z, Vx[a], Vz[a], Vx[b], Vz[b]));
        }

        var d = inside ? 0 : near;
        if (d < distance)
        {
            (best, distance) = (t, d);
        }
    }

    /// <summary>
    /// Whether the local segment keeps <paramref name="radius"/> from every wall and starts inside free
    /// space. Without crossing a wall, all of it then stays inside.
    /// </summary>
    public bool IsClear(double ax, double az, double bx, double bz, double radius)
    {
        var inside = false;
        var minX = Math.Min(ax, bx) - radius;
        var maxX = Math.Max(ax, bx) + radius;
        var minZ = Math.Min(az, bz) - radius;
        var maxZ = Math.Max(az, bz) + radius;
        foreach (ref readonly var w in Walls.AsSpan())
        {
            if ((w.Az > az) != (w.Bz > az) && ax < w.Ax + ((az - w.Az) / (w.Bz - w.Az) * (w.Bx - w.Ax)))
            {
                inside = !inside;
            }

            if (Math.Max(w.Ax, w.Bx) < minX || Math.Min(w.Ax, w.Bx) > maxX || Math.Max(w.Az, w.Bz) < minZ || Math.Min(w.Az, w.Bz) > maxZ)
            {
                continue;
            }

            if (Geometry2.SegmentSegment(ax, az, bx, bz, w.Ax, w.Az, w.Bx, w.Bz) < radius - 1e-6)
            {
                return false;
            }
        }

        return inside;
    }
}

/// <summary>Planar distances in double precision.</summary>
internal static class Geometry2
{
    public static double PointSegment(double px, double pz, double ax, double az, double bx, double bz)
    {
        double dx = bx - ax, dz = bz - az;
        var length = (dx * dx) + (dz * dz);
        var t = length > 0 ? Math.Clamp((((px - ax) * dx) + ((pz - az) * dz)) / length, 0, 1) : 0;
        double ex = ax + (t * dx) - px, ez = az + (t * dz) - pz;
        return Math.Sqrt((ex * ex) + (ez * ez));
    }

    public static double SegmentSegment(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz)
    {
        var d1 = Cross(ax, az, bx, bz, cx, cz);
        var d2 = Cross(ax, az, bx, bz, dx, dz);
        var d3 = Cross(cx, cz, dx, dz, ax, az);
        var d4 = Cross(cx, cz, dx, dz, bx, bz);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
        {
            return 0;
        }

        return Math.Min(
            Math.Min(PointSegment(cx, cz, ax, az, bx, bz), PointSegment(dx, dz, ax, az, bx, bz)),
            Math.Min(PointSegment(ax, az, cx, cz, dx, dz), PointSegment(bx, bz, cx, cz, dx, dz)));
    }

    private static double Cross(double ax, double az, double bx, double bz, double px, double pz) =>
        ((bx - ax) * (pz - az)) - ((bz - az) * (px - ax));
}
