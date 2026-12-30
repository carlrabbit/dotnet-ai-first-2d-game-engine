namespace Engine.Navigation;

/// <summary>A way from a triangle to a neighbour.</summary>
/// <param name="Rx">Right end as seen leaving the triangle, leaf local.</param>
internal readonly record struct Link(int To, double Rx, double Rz, double Lx, double Lz);

internal readonly record struct Segment(double Ax, double Az, double Bx, double Bz);

/// <summary>
/// The triangles of one leaf, in coordinates local to its least corner. It is immutable, derived from the
/// leaf's components and dropped when nothing needs it.
/// </summary>
internal sealed class DetailMesh
{
    private const int Cells = 16;

    private int[] _cellStart = [];
    private int[] _cellItems = [];

    public required double Width { get; init; }

    public required double Depth { get; init; }

    public required double[] Vx { get; init; }

    public required double[] Vz { get; init; }

    /// <summary>Material index per triangle, -1 where none is declared.</summary>
    public required int[] Material { get; init; }

    public required int[] First { get; init; }

    public required Link[] Links { get; init; }

    public int Triangles => Material.Length;

    /// <summary>Approximate retained size, fixed when the mesh is indexed.</summary>
    public long Bytes { get; private set; }

    /// <summary>Completes a derived mesh: its size, and a grid over the triangles of a busy one.</summary>
    public void Index()
    {
        if (Triangles > 48)
        {
            Grid();
        }

        Bytes = ((long)Vx.Length * 16) + (Material.Length * 4L) + (First.Length * 4L) + (Links.Length * 40L) +
            (_cellStart.Length * 4L) + (_cellItems.Length * 4L) + 192;
    }

    private void Grid()
    {
        var lists = new List<int>[Cells * Cells];
        for (var t = 0; t < Triangles; t++)
        {
            var i = t * 3;
            var x0 = Cell(Math.Min(Vx[i], Math.Min(Vx[i + 1], Vx[i + 2])), Width);
            var x1 = Cell(Math.Max(Vx[i], Math.Max(Vx[i + 1], Vx[i + 2])), Width);
            var z0 = Cell(Math.Min(Vz[i], Math.Min(Vz[i + 1], Vz[i + 2])), Depth);
            var z1 = Cell(Math.Max(Vz[i], Math.Max(Vz[i + 1], Vz[i + 2])), Depth);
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

    private static int Cell(double local, double size) => Math.Clamp((int)(local / size * Cells), 0, Cells - 1);

    /// <summary>The nearest triangle within a distance of a local point, or -1.</summary>
    public int Locate(double x, double z, double tolerance)
    {
        var best = -1;
        var distance = double.MaxValue;
        if (_cellStart.Length == 0)
        {
            for (var t = 0; t < Triangles; t++)
            {
                Consider(t, x, z, ref best, ref distance);
            }
        }
        else
        {
            for (var cz = Cell(z - tolerance, Depth); cz <= Cell(z + tolerance, Depth); cz++)
            {
                for (var cx = Cell(x - tolerance, Width); cx <= Cell(x + tolerance, Width); cx++)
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
}

/// <summary>Planar distances in double precision.</summary>
internal static class Geometry2
{
    public static double Distance(double ax, double az, double bx, double bz) =>
        Math.Sqrt(((bx - ax) * (bx - ax)) + ((bz - az) * (bz - az)));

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

    /// <summary>
    /// The part of the segment from <c>(x, z)</c> along <c>(dx, dz)</c> inside a rectangle, as parameters
    /// narrowing <paramref name="from"/> and <paramref name="to"/>.
    /// </summary>
    public static bool Clip(
        double x, double z, double dx, double dz, double minX, double minZ, double maxX, double maxZ, ref double from, ref double to) =>
        Edge(-dx, x - minX, ref from, ref to) && Edge(dx, maxX - x, ref from, ref to) &&
        Edge(-dz, z - minZ, ref from, ref to) && Edge(dz, maxZ - z, ref from, ref to);

    private static bool Edge(double direction, double distance, ref double from, ref double to)
    {
        if (direction == 0)
        {
            return distance >= 0;
        }

        var t = distance / direction;
        if (direction < 0)
        {
            from = Math.Max(from, t);
        }
        else
        {
            to = Math.Min(to, t);
        }

        return from <= to;
    }

    private static double Cross(double ax, double az, double bx, double bz, double px, double pz) =>
        ((bx - ax) * (pz - az)) - ((bz - az) * (px - ax));
}
