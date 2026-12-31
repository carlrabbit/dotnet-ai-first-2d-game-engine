using Engine.Simulation;

namespace Engine.Navigation;

public enum JourneyBasis
{
    /// <summary>No duration is known. It is not a journey of no length.</summary>
    Unknown,

    /// <summary>Straight line distance at the policy's base speed: ignores terrain, obstacles and reachability.</summary>
    Coarse,

    /// <summary>The segments of a found route at the speed of their material.</summary>
    Route,

    /// <summary>
    /// A found route some of whose connections have no duration: the duration is only what is known of it, a
    /// lower part, never the journey's.
    /// </summary>
    Partial,
}

/// <summary>A projected duration. Navigation's strategic cost is a preference and never a time.</summary>
public readonly record struct Journey(JourneyBasis Basis, SimulationDuration Duration, double Length)
{
    /// <summary>Connections of the route whose duration nothing says.</summary>
    public int UnknownConnections { get; init; }

    /// <summary>Whether <see cref="Duration"/> estimates the whole journey. No basis models local delay.</summary>
    public bool IsKnown => Basis is JourneyBasis.Coarse or JourneyBasis.Route;
}

/// <summary>How long crossing an authored connection takes, or null when nothing says.</summary>
public interface IConnectionDurations
{
    SimulationDuration? Duration(int connection);
}

/// <summary>No connection duration is supplied: a route through a connection has an unknown duration.</summary>
public readonly struct NoConnectionDurations : IConnectionDurations
{
    public SimulationDuration? Duration(int connection) => null;
}

public sealed partial class MovementService
{
    /// <summary>A qualified guess without any navigation work. Unknown across contexts.</summary>
    public Journey EstimateCoarse(int policy, NavPoint from, NavPoint to)
    {
        var compiled = _policies[policy];
        if (from.Context != to.Context || !_navigation.IsValid(NavDestination.At(from) with { X = 0, Z = 0 }))
        {
            return default;
        }

        var length = Distance(from.X, from.Z, to.X, to.Z);
        return Timed(JourneyBasis.Coarse, length / compiled.Source.Speed, length);
    }

    /// <summary>
    /// The duration of a route this policy's profile found from <paramref name="start"/>: walked segments at the
    /// speed of their material, integrated as physical movement integrates them, and each crossing once at its
    /// supplied duration. Partial when a connection has none; unknown when the input is no route, for instance when
    /// an entry is not followed by the other end of its connection. Allocates nothing.
    /// </summary>
    public Journey EstimateRoute<TConnections>(
        int policy, NavPoint start, ReadOnlySpan<RouteWaypoint> route, TConnections connections)
        where TConnections : IConnectionDurations
    {
        var compiled = _policies[policy];
        double x = start.X, z = start.Z, seconds = 0, length = 0;
        var via = -1;
        var unknown = 0;
        var context = start.Context;
        foreach (var point in route)
        {
            // A waypoint that names a connection is its entry; the segment leaving it is the crossing.
            if (via >= 0)
            {
                if (!Crosses(via, context, x, z, in point))
                {
                    return default;
                }

                if (connections.Duration(via) is not { } crossing)
                {
                    unknown++;
                }
                else if (crossing < SimulationDuration.Zero)
                {
                    return default;
                }
                else
                {
                    seconds += crossing.Microseconds / 1e6;
                }
            }
            else
            {
                var distance = Distance(x, z, point.X, point.Z);
                if (distance > 0)
                {
                    seconds += Walk(compiled, point.Context, x, z, point.X, point.Z, distance);
                    length += distance;
                }
            }

            (x, z, context, via) = (point.X, point.Z, point.Context, point.Connection);
        }

        // A route that stops at an entry has a crossing it does not describe.
        if (via >= 0)
        {
            return default;
        }

        return unknown == 0
            ? Timed(JourneyBasis.Route, seconds, length)
            : Timed(JourneyBasis.Partial, seconds, length) with { UnknownConnections = unknown };
    }

    /// <summary>Seconds of one straight stretch, each piece at the speed of the material at its middle.</summary>
    private double Walk(Compiled policy, TerrainContextId context, double x, double z, double toX, double toZ, double distance)
    {
        double dx = (toX - x) / distance, dz = (toZ - z) / distance, seconds = 0;
        for (var done = 0.0; distance - done > 1e-9;)
        {
            var step = Math.Min(IntegrationStep, distance - done);
            seconds += step / SpeedAt(policy, context, x + (dx * done), z + (dz * done), dx, dz, step);
            done += step;
        }

        return seconds;
    }

    /// <summary>Whether the two points are the two ends of the connection, entered at either.</summary>
    private bool Crosses(int connection, TerrainContextId context, double x, double z, in RouteWaypoint exit)
    {
        if (connection >= _navigation.Content.Connections.Count)
        {
            return false;
        }

        var link = _navigation.Content.Connections[connection];
        return (At(link.From, context, x, z) && At(link.To, exit.Context, exit.X, exit.Z)) ||
            (At(link.To, context, x, z) && At(link.From, exit.Context, exit.X, exit.Z));

        static bool At(in TerrainEndpoint end, TerrainContextId context, double x, double z) =>
            end.Context == context && Math.Abs(end.Position.X - x) < 1e-3 && Math.Abs(end.Position.Z - z) < 1e-3;
    }

    private static double Distance(double x0, double z0, double x1, double z1) =>
        Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((z1 - z0) * (z1 - z0)));

    private static Journey Timed(JourneyBasis basis, double seconds, double length)
    {
        var microseconds = Math.Ceiling(seconds * 1e6);
        return microseconds >= 0 && microseconds < long.MaxValue
            ? new(basis, SimulationDuration.FromMicroseconds((long)microseconds), length)
            : default;
    }
}
