using System.Runtime.InteropServices;
using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>One leaf a route was found in.</summary>
/// <param name="Generation">
/// Which construction of that leaf. Dropping and deriving detail meshes changes nothing; a structural change
/// that reaches the leaf replaces it.
/// </param>
public readonly record struct RouteDependency(int Context, long MinX, long MinZ, long MaxX, long MaxZ, long Generation);

/// <summary>A straight statement of one part of a journey: cross one leaf from a point to a point.</summary>
/// <param name="Connection">
/// When zero or more, the leg ends at the entry of that <see cref="TerrainContent.Connections"/> element and the
/// next leg starts at its exit.
/// </param>
/// <param name="Component">The connected free part of the leaf that the leg stays in.</param>
public readonly record struct CorridorLeg(
    TerrainContextId Context, double FromX, double FromZ, double ToX, double ToZ, int Connection, RouteDependency Leaf, int Component)
{
    /// <summary>
    /// The whole stretch this leg may be left through; <see cref="ToX"/> is only the preferred crossing of it.
    /// Default for the last leg and for a leg that ends at a connection.
    /// </summary>
    public PortalInterval Portal { get; init; }
}

/// <summary>An admissible crossing between two adjacent areas, right end then left as it is left.</summary>
public readonly record struct PortalInterval(double Ax, double Az, double Bx, double Bz);

/// <summary>
/// Caller owned strategic route: the leaves to cross and where to cross between them. It is compact, holds no
/// mesh, and is detailed a leg at a time with <see cref="NavigationService.Refine"/>.
/// </summary>
public sealed class NavigationCorridor
{
    internal readonly List<CorridorLeg> List = [];

    /// <summary>The structural change count the corridor was last found good at.</summary>
    internal long Epoch;

    public ReadOnlySpan<CorridorLeg> Legs => CollectionsMarshal.AsSpan(List);

    public int Capacity => List.Capacity;

    public void Clear() => List.Clear();

    public void TrimExcess() => List.TrimExcess();
}

/// <summary>
/// Caller owned search scratch and result. It grows when a search needs it and keeps its capacity, so warmed
/// searches of the corridor allocate nothing. Not to be shared between concurrent queries.
/// </summary>
public sealed class NavigationQuery
{
    internal readonly List<SearchNode> Nodes = [];
    internal readonly Dictionary<StrategicKey, int> Index = [];
    internal readonly PriorityQueue<int, double> Open = new();
    internal readonly List<int> Path = [];
    internal readonly List<Summary> Near = [];
    internal readonly List<Segment> Gates = [];
    internal readonly List<Segment> Portals = [];
    internal readonly List<(double X, double Z)> Corners = [];
    internal readonly List<MeshNode> MeshNodes = [];
    internal readonly Dictionary<(int From, int To, int Piece), int> MeshIndex = [];
    internal readonly PriorityQueue<int, double> MeshOpen = new();
    internal readonly List<RouteWaypoint> Points = [];
    internal readonly List<RouteDependency> Depends = [];
    internal readonly NavigationCorridor Corridor = new();
    internal readonly List<int> Departing = [];
    internal readonly List<(double X, double Z)> Candidates = [];

    /// <summary>Soft preference over acceptable arrival positions of the next search; it never makes one fail.</summary>
    public ITerminalFilter? Filter { get; set; }

    /// <summary>The arrival position the last successful search selected.</summary>
    public NavPoint Terminal { get; internal set; }

    /// <summary>Whether every arrival position found was rejected by <see cref="Filter"/>, so one was taken anyway.</summary>
    public bool TerminalRejected { get; internal set; }

    /// <summary>Acceptable ground was met for which no whole centimetre position could be shown.</summary>
    internal bool Unwitnessed;

    /// <summary>Per component, the latest entry expanded; each links to the one before.</summary>
    internal readonly Dictionary<(long Leaf, int Component), int> Entered = [];

    /// <summary>The waypoints after the start, ending at the goal. Empty unless the last search succeeded.</summary>
    public ReadOnlySpan<RouteWaypoint> Waypoints => CollectionsMarshal.AsSpan(Points);

    public ReadOnlySpan<RouteDependency> Dependencies => CollectionsMarshal.AsSpan(Depends);

    /// <summary>Approximate material weighted cost of the last successful route.</summary>
    public double Cost { get; internal set; }

    /// <summary>Strategic nodes the last search expanded.</summary>
    public int Expanded { get; internal set; }

    /// <summary>Exits the last search weighed: its strategic work.</summary>
    public int Crossings { get; internal set; }

    /// <summary>Entries the last search left unexpanded, another into the same component being as good for all.</summary>
    public int Dominated { get; internal set; }

    /// <summary>Triangle nodes the last search expanded to detail its legs.</summary>
    public int Detailed { get; internal set; }

    public int Capacity => Nodes.Capacity + MeshNodes.Capacity;

    public void TrimExcess()
    {
        Clear();
        Nodes.TrimExcess();
        Index.TrimExcess();
        Open.TrimExcess();
        Path.TrimExcess();
        Near.TrimExcess();
        Departing.TrimExcess();
        Candidates.TrimExcess();
        Entered.TrimExcess();
        Gates.TrimExcess();
        Portals.TrimExcess();
        Corners.TrimExcess();
        MeshNodes.TrimExcess();
        MeshIndex.TrimExcess();
        MeshOpen.TrimExcess();
        Points.TrimExcess();
        Depends.TrimExcess();
        Corridor.TrimExcess();
    }

    /// <summary>Lets go of the leaves a finished search walked, so that idle scratch keeps none alive.</summary>
    internal void ReleaseDerived()
    {
        Nodes.Clear();
        Near.Clear();
        MeshNodes.Clear();
        Departing.Clear();
    }

    internal void Clear()
    {
        ReleaseDerived();
        Index.Clear();
        Entered.Clear();
        Open.Clear();
        Path.Clear();
        Gates.Clear();
        Portals.Clear();
        Corners.Clear();
        MeshIndex.Clear();
        MeshOpen.Clear();
        Points.Clear();
        Depends.Clear();
        Corridor.Clear();
        Candidates.Clear();
        Terminal = default;
        TerminalRejected = false;
        Unwitnessed = false;
        Cost = 0;
        Expanded = 0;
        Crossings = 0;
        Dominated = 0;
        Detailed = 0;
    }
}

/// <summary>A component reached through a portal, entered at a point.</summary>
internal struct SearchNode
{
    public Summary? Leaf; // Null marks the goal.
    public int Component;
    public int Context;
    public double X;
    public double Z;
    public Segment Gate; // The whole shared stretch crossed, right end then left, in world coordinates.
    public int Parent;
    public double G;

    /// <summary>The connection taken to get here, or -1; its entry is <see cref="EntryX"/>.</summary>
    public int Connection;
    public double EntryX;
    public double EntryZ;
    public bool Closed;

    /// <summary>One more than the departure this node waits to take, in the entry's context; 0 for an entry.</summary>
    public int Departure;

    /// <summary>One more than the entry expanded before this one into the same component.</summary>
    public int Before;

    /// <summary>A goal node at a position the filter rejected, taken only when there is nothing else.</summary>
    public bool Rejected;
}

internal struct MeshNode
{
    public int Triangle; // -1 marks the goal.
    public double X;
    public double Z;
    public Segment Portal;
    public int Parent;
    public double G;
    public bool Closed;
}

internal readonly record struct StrategicKey(long To, int ToComponent, long From, int FromComponent, int Own, int Other, int Candidate);
