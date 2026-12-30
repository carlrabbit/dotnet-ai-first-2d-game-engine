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
}

/// <summary>A projected duration. Navigation's strategic cost is a preference and never a time.</summary>
public readonly record struct Journey(JourneyBasis Basis, SimulationDuration Duration, double Length)
{
    public bool IsKnown => Basis != JourneyBasis.Unknown;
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
        if (from.Context != to.Context)
        {
            return default;
        }

        var length = Distance(from.X, from.Z, to.X, to.Z);
        return Timed(JourneyBasis.Coarse, length / compiled.Source.Speed, length);
    }

    /// <summary>
    /// The duration of a route this policy's profile found from <paramref name="start"/>. Unknown when a
    /// connection on it has no supplied duration. Allocates nothing.
    /// </summary>
    public Journey EstimateRoute<TConnections>(
        int policy, NavPoint start, ReadOnlySpan<RouteWaypoint> route, TConnections connections)
        where TConnections : IConnectionDurations
    {
        var compiled = _policies[policy];
        double x = start.X, z = start.Z, seconds = 0, length = 0;
        var via = -1;
        foreach (var point in route)
        {
            // A waypoint that names a connection is its entry; the segment leaving it is the crossing.
            if (via >= 0)
            {
                if (connections.Duration(via) is not { } crossing || crossing < SimulationDuration.Zero)
                {
                    return default;
                }

                seconds += crossing.Microseconds / 1e6;
            }
            else
            {
                var distance = Distance(x, z, point.X, point.Z);
                if (distance > 0)
                {
                    seconds += distance / SpeedAt(compiled, point.Context, x, z, (point.X - x) / distance, (point.Z - z) / distance, distance);
                    length += distance;
                }
            }

            (x, z, via) = (point.X, point.Z, point.Connection);
        }

        return Timed(JourneyBasis.Route, seconds, length);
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
