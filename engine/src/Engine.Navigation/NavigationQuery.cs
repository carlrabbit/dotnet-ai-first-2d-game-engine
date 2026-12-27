using System.Runtime.InteropServices;

namespace Engine.Navigation;

/// <summary>One region a route was found in.</summary>
/// <param name="Revision">
/// How many structural changes its geometry had seen. Dropping and deriving the region again changes nothing.
/// </param>
public readonly record struct RouteDependency(int Context, int X, int Z, long Revision);

/// <summary>
/// Caller owned search scratch and result. It grows when a search needs it and keeps its capacity, so warmed
/// queries allocate nothing. Not to be shared between concurrent queries.
/// </summary>
public sealed class NavigationQuery
{
    internal readonly List<SearchNode> Nodes = [];
    internal readonly Dictionary<NodeKey, int> Index = [];
    internal readonly PriorityQueue<int, double> Open = new();
    internal readonly List<int> Path = [];
    internal readonly List<Segment> Portals = [];
    internal readonly List<RouteWaypoint> Points = [];
    internal readonly List<RouteDependency> Depends = [];
    internal LinkEnd[] Ends = [];

    /// <summary>The structural change count the running search reads.</summary>
    internal long Stamp;

    /// <summary>The waypoints after the start, ending at the goal. Empty unless the last search succeeded.</summary>
    public ReadOnlySpan<RouteWaypoint> Waypoints => CollectionsMarshal.AsSpan(Points);

    public ReadOnlySpan<RouteDependency> Dependencies => CollectionsMarshal.AsSpan(Depends);

    /// <summary>Approximate material weighted cost of the last successful route.</summary>
    public double Cost { get; internal set; }

    /// <summary>Search nodes the last search expanded.</summary>
    public int Expanded { get; internal set; }

    public int Capacity => Nodes.Capacity;

    public void TrimExcess()
    {
        Clear();
        Nodes.TrimExcess();
        Index.TrimExcess();
        Open.TrimExcess();
        Path.TrimExcess();
        Portals.TrimExcess();
        Points.TrimExcess();
        Depends.TrimExcess();
    }

    /// <summary>Lets go of the regions a finished search walked, so that idle scratch keeps none alive.</summary>
    internal void ReleaseRegions()
    {
        Nodes.Clear();
        Array.Clear(Ends);
    }

    internal void Clear()
    {
        Nodes.Clear();
        Index.Clear();
        Open.Clear();
        Path.Clear();
        Portals.Clear();
        Points.Clear();
        Depends.Clear();
        Cost = 0;
        Expanded = 0;
    }
}

/// <summary>A place reached through a portal: a triangle entered at a point.</summary>
internal struct SearchNode
{
    public Region? Region; // Null marks the goal.
    public int Triangle;
    public int Context;
    public double X;
    public double Z;
    public Segment Portal; // The whole shared stretch, right end then left, in world coordinates.
    public int Parent;
    public double G;

    /// <summary>The connection taken to get here, or -1; its entry is <see cref="EntryX"/>.</summary>
    public int Connection;
    public double EntryX;
    public double EntryZ;
    public bool Closed;
}

internal readonly record struct NodeKey(long To, int ToTriangle, long From, int FromTriangle, int Piece);

/// <summary>One usable direction of a permitted connection, located in the current meshes.</summary>
internal readonly record struct LinkEnd(
    int Connection, Region From, int FromTriangle, double FromX, double FromZ, Region To, int ToTriangle, double ToX, double ToZ);
