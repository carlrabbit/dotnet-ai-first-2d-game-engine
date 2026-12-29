using Engine.Simulation;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.Operation.Buffer;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using NetTopologySuite.Triangulate.Polygon;

namespace Engine.Navigation;

/// <summary>
/// Derives a leaf: its free space is the profile's domain around it minus restrictions and structural
/// footprints, shrunk by the clearance and clipped to the leaf; its mesh is that split at material boundaries
/// and triangulated. Everything runs in leaf local centimetres on a fixed precision grid; whatever cannot be verified is
/// refused rather than approximated.
/// </summary>
internal static class MeshBuilder
{
    /// <summary>Extra clearance of the mesh, which covers rounding a mesh point to whole centimetres.</summary>
    public const double Slack = 1.0;

    private const int QuadrantSegments = 4;

    /// <summary>
    /// Arcs for a leaf whose offset did not keep its clearance. The buffer rounds the chords of a turn to a
    /// whole number, so one chord can span one and a half quadrant steps, more than <see cref="MeshRadius"/>
    /// covers; steps a third as long keep that within it.
    /// </summary>
    private const int FineQuadrantSegments = 3 * QuadrantSegments;

    /// <summary>Vertices one triangulated piece aims for: triangulation grows quadratically with them.</summary>
    private const int PieceVertices = 200;

    public static readonly PrecisionModel Precision = new(1000);

    private static readonly GeometryFactory Factory = new();

    /// <summary>The mesh's clearance: offset arcs are chords, so the radius covers their sagitta.</summary>
    public static double MeshRadius(int radius) => (radius + Slack) / Math.Cos(Math.PI / (4 * QuadrantSegments));

    /// <summary>How far outside a leaf geometry still influences it.</summary>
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

    /// <summary>The leaf that could not be derived: unknown, with no components.</summary>
    public static Summary Failed(Box box, int context, long generation, int[] materials, string failure)
    {
        var summary = new Summary { Box = box, Context = context, Generation = generation, Materials = materials, Failure = failure };
        summary.Measure();
        return summary;
    }

    /// <summary>A leaf with no boundary in or near it: all of it, or nothing, without any polygon work.</summary>
    public static Summary Uniform(Box box, int context, long generation, int[] materials, int halo, bool inside)
    {
        double width = box.Width, depth = box.Depth, lo = -halo, hi = width + halo, far = depth + halo;
        var summary = !inside
            ? new Summary { Box = box, Context = context, Generation = generation, Materials = materials }
            : new Summary
            {
                Box = box,
                Context = context,
                Generation = generation,
                Materials = materials,
                Walls = [new Segment(lo, lo, hi, lo), new Segment(hi, lo, hi, far), new Segment(hi, far, lo, far), new Segment(lo, far, lo, lo)],
                Components = [new Component([[0, 0, width, 0, width, depth, 0, depth]])],
                Sides = [[new(0, depth, 0)], [new(0, depth, 0)], [new(0, width, 0)], [new(0, width, 0)]],
            };
        summary.Measure();
        return summary;
    }

    /// <summary>
    /// The connected components of a leaf's free space: the domain around it minus the obstacles, shrunk by the
    /// clearance and clipped to the leaf.
    /// </summary>
    /// <param name="domain">The domain union in world centimetres.</param>
    /// <param name="obstacles">Restrictions and footprints around the leaf, already leaf local.</param>
    public static Summary Summarize(
        Box box, int context, long generation, int[] materials, int radius, Geometry domain, List<Geometry> obstacles)
    {
        try
        {
            return Components(box, context, generation, materials, radius, domain, obstacles);
        }
        catch (Exception exception) when (IsGeometry(exception))
        {
            return Failed(box, context, generation, materials, exception.Message);
        }
    }

    public static bool IsGeometry(Exception exception) =>
        exception is TopologyException or ArgumentException or InvalidOperationException or NotSupportedException;

