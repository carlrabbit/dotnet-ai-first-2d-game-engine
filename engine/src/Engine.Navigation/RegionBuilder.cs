using Engine.Simulation;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Operation.Buffer;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using NetTopologySuite.Triangulate.Polygon;

namespace Engine.Navigation;

/// <summary>
/// Derives one region: free space is the profile's domain around the region minus restrictions and structural
/// footprints, shrunk by the clearance, clipped to the region, split at material boundaries and triangulated.
/// Everything runs in region local centimetres on a fixed precision grid; whatever cannot be verified is
/// refused rather than approximated.
/// </summary>
internal static class RegionBuilder
{
    /// <summary>Extra clearance of the mesh, which covers rounding a mesh point to whole centimetres.</summary>
    public const double Slack = 1.0;

    private const int QuadrantSegments = 4;

    /// <summary>Vertices one triangulated piece aims for: triangulation grows quadratically with them.</summary>
    private const int PieceVertices = 200;

    public static readonly PrecisionModel Precision = new(1000);

    private static readonly GeometryFactory Factory = new();

    /// <summary>The mesh's clearance: offset arcs are chords, so the radius covers their sagitta.</summary>
    public static double MeshRadius(int radius) => (radius + Slack) / Math.Cos(Math.PI / (4 * QuadrantSegments));

    /// <summary>How far outside a region geometry still influences it.</summary>
    public static int Halo(int radius) => (int)Math.Ceiling(MeshRadius(radius)) + 100;

    public static Geometry Rectangle(double minX, double minZ, double maxX, double maxZ) => Factory.CreatePolygon(
    [
        new Coordinate(minX, minZ), new Coordinate(maxX, minZ), new Coordinate(maxX, maxZ),
        new Coordinate(minX, maxZ), new Coordinate(minX, minZ),
    ]);

    public static Geometry Polygon(NavigationPolygon polygon)
    {
        static LinearRing Ring(IReadOnlyList<TerrainPoint> points) => Factory.CreateLinearRing(
            [.. points.Select(p => new Coordinate(p.X, p.Z)), new Coordinate(points[0].X, points[0].Z)]);
        return Factory.CreatePolygon(Ring(polygon.Outer), [.. polygon.Holes.Select(Ring)]);
    }

    public static Geometry Union(IReadOnlyCollection<Geometry> parts) =>
        parts.Count == 0 ? Factory.CreatePolygon() : OverlayNGRobust.Union(parts);

    /// <summary>The exact occupied area of a ground map in its local centimetres: unit cells joined by rows.</summary>
    public static Geometry Contour(GroundMask mask)
    {
        var cell = mask.CellCentimeters;
        var runs = new List<Geometry>();
        for (var row = mask.MinRow; row <= mask.MaxRow; row++)
        {
            for (var column = mask.MinColumn; column <= mask.MaxColumn; column++)
            {
                if (!mask.IsSet(column, row))
                {
                    continue;
                }

                var end = column;
                while (mask.IsSet(end + 1, row))
                {
                    end++;
                }

                runs.Add(Rectangle(
                    (mask.OffsetX + column) * cell, (mask.OffsetZ + row) * cell,
                    (mask.OffsetX + end + 1) * cell, (mask.OffsetZ + row + 1) * cell));
                column = end;
            }
        }

        return Union(runs);
    }

    public static Geometry Place(Geometry local, double sin, double cos, double x, double z) =>
        new AffineTransformation(cos, sin, x, -sin, cos, z).Transform(local);

    public static Geometry Translate(Geometry geometry, double x, double z) =>
        AffineTransformation.TranslationInstance(x, z).Transform(geometry);

    /// <param name="domain">The domain union in world centimetres.</param>
    /// <param name="obstacles">Restrictions and footprints around the region, already region local.</param>
    public static Region Build(
        long originX,
        long originZ,
        int size,
        int context,
        long revision,
        int radius,
        Geometry domain,
        List<Geometry> obstacles,
        ReadOnlySpan<TerrainRect> materials)
    {
        try
        {
            return Derive(originX, originZ, size, context, revision, radius, domain, obstacles, materials);
        }
        catch (Exception exception) when (exception is TopologyException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var failed = new Region
            {
                OriginX = originX, OriginZ = originZ, Size = size, Context = context, Revision = revision, Failure = exception.Message,
            };
            failed.Index();
            return failed;
        }
    }

