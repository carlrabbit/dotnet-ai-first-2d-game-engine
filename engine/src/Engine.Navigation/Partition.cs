using Engine.Simulation;
using NetTopologySuite.Geometries;

namespace Engine.Navigation;

/// <summary>A rectangle of the partition, in whole world centimetres.</summary>
internal readonly record struct Box(long MinX, long MinZ, long MaxX, long MaxZ)
{
    public long Width => MaxX - MinX;

    public long Depth => MaxZ - MinZ;

    /// <summary>Closed intersection of this box grown by <paramref name="halo"/> with closed bounds.</summary>
    public bool Reaches(long halo, double minX, double minZ, double maxX, double maxZ) =>
        maxX >= MinX - halo && minX <= MaxX + halo && maxZ >= MinZ - halo && minZ <= MaxZ + halo;

    public bool Covers(in Box other) => MinX <= other.MinX && MaxX >= other.MaxX && MinZ <= other.MinZ && MaxZ >= other.MaxZ;
}

/// <summary>
/// One rectangle of the adaptive partition of one context for one geometry: either split at the middle of its
/// longer side, or a leaf with a summary that is built when first needed. Whether it is split follows from how
/// much authored and structural detail reaches it, not from how large it is or what happened before.
/// </summary>
internal sealed class Node
{
    public required Box Box { get; init; }

    /// <summary>Indices of the domain edges within the halo.</summary>
    public required int[] Edges { get; init; }

    /// <summary>Indices of the context's restriction rectangles within the halo.</summary>
    public required int[] Restrictions { get; init; }

    /// <summary>Indices of the context's material rectangles within the halo.</summary>
    public required int[] Materials { get; init; }

    /// <summary>Structural bodies within the halo, kept exact by every committed change.</summary>
    public int Bodies { get; set; }

    /// <summary>Those bodies as found when the node was made; dropped by any change that reaches it.</summary>
    public EntityId[]? Candidates { get; set; }

    public Node? Low { get; set; }

    public Node? High { get; set; }

    public Summary? Summary { get; set; }

    public int Complexity => Edges.Length + (4 * (Restrictions.Length + Materials.Length + Bodies));
}

/// <summary>The partition of one context's domain, with the domain's boundary as segments.</summary>
internal sealed class ContextTree(Geometry domain, Segment[] edges, Node root)
{
    public Geometry Domain { get; } = domain;

    public Segment[] Edges { get; } = edges;

    public Node Root { get; } = root;

    /// <summary>Whether a point lies in the authored domain, by parity over its whole boundary.</summary>
    public bool Contains(double x, double z)
    {
        var inside = false;
        foreach (ref readonly var e in Edges.AsSpan())
        {
            if ((e.Az > z) != (e.Bz > z) && x < e.Ax + ((z - e.Az) / (e.Bz - e.Az) * (e.Bx - e.Ax)))
            {
                inside = !inside;
            }
        }

        return inside;
    }
}

/// <summary>A stretch of a leaf side belonging to one component, along Z for west and east, X otherwise.</summary>
internal readonly record struct SideInterval(double Lo, double Hi, int Component);

/// <summary>
/// One connected part of a leaf's clearance adjusted free space: its outer ring and holes, leaf local, each as
/// interleaved coordinates without a repeated end.
/// </summary>
internal sealed class Component(double[][] rings)
{
    public double[][] Rings { get; } = rings;

    /// <summary>Set when a search without connections exhausted the component this one belongs to.</summary>
    public long Label { get; set; }

    public long LabelEpoch { get; set; } = -1;

    /// <summary>Zero inside, otherwise the distance to the nearest edge.</summary>
    public double Distance(double x, double z)
    {
        var inside = false;
        var near = double.MaxValue;
        foreach (var ring in Rings)
        {
            for (var i = 0; i < ring.Length; i += 2)
            {
                var j = (i + 2) % ring.Length;
                double ax = ring[i], az = ring[i + 1], bx = ring[j], bz = ring[j + 1];
                if ((az > z) != (bz > z) && x < ax + ((z - az) / (bz - az) * (bx - ax)))
                {
                    inside = !inside;
                }

                near = Math.Min(near, Geometry2.PointSegment(x, z, ax, az, bx, bz));
            }
        }

        return inside ? 0 : near;
    }
}

/// <summary>
/// The strategic description of a leaf: its connected free components, where each reaches the leaf's sides,
/// and the unshrunk boundary for exact clearance. It holds no triangles. Its detail mesh exists only while
/// something needs it.
/// </summary>
internal sealed class Summary
{
    public required Box Box { get; init; }

    public required int Context { get; init; }

    /// <summary>Unique per construction, so a held route can tell a replaced leaf.</summary>
    public required long Generation { get; init; }

    /// <summary>Indices of the context's material rectangles within the halo.</summary>
    public required int[] Materials { get; init; }

    /// <summary>Boundary of the unshrunk free space around the leaf, leaf local.</summary>
    public Segment[] Walls { get; init; } = [];

    public Component[] Components { get; init; } = [];

    /// <summary>West, east, south (least Z) and north, each ordered by <see cref="SideInterval.Lo"/>.</summary>
    public SideInterval[][] Sides { get; init; } = [[], [], [], []];

    /// <summary>Why it could not be derived. Unknown, never empty.</summary>
    public string? Failure { get; init; }

    /// <summary>Why its detail mesh could not be derived; its boundaries are still good.</summary>
    public string? DetailFailure { get; set; }

    public bool Unknown => Failure is not null || DetailFailure is not null;

    public DetailMesh? Detail { get; set; }

    /// <summary>Holders of the detail mesh.</summary>
    public int Demand { get; set; }

    public long LastUsed { get; set; }

    /// <summary>Per component, its exits once a search has asked for them.</summary>
    public Adjacency?[] Adjacency { get; private set; } = [];

    /// <summary>Leaves whose exits were read from this one, once per list.</summary>
    public List<Summary> Readers { get; } = [];

    /// <summary>Caller scopes holding the detail mesh.</summary>
    public List<NavigationDemand> Scopes { get; } = [];

    /// <summary>Set once a change has replaced it.</summary>
    public bool Retired { get; set; }

    public bool Resident { get; set; }

    public long Bytes { get; private set; }

    public RouteDependency Dependency => new(Context, Box.MinX, Box.MinZ, Box.MaxX, Box.MaxZ, Generation);

    public void Measure()
    {
        Adjacency = new Adjacency?[Components.Length];
        long rings = 0;
        foreach (var component in Components)
        {
            rings += 64;
            foreach (var ring in component.Rings)
            {
                rings += (ring.Length * 8L) + 24;
            }
        }

        Bytes = (Walls.Length * 32L) + rings + (Sides.Sum(s => (long)s.Length) * 24) + (Materials.Length * 4L) + 192;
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