    private static Summary Components(
        Box box, int context, long generation, int[] materials, int radius, Geometry domain, List<Geometry> obstacles)
    {
        var halo = Halo(radius);
        double width = box.Width, depth = box.Depth;
        var around = Rectangle(box.MinX - halo, box.MinZ - halo, box.MaxX + halo, box.MaxZ + halo);
        var space = Translate(Overlay(domain, around, SpatialFunction.Intersection), -box.MinX, -box.MinZ);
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

        var components = new List<Component>();
        var sides = new List<SideInterval>[] { [], [], [], [] };
        if (!space.IsEmpty)
        {
            var free = Shrink(space, radius, width, depth, QuadrantSegments);
            if (!KeepsClearance(free, walls, radius + (Slack / 2)))
            {
                // Only a failing leaf pays for finer arcs; every other mesh is unchanged.
                free = Shrink(space, radius, width, depth, FineQuadrantSegments);
                if (!KeepsClearance(free, walls, radius + (Slack / 2)))
                {
                    throw new InvalidOperationException("the offset lost its clearance");
                }
            }

            for (var i = 0; i < free.NumGeometries; i++)
            {
                if (free.GetGeometryN(i) is not Polygon { IsEmpty: false } polygon || polygon.Area < 1e-3)
                {
                    continue;
                }

                var rings = new double[1 + polygon.NumInteriorRings][];
                rings[0] = Flatten(polygon.ExteriorRing.CoordinateSequence);
                for (var h = 0; h < polygon.NumInteriorRings; h++)
                {
                    rings[h + 1] = Flatten(polygon.GetInteriorRingN(h).CoordinateSequence);
                }

                Stretches(rings[0], width, depth, components.Count, sides);
                components.Add(new Component(rings));
            }
        }

        var summary = new Summary
        {
            Box = box,
            Context = context,
            Generation = generation,
            Materials = materials,
            Walls = [.. walls],
            Components = [.. components],
            Sides = [.. sides.Select(Joined)],
        };
        summary.Measure();
        return summary;
    }

    private static double[] Flatten(CoordinateSequence ring)
    {
        var flat = new double[(ring.Count - 1) * 2];
        for (var i = 0; i < ring.Count - 1; i++)
        {
            flat[i * 2] = ring.GetX(i);
            flat[(i * 2) + 1] = ring.GetY(i);
        }

        return flat;
    }

    /// <summary>The edges of an outer ring that lie on a leaf side. Holes cannot reach one.</summary>
    private static void Stretches(double[] ring, double width, double depth, int component, List<SideInterval>[] sides)
    {
        const double Near = 0.01;
        for (var i = 0; i < ring.Length; i += 2)
        {
            var j = (i + 2) % ring.Length;
            double ax = ring[i], az = ring[i + 1], bx = ring[j], bz = ring[j + 1];
            var side = Math.Abs(ax) < Near && Math.Abs(bx) < Near ? 0
                : Math.Abs(ax - width) < Near && Math.Abs(bx - width) < Near ? 1
                : Math.Abs(az) < Near && Math.Abs(bz) < Near ? 2
                : Math.Abs(az - depth) < Near && Math.Abs(bz - depth) < Near ? 3
                : -1;
            if (side >= 0)
            {
                var (p, q) = side < 2 ? (az, bz) : (ax, bx);
                sides[side].Add(new SideInterval(Math.Min(p, q), Math.Max(p, q), component));
            }
        }
    }

    /// <summary>Ordered, with the pieces of one component that a vertex merely divides joined.</summary>
    private static SideInterval[] Joined(List<SideInterval> pieces)
    {
        var joined = new List<SideInterval>(pieces.Count);
        foreach (var piece in pieces.OrderBy(p => p.Lo))
        {
            if (joined.Count != 0 && joined[^1].Component == piece.Component && piece.Lo - joined[^1].Hi < 0.01)
            {
                joined[^1] = joined[^1] with { Hi = Math.Max(joined[^1].Hi, piece.Hi) };
            }
            else
            {
                joined.Add(piece);
            }
        }

        return [.. joined];
    }