    private static Region Derive(
        long originX,
        long originZ,
        int size,
        int context,
        long revision,
        int radius,
        Geometry domain,
        List<Geometry> obstacles,
        ReadOnlySpan<TerrainRect> materials)
    {
        var halo = Halo(radius);
        var around = Rectangle(originX - halo, originZ - halo, originX + size + halo, originZ + size + halo);
        if (obstacles.Count == 0 && !Touches(materials, originX, originZ, size) && domain.Covers(around))
        {
            return Open(originX, originZ, size, context, revision, halo);
        }

        var clipped = Overlay(domain, around, SpatialFunction.Intersection);
        var space = Translate(clipped, -originX, -originZ);
        if (!space.IsEmpty && obstacles.Count != 0)
        {
            space = Overlay(space, Union(obstacles), SpatialFunction.Difference);
        }

        var walls = new List<Segment>();
        foreach (var ring in Rings(space))
        {
            for (var i = 1; i < ring.Count; i++)
            {
                walls.Add(new Segment(ring.GetX(i - 1), ring.GetY(i - 1), ring.GetX(i), ring.GetY(i)));
            }
        }

        var vx = new List<double>();
        var vz = new List<double>();
        var material = new List<int>();
        if (!space.IsEmpty)
        {
            var parameters = new BufferParameters { SimplifyFactor = 0, QuadrantSegments = QuadrantSegments };
            var shrunk = BufferOp.Buffer(space, -MeshRadius(radius), parameters);
            var free = Overlay(shrunk, Rectangle(0, 0, size, size), SpatialFunction.Intersection);
            Verify(free, walls, radius + (Slack / 2));

            // One piece per material keeps every triangle of one cost and speed.
            var byMaterial = new SortedDictionary<int, List<Geometry>>();
            foreach (var rect in materials)
            {
                if (rect.MaxX > originX && rect.MinX < originX + size && rect.MaxZ > originZ && rect.MinZ < originZ + size)
                {
                    if (!byMaterial.TryGetValue(rect.Value, out var list))
                    {
                        byMaterial.Add(rect.Value, list = []);
                    }

                    list.Add(Rectangle(
                        Math.Max(0, rect.MinX - originX), Math.Max(0, rect.MinZ - originZ),
                        Math.Min(size, rect.MaxX - originX), Math.Min(size, rect.MaxZ - originZ)));
                }
            }

            var rest = free;
            foreach (var (value, rects) in byMaterial)
            {
                var area = Union(rects);
                Pieces(Overlay(free, area, SpatialFunction.Intersection), 0, 0, size, size, value, vx, vz, material);
                rest = Overlay(rest, area, SpatialFunction.Difference);
            }

            Pieces(rest, 0, 0, size, size, -1, vx, vz, material);
        }

        Connect(vx, vz, material, size, out var first, out var links, out var sides);
        var result = new Region
        {
            OriginX = originX,
            OriginZ = originZ,
            Size = size,
            Context = context,
            Revision = revision,
            Vx = [.. vx],
            Vz = [.. vz],
            Material = [.. material],
            First = first,
            Links = links,
            Sides = sides,
            Walls = [.. walls],
        };
        result.Index();
        return result;
    }

