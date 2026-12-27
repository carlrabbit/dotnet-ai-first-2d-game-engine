using Engine.Simulation;

namespace Engine.Navigation;

public enum NavigationRole
{
    None,

    /// <summary>A body whose obstruction geometry shapes the navigation mesh.</summary>
    Structural,

    /// <summary>A body that occupies one context and obstructs movement transiently, never the mesh.</summary>
    Actor,
}

/// <summary>
/// The authoritative context association of a physical body. Bit <c>n</c> of <see cref="Contexts"/> is the
/// context with id <c>n + 1</c>. Bodies without it take no part in navigation; no context follows from Y.
/// </summary>
public readonly record struct NavigationBody(ulong Contexts, NavigationRole Role);

/// <summary>A planar point of a context, in centimetres.</summary>
public readonly record struct NavPoint(TerrainContextId Context, int X, int Z);

/// <summary>Who may pass where. Geometry is shared by profiles with equal domains, radius and obstruction.</summary>
public sealed record NavigationProfile
{
    public required string Name { get; init; }

    /// <summary>Ids of the authored navigation domains this profile may walk, in any contexts.</summary>
    public required IReadOnlyList<string> Domains { get; init; }

    /// <summary>Circular clearance in centimetres, at least 1.</summary>
    public required int Radius { get; init; }

    /// <summary>The catalog role whose maps of structural bodies obstruct.</summary>
    public required string ObstructionRole { get; init; }

    public uint ObstructionCategories { get; init; } = uint.MaxValue;

    /// <summary>Routing cost per centimetre by authored material; others cost <see cref="DefaultCost"/>.</summary>
    public IReadOnlyDictionary<string, double> MaterialCosts { get; init; } = new Dictionary<string, double>();

    public double DefaultCost { get; init; } = 1;

    /// <summary>Ids of the authored connections this profile may use.</summary>
    public IReadOnlyList<string> Connections { get; init; } = [];

    /// <summary>Added to a route's cost for each connection taken.</summary>
    public double ConnectionCost { get; init; }
}

/// <param name="RegionSize">Edge of a derived mesh region in centimetres.</param>
/// <param name="PortalSpacing">Longest stretch of a portal served by one search node; 0 takes 800, or a quarter of a smaller region.</param>
/// <param name="RegionBudget">
/// Bytes of derived mesh kept between operations, over all profiles and contexts; the least recently used
/// regions beyond it are dropped and derived again when needed. One operation may exceed it while it runs.
/// </param>
public sealed record NavigationOptions(int RegionSize = 3200, int PortalSpacing = 0, long RegionBudget = 64L << 20);

public enum RouteStatus
{
    Success,

    /// <summary>The profile has no positive domain in the start or goal context.</summary>
    NoDomain,

    /// <summary>Outside free space; nothing is snapped.</summary>
    InvalidStart,

    InvalidGoal,
    Unreachable,

    /// <summary>A region the answer depends on could not be derived.</summary>
    Unavailable,
}

/// <param name="Context">Context the point lies in.</param>
/// <param name="Connection">
/// When zero or more, this point is the entry of that <see cref="TerrainContent.Connections"/> element and the
/// next waypoint is its exit. Otherwise -1.
/// </param>
public readonly record struct RouteWaypoint(TerrainContextId Context, double X, double Z, int Connection);

public readonly record struct NavigationStatistics(
    int Regions,
    long RegionsBuilt,
    long RegionsInvalidated,
    int RegionsFailed,
    long Triangles,
    long Portals,
    long ConstraintSegments,
    long RetainedBytes,
    long RegionsEvicted,
    int RegionSlots);