    /// <summary>
    /// Triangulates a summary's components, split at material boundaries. Throws what <see cref="IsGeometry"/>
    /// accepts when the polygons cannot be covered.
    /// </summary>
    public static DetailMesh Detail(Summary summary, ReadOnlySpan<TerrainRect> materials)
    {
        var polygons = new Polygon[summary.Components.Length];
        for (var c = 0; c < polygons.Length; c++)
        {
            var rings = summary.Components[c].Rings;
            polygons[c] = Factory.CreatePolygon(Ring(rings[0]), [.. rings.Skip(1).Select(Ring)]);
        }

        Geometry free = polygons.Length == 1 ? polygons[0] : Factory.CreateMultiPolygon(polygons);
        var box = summary.Box;
        double width = box.Width, depth = box.Depth;
        var vx = new List<double>();
        var vz = new List<double>();
        var material = new List<int>();

        // One piece per material keeps every triangle of one cost and speed.
        var byMaterial = new SortedDictionary<int, List<Geometry>>();
        foreach (var index in summary.Materials)
        {
            var rect = materials[index];
            if (rect.MaxX > box.MinX && rect.MinX < box.MaxX && rect.MaxZ > box.MinZ && rect.MinZ < box.MaxZ)
            {
                if (!byMaterial.TryGetValue(rect.Value, out var list))
                {
                    byMaterial.Add(rect.Value, list = []);
                }

                list.Add(Rectangle(
                    Math.Max(0, rect.MinX - box.MinX), Math.Max(0, rect.MinZ - box.MinZ),
                    Math.Min(width, rect.MaxX - box.MinX), Math.Min(depth, rect.MaxZ - box.MinZ)));
            }
        }

        var rest = free;
        foreach (var (value, rects) in byMaterial)
        {
            var area = Union(rects);
            Pieces(Overlay(free, area, SpatialFunction.Intersection), 0, 0, width, depth, value, vx, vz, material);
            rest = Overlay(rest, area, SpatialFunction.Difference);
        }

        Pieces(rest, 0, 0, width, depth, -1, vx, vz, material);
        Connect(vx, vz, material, width, depth, out var first, out var links);
        var mesh = new DetailMesh
        {
            Width = width, Depth = depth, Vx = [.. vx], Vz = [.. vz], Material = [.. material], First = first, Links = links,
        };
        mesh.Index();
        return mesh;

        static LinearRing Ring(double[] flat)
        {
            var points = new Coordinate[(flat.Length / 2) + 1];
            for (var i = 0; i < points.Length; i++)
            {
                var at = i * 2 % flat.Length;
                points[i] = new Coordinate(flat[at], flat[at + 1]);
            }

            return Factory.CreateLinearRing(points);
        }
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
    private static Geometry Shrink(Geometry space, int radius, double width, double depth, int segments)
    {
        var parameters = new BufferParameters { SimplifyFactor = 0, QuadrantSegments = segments };
        var shrunk = BufferOp.Buffer(space, -MeshRadius(radius), parameters);
        return Overlay(shrunk, Rectangle(0, 0, width, depth), SpatialFunction.Intersection);
    }

    private static bool KeepsClearance(Geometry free, List<Segment> walls, double clearance)
    {
        foreach (var coordinate in free.Coordinates)
        {
            foreach (var w in walls)
            {
                if (Math.Min(w.Ax, w.Bx) - coordinate.X < clearance && coordinate.X - Math.Max(w.Ax, w.Bx) < clearance &&
                    Math.Min(w.Az, w.Bz) - coordinate.Y < clearance && coordinate.Y - Math.Max(w.Az, w.Bz) < clearance &&
                    Geometry2.PointSegment(coordinate.X, coordinate.Y, w.Ax, w.Az, w.Bx, w.Bz) < clearance)
                {
                    return false;
                }
            }
        }

        return true;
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
        double width,
        double depth,
        out int[] first,
        out Link[] links)
    {
        const double Near = 0.01;
        var Grid = Math.Clamp((int)Math.Sqrt(vx.Count), 8, 128);
        var edges = vx.Count;
        var cells = new Dictionary<int, List<int>>();
        int Cell(double v, double size) => Math.Clamp((int)(v / size * Grid), 0, Grid - 1);

        (int X0, int Z0, int X1, int Z1) Range(int e)
        {
            var b = (e - (e % 3)) + ((e + 1) % 3);
            return (
                Cell(Math.Min(vx[e], vx[b]) - Near, width), Cell(Math.Min(vz[e], vz[b]) - Near, depth),
                Cell(Math.Max(vx[e], vx[b]) + Near, width), Cell(Math.Max(vz[e], vz[b]) + Near, depth));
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
            }
        }

        first[^1] = found.Count;
        links = [.. found];
    }
}
