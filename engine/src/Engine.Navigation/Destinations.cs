using Engine.Simulation;

namespace Engine.Navigation;

public enum DestinationShape : byte
{
    Point,
    Disc,
    Rectangle,

    /// <summary>A composed <see cref="DestinationArea"/>: polygons and alternative parts.</summary>
    Area,
}

/// <summary>
/// The acceptable arrival geometry of a movement intention, in whole centimetres. An actor has arrived when its
/// committed reference position lies in it, boundary included; nothing is said about its body, about capacity or
/// about whether the game may act there. With a <see cref="Target"/> the coordinates are in that body's frame:
/// turned by its yaw and moved to its position, as committed.
/// </summary>
public readonly record struct NavDestination : ISaveTranslated
{
    /// <summary>Largest magnitude of a coordinate or radius.</summary>
    public const int Limit = 1_000_000_000;

    public DestinationShape Shape { get; init; }

    /// <summary>Required in the world frame. With a target, default means the target's one context.</summary>
    public TerrainContextId Context { get; init; }

    public EntityId Target { get; init; }

    /// <summary>The point, the disc's centre, the rectangle's least corner or the area's offset.</summary>
    public int X { get; init; }

    public int Z { get; init; }

    /// <summary>The rectangle's greatest corner.</summary>
    public int MaxX { get; init; }

    public int MaxZ { get; init; }

    /// <summary>The disc's radius, or the index of the composed area.</summary>
    public int Value { get; init; }

    public static NavDestination At(NavPoint point) => new() { Context = point.Context, X = point.X, Z = point.Z };

    public static NavDestination Disc(NavPoint centre, int radius) =>
        new() { Shape = DestinationShape.Disc, Context = centre.Context, X = centre.X, Z = centre.Z, Value = radius };

    public static NavDestination Rectangle(TerrainContextId context, int minX, int minZ, int maxX, int maxZ) =>
        new() { Shape = DestinationShape.Rectangle, Context = context, X = minX, Z = minZ, MaxX = maxX, MaxZ = maxZ };

    /// <summary>A composed area, see <see cref="NavigationService.Area"/>.</summary>
    public static NavDestination Region(TerrainContextId context, int area, int offsetX = 0, int offsetZ = 0) =>
        new() { Shape = DestinationShape.Area, Context = context, Value = area, X = offsetX, Z = offsetZ };

    /// <summary>The same geometry in the frame of a body; its context follows the body unless one is named.</summary>
    public NavDestination RelativeTo(EntityId target, TerrainContextId context = default) =>
        this with { Target = target, Context = context };

    public static implicit operator NavDestination(NavPoint point) => At(point);
}

/// <summary>One part of a composed area: a disc, or a simple polygon of up to 64 corners.</summary>
public sealed class AreaPart
{
    internal AreaPart(double[] points, int radius) => (Points, Radius) = (points, radius);

    internal double[] Points { get; }

    internal int Radius { get; }

    public static AreaPart Disc(int x, int z, int radius)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        return new([Check(x), Check(z)], Check(radius));
    }

    public static AreaPart Rectangle(int minX, int minZ, int maxX, int maxZ)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minX, maxX);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minZ, maxZ);
        return Polygon((minX, minZ), (maxX, minZ), (maxX, maxZ), (minX, maxZ));
    }

    public static AreaPart Polygon(params ReadOnlySpan<(int X, int Z)> corners)
    {
        if (corners.Length is < 3 or > ResolvedDestination.MaxCorners)
        {
            throw new SimulationException("navigation.invalid", "A polygon has 3 to 64 corners.");
        }

        var points = new double[corners.Length * 2];
        for (var i = 0; i < corners.Length; i++)
        {
            (points[2 * i], points[(2 * i) + 1]) = (Check(corners[i].X), Check(corners[i].Z));
        }

        return new(points, 0);
    }

    private static int Check(int value) => value is >= -NavDestination.Limit and <= NavDestination.Limit
        ? value
        : throw new SimulationException("navigation.invalid", "A destination coordinate is out of range.");
}

/// <summary>Immutable reusable geometry: a position in any one of its parts is acceptable.</summary>
public sealed class DestinationArea
{
    public DestinationArea(string name, params AreaPart[] parts)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (parts is null || parts.Length == 0)
        {
            throw new SimulationException("navigation.invalid", $"area '{name}' has no parts");
        }

