namespace M069.Scratchpad;

/// <summary>DETACHED experimental state. Nothing here is engine code or a proposed API.</summary>
internal enum ResolverKind
{
    /// <summary>A reproduction of MovementStep's circle against circle rules.</summary>
    Conservative,

    /// <summary>Time aligned; a conflicting proposal becomes stationary; the closing participant yields.</summary>
    AlignedStop,

    /// <summary>Time aligned; a conflicting proposal is cut to its safe prefix; the closing participant yields.</summary>
    AlignedClip,

    /// <summary>The milestone's literal seed: the higher identifier stops first, then the other if needed.</summary>
    AlignedStopById,

    /// <summary>AlignedStop, after first trying the motion with its component towards the other removed.</summary>
    AlignedSlide,
}

internal enum Strategy
{
    Direct,
    Reactive,
}

internal sealed record Steering(
    double SensingGap = 120, double Weight = 0.8, double Headway = 0.5, double SideBias = 0, double Continuity = 0, bool NoRetreat = false);

internal sealed class Agent
{
    public int Id;
    public int X;
    public int Z;
    public double Fx;
    public double Fz;
    public double Vx;
    public double Vz;
    public double Radius = 30;
    public double Speed = 200;
    public int Context = 1;
    public uint Category = 2;

    /// <summary>Categories that are hard obstacles for this agent; 0 is hard collision off.</summary>
    public uint Filter = uint.MaxValue;

    /// <summary>False for a body without a movement request: it never moves and only others' filters count.</summary>
    public bool Mover = true;

    public Strategy Strategy = Strategy.Direct;
    public Steering Steering = new();

    /// <summary>Guidance: waypoints to the goal, the last being the goal.</summary>
    public (double X, double Z)[] Path = [];

    public int Next;
    public bool Arrived;
    public double StartDelay;

    // Evidence.
    public double Distance;
    public double Waiting;
    public int Reversals;
    public double ArrivedAt = -1;
    public int Arrivals;
    public double HeadingX;
    public double HeadingZ;

    public bool Intends => Mover && !Arrived && Next < Path.Length;

    public void Head(params (double X, double Z)[] path)
    {
        Path = path;
        Next = 0;
        Arrived = false;
    }
}

/// <summary>One linear piece of a tick's motion, in seconds from the start of the tick.</summary>
internal struct Segment
{
    public double T0;
    public double T1;
    public double X0;
    public double Z0;
    public double X1;
    public double Z1;

    public readonly (double X, double Z) At(double t)
    {
        var span = T1 - T0;
        var u = span <= 0 ? 0 : Math.Clamp((t - T0) / span, 0, 1);
        return (X0 + ((X1 - X0) * u), Z0 + ((Z1 - Z0) * u));
    }
}

internal sealed class Counters
{
    public long Ticks;
    public long Proposals;
    public long Moving;
    public long StructuralClips;
    public long Refused;
    public long Clipped;
    public long CandidatePairs;
    public long PairChecks;
    public long Conflicts;
    public long Neighbors;
    public long SweepChecks;
    public int MaxChecksPerTick;
    public int MaxChainPerTick;

    public void Clear()
    {
        Ticks = Proposals = Moving = StructuralClips = Refused = Clipped = CandidatePairs = PairChecks = 0;
        Conflicts = Neighbors = SweepChecks = 0;
        MaxChecksPerTick = MaxChainPerTick = 0;
    }
}

internal interface IStructure
{
    bool Clear(double x0, double z0, double x1, double z1);
}

/// <summary>DETACHED clearance: a rectangle room less rectangular walls, each grown by the radius.</summary>
internal sealed class RectStructure(double width, double height, double radius, params (double X0, double Z0, double X1, double Z1)[] walls)
    : IStructure
{
    public bool Clear(double x0, double z0, double x1, double z1)
    {
        if (Math.Min(x0, x1) < radius || Math.Min(z0, z1) < radius || Math.Max(x0, x1) > width - radius ||
            Math.Max(z0, z1) > height - radius)
        {
            return false;
        }

        foreach (var w in walls)
        {
            if (Geo.SegmentRect(x0, z0, x1, z1, w.X0, w.Z0, w.X1, w.Z1) < radius - 1e-6)
            {
                return false;
            }
        }

        return true;
    }
}

internal static class Geo
{
    public static double PointSegment(double px, double pz, double ax, double az, double bx, double bz)
    {
        double dx = bx - ax, dz = bz - az;
        var length = (dx * dx) + (dz * dz);
        var u = length <= 0 ? 0 : Math.Clamp((((px - ax) * dx) + ((pz - az) * dz)) / length, 0, 1);
        double ex = ax + (dx * u) - px, ez = az + (dz * u) - pz;
        return Math.Sqrt((ex * ex) + (ez * ez));
    }

    public static double SegmentSegment(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz)
    {
        static double Cross(double ux, double uz, double vx, double vz) => (ux * vz) - (uz * vx);
        var d1 = Cross(bx - ax, bz - az, cx - ax, cz - az);
        var d2 = Cross(bx - ax, bz - az, dx - ax, dz - az);
        var d3 = Cross(dx - cx, dz - cz, ax - cx, az - cz);
        var d4 = Cross(dx - cx, dz - cz, bx - cx, bz - cz);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0)))
        {
            return 0;
        }

        return Math.Min(
            Math.Min(PointSegment(cx, cz, ax, az, bx, bz), PointSegment(dx, dz, ax, az, bx, bz)),
            Math.Min(PointSegment(ax, az, cx, cz, dx, dz), PointSegment(bx, bz, cx, cz, dx, dz)));
    }

    public static double SegmentRect(double ax, double az, double bx, double bz, double x0, double z0, double x1, double z1)
    {
        if (ax >= x0 && ax <= x1 && az >= z0 && az <= z1)
        {
            return 0;
        }

        return Math.Min(
            Math.Min(SegmentSegment(ax, az, bx, bz, x0, z0, x1, z0), SegmentSegment(ax, az, bx, bz, x1, z0, x1, z1)),
            Math.Min(SegmentSegment(ax, az, bx, bz, x1, z1, x0, z1), SegmentSegment(ax, az, bx, bz, x0, z1, x0, z0)));
    }
}

/// <summary>A reusable sparse cell index over agent indices. A substitute for the engine's SpatialIndex.</summary>
internal sealed class CellIndex(double cell)
{
    private readonly Dictionary<long, int> _heads = [];
    private (int Item, int Next)[] _links = new (int, int)[64];
    private int _count;

    public int LinkCapacity => _links.Length;

    public int CellCapacity => _heads.EnsureCapacity(0);

    public void Clear()
    {
        _heads.Clear();
        _count = 0;
    }

    public int Cell(double v) => (int)Math.Floor(v / cell);

    public void Add(int item, double x0, double z0, double x1, double z1)
    {
        for (var cz = Cell(z0); cz <= Cell(z1); cz++)
        {
            for (var cx = Cell(x0); cx <= Cell(x1); cx++)
            {
                if (_count == _links.Length)
                {
                    Array.Resize(ref _links, _count * 2);
                }

                var key = Key(cx, cz);
                _links[_count] = (item, _heads.TryGetValue(key, out var head) ? head : -1);
                _heads[key] = _count++;
            }
        }
    }

    public int Head(int cx, int cz) => _heads.TryGetValue(Key(cx, cz), out var head) ? head : -1;

    public (int Item, int Next) Link(int i) => _links[i];

    private static long Key(int x, int z) => ((long)x << 32) | (uint)z;
}