    private static bool Touches(ReadOnlySpan<TerrainRect> materials, long originX, long originZ, int size)
    {
        foreach (var rect in materials)
        {
            if (rect.MaxX > originX && rect.MinX < originX + size && rect.MaxZ > originZ && rect.MinZ < originZ + size)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A region with nothing in or near it: two triangles, without any polygon work.</summary>
    private static Region Open(long originX, long originZ, int size, int context, long revision, int halo)
    {
        double[] vx = [0, size, size, 0, size, 0];
        double[] vz = [0, 0, size, 0, size, size];
        List<int> material = [-1, -1];
        Connect([.. vx], [.. vz], material, size, out var first, out var links, out var sides);
        double lo = -halo, hi = size + halo;
        var result = new Region
        {
            OriginX = originX,
            OriginZ = originZ,
            Size = size,
            Context = context,
            Revision = revision,
            Vx = vx,
            Vz = vz,
            Material = [.. material],
            First = first,
            Links = links,
            Sides = sides,
            Walls = [new Segment(lo, lo, hi, lo), new Segment(hi, lo, hi, hi), new Segment(hi, hi, lo, hi), new Segment(lo, hi, lo, lo)],
        };
        result.Index();
        return result;
    }

    /// <summary>
    /// Triangulates a busy area as square pieces. Their shared cuts are ordinary portals, found like any
    /// other shared side however either piece subdivided them.
    /// </summary>
    private static void Pieces(Geometry area, double minX, double minZ, double maxX, double maxZ, int material, List<double> vx, List<double> vz, List<int> materials)
    {
        if (area.NumPoints <= PieceVertices || Math.Max(maxX - minX, maxZ - minZ) <= 100)
        {
            Triangulate(area, material, vx, vz, materials);
            return;
        }

        var alongX = maxX - minX >= maxZ - minZ;
        var middle = alongX ? Math.Floor((minX + maxX) / 2) : Math.Floor((minZ + maxZ) / 2);
        var (lowX, lowZ) = alongX ? (middle, maxZ) : (maxX, middle);
        var (highX, highZ) = alongX ? (middle, minZ) : (minX, middle);
        Pieces(Overlay(area, Rectangle(minX, minZ, lowX, lowZ), SpatialFunction.Intersection), minX, minZ, lowX, lowZ, material, vx, vz, materials);
        Pieces(Overlay(area, Rectangle(highX, highZ, maxX, maxZ), SpatialFunction.Intersection), highX, highZ, maxX, maxZ, material, vx, vz, materials);
    }

    private static Geometry Overlay(Geometry a, Geometry b, SpatialFunction function) =>
        OverlayNG.Overlay(a, b, function, Precision);

    private static IEnumerable<CoordinateSequence> Rings(Geometry geometry)
    {
        for (var i = 0; i < geometry.NumGeometries; i++)
        {
            if (geometry.GetGeometryN(i) is Polygon { IsEmpty: false } polygon)
            {
                yield return polygon.ExteriorRing.CoordinateSequence;
                foreach (var hole in polygon.InteriorRings)
                {
                    yield return hole.CoordinateSequence;
                }
            }
        }
    }

    /// <summary>The offset result is checked against its own input, so a degraded fallback cannot pass.</summary>
    private static void Verify(Geometry free, List<Segment> walls, double clearance)
    {
        foreach (var coordinate in free.Coordinates)
        {
            foreach (var w in walls)
            {
                if (Math.Min(w.Ax, w.Bx) - coordinate.X < clearance && coordinate.X - Math.Max(w.Ax, w.Bx) < clearance &&
                    Math.Min(w.Az, w.Bz) - coordinate.Y < clearance && coordinate.Y - Math.Max(w.Az, w.Bz) < clearance &&
                    Geometry2.PointSegment(coordinate.X, coordinate.Y, w.Ax, w.Az, w.Bx, w.Bz) < clearance)
                {
                    throw new InvalidOperationException("the offset lost its clearance");
                }
            }
        }
    }

    private static void Triangulate(Geometry area, int material, List<double> vx, List<double> vz, List<int> materials)
    {
        for (var p = 0; p < area.NumGeometries; p++)
        {
            if (area.GetGeometryN(p) is not Polygon { IsEmpty: false } polygon || polygon.Area < 1e-3)
            {
                continue;
            }

            var triangles = ConstrainedDelaunayTriangulator.Triangulate(polygon);
            var covered = 0.0;
            for (var i = 0; i < triangles.NumGeometries; i++)
            {
                var c = triangles.GetGeometryN(i).Coordinates;
                var twice = ((c[1].X - c[0].X) * (c[2].Y - c[0].Y)) - ((c[1].Y - c[0].Y) * (c[2].X - c[0].X));
                if (Math.Abs(twice) < 1e-6)
                {
                    continue;
                }

                covered += Math.Abs(twice) / 2;
                var (second, third) = twice > 0 ? (c[1], c[2]) : (c[2], c[1]);
                vx.Add(c[0].X);
                vz.Add(c[0].Y);
                vx.Add(second.X);
                vz.Add(second.Y);
                vx.Add(third.X);
                vz.Add(third.Y);
                materials.Add(material);
            }

            if (Math.Abs(covered - polygon.Area) > 1 + (polygon.Area * 1e-6))
            {
                throw new InvalidOperationException("the triangulation does not cover its polygon");
            }
        }
    }

    /// <summary>
    /// Two triangles are adjacent where edges of theirs lie on one line, run against each other and share a
    /// positive length, which also joins unequally subdivided sides. A shared point is no portal.
    /// </summary>
    private static void Connect(
        List<double> vx,
        List<double> vz,
        List<int> material,
        int size,
        out int[] first,
        out Link[] links,
        out Border[][] sides)
    {
        const double Near = 0.01;
        var Grid = Math.Clamp((int)Math.Sqrt(vx.Count), 8, 128);
        var edges = vx.Count;
        var cells = new Dictionary<int, List<int>>();
        int Cell(double v, int size) => Math.Clamp((int)(v / size * Grid), 0, Grid - 1);

        (int X0, int Z0, int X1, int Z1) Range(int e)
        {
            var b = (e - (e % 3)) + ((e + 1) % 3);
            return (
                Cell(Math.Min(vx[e], vx[b]) - Near, size), Cell(Math.Min(vz[e], vz[b]) - Near, size),
                Cell(Math.Max(vx[e], vx[b]) + Near, size), Cell(Math.Max(vz[e], vz[b]) + Near, size));
        }

        for (var e = 0; e < edges; e++)
        {
            var (x0, z0, x1, z1) = Range(e);
            for (var z = z0; z <= z1; z++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    if (!cells.TryGetValue((z * Grid) + x, out var list))
                    {
                        cells.Add((z * Grid) + x, list = []);
                    }

                    list.Add(e);
                }
            }
        }

        var found = new List<Link>();
        var border = new List<Border>[] { [], [], [], [] };
        var candidates = new List<int>();
        var seen = new int[edges];
        first = new int[material.Count + 1];
        for (var t = 0; t < material.Count; t++)
        {
            first[t] = found.Count;
            for (var e = t * 3; e < (t * 3) + 3; e++)
            {
                var b = (t * 3) + ((e + 1) % 3);
                double ax = vx[e], az = vz[e], dx = vx[b] - ax, dz = vz[b] - az;
                var length = Math.Sqrt((dx * dx) + (dz * dz));
                if (length < Near)
                {
                    continue;
                }

                (dx, dz) = (dx / length, dz / length);
                candidates.Clear();
                var (x0, z0, x1, z1) = Range(e);
                for (var z = z0; z <= z1; z++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        foreach (var f in cells[(z * Grid) + x])
                        {
                            if (seen[f] != e + 1)
                            {
                                seen[f] = e + 1;
                                candidates.Add(f);
                            }
                        }
                    }
                }

                candidates.Sort();
                foreach (var f in candidates)
                {
                    var other = f / 3;
                    if (other == t)
                    {
                        continue;
                    }

                    var g = (other * 3) + ((f + 1) % 3);
                    if (Math.Abs((dx * (vz[f] - az)) - (dz * (vx[f] - ax))) > Near ||
                        Math.Abs((dx * (vz[g] - az)) - (dz * (vx[g] - ax))) > Near)
                    {
                        continue;
                    }

                    var from = ((vx[f] - ax) * dx) + ((vz[f] - az) * dz);
                    var to = ((vx[g] - ax) * dx) + ((vz[g] - az) * dz);
                    if (to >= from)
                    {
                        continue;
                    }

                    var lo = Math.Max(0, to);
                    var hi = Math.Min(length, from);
                    if (hi - lo > Near)
                    {
                        // Leaving a counterclockwise triangle, the edge's start is on the right.
                        found.Add(new Link(other, ax + (dx * lo), az + (dz * lo), ax + (dx * hi), az + (dz * hi)));
                    }
                }

                var side = Math.Abs(ax) < Near && Math.Abs(vx[b]) < Near ? 0
                    : Math.Abs(ax - size) < Near && Math.Abs(vx[b] - size) < Near ? 1
                    : Math.Abs(az) < Near && Math.Abs(vz[b]) < Near ? 2
                    : Math.Abs(az - size) < Near && Math.Abs(vz[b] - size) < Near ? 3
                    : -1;
                if (side >= 0)
                {
                    double lo = side < 2 ? Math.Min(az, vz[b]) : Math.Min(ax, vx[b]);
                    double hi = side < 2 ? Math.Max(az, vz[b]) : Math.Max(ax, vx[b]);
                    border[side].Add(new Border(t, lo, hi));
                    found.Add(new Link(-1 - side, ax, az, vx[b], vz[b]));
                }
            }
        }

        first[^1] = found.Count;
        links = [.. found];
        sides = [.. border.Select(s => s.OrderBy(b => b.Lo).ToArray())];
    }
}