        (Name, Parts) = (name, [.. parts]);
    }

    public string Name { get; }

    public IReadOnlyList<AreaPart> Parts { get; }
}

/// <summary>
/// A destination placed in the world from committed state: the one containment and distance navigation, arrival
/// and game feasibility share. A value; holding it allocates nothing.
/// </summary>
public readonly struct ResolvedDestination
{
    public const int MaxCorners = 64;
    private const double Edge = 1e-6;

    private readonly IReadOnlyList<AreaPart>? _parts;
    private readonly NavDestination _source;
    private readonly double _sin;
    private readonly double _cos;
    private readonly double _x;
    private readonly double _z;

    internal ResolvedDestination(
        in NavDestination source, IReadOnlyList<AreaPart>? parts, TerrainContextId context, double sin, double cos, double x, double z)
    {
        (_source, _parts, Context, _sin, _cos, _x, _z) = (source, parts, context, sin, cos, x, z);
    }

    public TerrainContextId Context { get; }

    /// <summary>The descriptor this was placed from.</summary>
    public NavDestination Source => _source;

    public DestinationShape Shape => _source.Shape;

    /// <summary>An exact point of the world frame keeps point semantics.</summary>
    public bool IsPoint => _source.Shape == DestinationShape.Point;

    internal int Parts => _parts?.Count ?? 1;

    /// <summary>
    /// Writes one part's world corners and returns their count; <paramref name="radius"/> is how far from them the
    /// part reaches.
    /// </summary>
    internal int Part(int index, Span<double> points, out double radius)
    {
        int count;
        radius = 0;
        var s = _source;
        if (_parts is { } parts)
        {
            var part = parts[index];
            radius = part.Radius;
            count = part.Points.Length / 2;
            for (var i = 0; i < count; i++)
            {
                Place(part.Points[2 * i] + s.X, part.Points[(2 * i) + 1] + s.Z, points, i);
            }
        }
        else if (s.Shape == DestinationShape.Rectangle)
        {
            count = 4;
            Place(s.X, s.Z, points, 0);
            Place(s.MaxX, s.Z, points, 1);
            Place(s.MaxX, s.MaxZ, points, 2);
            Place(s.X, s.MaxZ, points, 3);
        }
        else
        {
            count = 1;
            radius = s.Shape == DestinationShape.Disc ? s.Value : 0;
            Place(s.X, s.Z, points, 0);
        }

        return count;
    }

    private void Place(double x, double z, Span<double> into, int at)
    {
        var (rx, rz) = SpatialGeometry.Rotate((_sin, _cos), x, z);
        (into[2 * at], into[(2 * at) + 1]) = (rx + _x, rz + _z);
    }

    public bool Contains(double x, double z) => Distance(x, z) <= Edge;

    /// <summary>Distance to the nearest acceptable position; zero inside.</summary>
    public double Distance(double x, double z) => Closest(x, z).Distance;

    /// <summary>The acceptable position nearest to a point, and how far it is.</summary>
    public (double X, double Z, double Distance) Closest(double x, double z)
    {
        // Points and discs are the common shapes and need no corners.
        if (_parts is null && _source.Shape is DestinationShape.Point or DestinationShape.Disc)
        {
            var (cx, cz) = SpatialGeometry.Rotate((_sin, _cos), _source.X, _source.Z);
            (cx, cz) = (cx + _x, cz + _z);
            double reach = _source.Shape == DestinationShape.Disc ? _source.Value : 0;
            var away = Math.Sqrt(((x - cx) * (x - cx)) + ((z - cz) * (z - cz)));
            return away <= reach + Edge ? (x, z, 0) : (cx + ((x - cx) * reach / away), cz + ((z - cz) * reach / away), away - reach);
        }

        Span<double> points = stackalloc double[MaxCorners * 2];
        var (bestX, bestZ, best) = (x, z, double.MaxValue);
        for (var p = 0; p < Parts; p++)
        {
            var count = Part(p, points, out var radius);
            var (nx, nz, distance) = Nearest(points[..(count * 2)], x, z);
            if (distance <= radius + Edge)
            {
                return (x, z, 0);
            }

            var beyond = distance - radius;
            if (beyond < best)
            {
                var t = radius / distance;
                (bestX, bestZ, best) = (nx + ((x - nx) * t), nz + ((z - nz) * t), beyond);
            }
        }

        return (bestX, bestZ, best);
    }

    /// <summary>The nearest point of a polygon, a segment or a point; inside a polygon the point itself.</summary>
    private static (double X, double Z, double Distance) Nearest(ReadOnlySpan<double> points, double x, double z)
    {
        var inside = false;
        var (bx, bz, best) = (points[0], points[1], double.MaxValue);
        for (var i = 0; i < points.Length; i += 2)
        {
            var j = (i + 2) % points.Length;
            double ax = points[i], az = points[i + 1], ex = points[j] - ax, ez = points[j + 1] - az;
            var length = (ex * ex) + (ez * ez);
            var t = length > 0 ? Math.Clamp((((x - ax) * ex) + ((z - az) * ez)) / length, 0, 1) : 0;
            double px = ax + (ex * t), pz = az + (ez * t);
            var d = Math.Sqrt(((x - px) * (x - px)) + ((z - pz) * (z - pz)));
            if (d < best)
            {
                (bx, bz, best) = (px, pz, d);
            }

            if (points.Length >= 6 && (az > z) != (points[j + 1] > z) && x < ax + ((z - az) / ez * ex))
            {
                inside = !inside;
            }
        }

        return inside ? (x, z, 0) : (bx, bz, best);
    }

    /// <summary>A box around every acceptable position.</summary>
    public (double MinX, double MinZ, double MaxX, double MaxZ) Bounds()
    {
        Span<double> points = stackalloc double[MaxCorners * 2];
        var (minX, minZ, maxX, maxZ) = (double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
        for (var p = 0; p < Parts; p++)
        {
            var count = Part(p, points, out var radius);
            for (var i = 0; i < count; i++)
            {
                minX = Math.Min(minX, points[2 * i] - radius);
                minZ = Math.Min(minZ, points[(2 * i) + 1] - radius);
                maxX = Math.Max(maxX, points[2 * i] + radius);
                maxZ = Math.Max(maxZ, points[(2 * i) + 1] + radius);
            }
        }

        return (minX, minZ, maxX, maxZ);
    }

    /// <summary>
    /// The first stretch of a segment's parameter, from 0 to 1, at which it is in a part; 2 when it never is.
    /// </summary>
    internal double Entry(double ax, double az, double bx, double bz)
    {
        if (Contains(ax, az))
        {
            return 0;
        }

        Span<double> points = stackalloc double[MaxCorners * 2];
        double dx = bx - ax, dz = bz - az, first = 2;
        for (var p = 0; p < Parts; p++)
        {
            var count = Part(p, points, out var radius);
            if (radius > 0 && count == 1)
            {
                double ox = ax - points[0], oz = az - points[1];
                double a = (dx * dx) + (dz * dz), b = 2 * ((ox * dx) + (oz * dz)), c = (ox * ox) + (oz * oz) - (radius * radius);
                var root = (b * b) - (4 * a * c);
                if (a > 0 && root >= 0 && (-b - Math.Sqrt(root)) / (2 * a) is var t and >= 0 and <= 1)
                {
                    first = Math.Min(first, t);
                }

                continue;
            }

            for (var i = 0; i < count * 2 && count > 1; i += 2)
            {
                var j = (i + 2) % (count * 2);
                double ex = points[j] - points[i], ez = points[j + 1] - points[i + 1];
                var denominator = (dx * ez) - (dz * ex);
                if (Math.Abs(denominator) < 1e-12)
                {
                    continue;
                }

                var t = (((points[i] - ax) * ez) - ((points[i + 1] - az) * ex)) / denominator;
                var u = (((points[i] - ax) * dz) - ((points[i + 1] - az) * dx)) / denominator;
                if (t is >= 0 and <= 1 && u is >= -1e-9 and <= 1 + 1e-9)
                {
                    first = Math.Min(first, t);
                }
            }
        }

        // A segment that ends inside without a crossing found still arrives at its end.
        return first > 1 && Contains(bx, bz) ? 1 : first;
    }
}
