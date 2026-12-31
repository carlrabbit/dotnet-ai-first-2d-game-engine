using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>A soft preference over arrival positions: occupancy, a game's own taste. Never a structural fact.</summary>
public interface ITerminalFilter
{
    bool Accepts(int x, int z);
}

public sealed partial class NavigationService
{
    // How far inward of a region's corner a position is offered, so that rounding stays inside.
    private const double CornerInset = 1.5;

    /// <summary>The index of the composed area of a name.</summary>
    public int Area(string name)
    {
        for (var i = 0; i < _areas.Length; i++)
        {
            if (_areas[i].Name == name)
            {
                return i;
            }
        }

        throw Invalid($"no area '{name}'");
    }

    /// <summary>Whether a descriptor is well formed; says nothing about its target or about free ground.</summary>
    public bool IsValid(in NavDestination destination)
    {
        static bool In(int v) => v is >= -NavDestination.Limit and <= NavDestination.Limit;
        if (destination.Context == default ? destination.Target == default : !Owns(destination.Context))
        {
            return false;
        }

        // An exact world point keeps the whole range of poses; its free ground decides.
        return destination.Shape switch
        {
            DestinationShape.Point => destination.Target == default || (In(destination.X) && In(destination.Z)),
            DestinationShape.Disc => In(destination.X) && In(destination.Z) && destination.Value is >= 0 and <= NavDestination.Limit,
            DestinationShape.Rectangle => In(destination.X) && In(destination.Z) && In(destination.MaxX) && In(destination.MaxZ) &&
                destination.X <= destination.MaxX && destination.Z <= destination.MaxZ,
            DestinationShape.Area => (uint)destination.Value < (uint)_areas.Length && In(destination.X) && In(destination.Z),
            _ => false,
        };
    }

    // The ordinal alone does not say which content issued a context.
    private bool Owns(TerrainContextId context) =>
        context.Value > 0 && context.Value <= Content.Contexts.Count && Content.Context(Content.Contexts[context.Value - 1]) == context;

    /// <summary>
    /// Places a destination in the world from what the context sees. <see cref="RouteStatus.InvalidGoal"/> for a
    /// malformed descriptor, <see cref="RouteStatus.InvalidTarget"/> when its body is gone, is no part of
    /// navigation or is not in the named context. Allocates nothing.
    /// </summary>
    public RouteStatus Resolve(SimContext context, in NavDestination destination, out ResolvedDestination resolved)
    {
        resolved = default;
        if (!IsValid(in destination))
        {
            return RouteStatus.InvalidGoal;
        }

        var terrain = destination.Context;
        double sin = 0, cos = 1, x = 0, z = 0;
        if (destination.Target != default)
        {
            var members = context.Read(Members);
            var bodies = context.Read(_bodies);
            if (!context.IsAlive(destination.Target) || !bodies.TryGet(destination.Target, out var body) ||
                !members.TryGet(destination.Target, out var member))
            {
                return RouteStatus.InvalidTarget;
            }

            if (terrain == default)
            {
                if ((member.Contexts & (member.Contexts - 1)) != 0)
                {
                    return RouteStatus.InvalidTarget;
                }

                terrain = Content.Context(Content.Contexts[System.Numerics.BitOperations.TrailingZeroCount(member.Contexts)]);
            }
            else if ((member.Contexts & Bit(terrain)) == 0)
            {
                return RouteStatus.InvalidTarget;
            }

            // The frame of the target's footprint, turning with it.
            var baked = _catalog.Find(body.Definition, body.State)!.BakedYaw;
            (sin, cos) = SpatialGeometry.Turn((double)body.Yaw.Degrees - baked);
            (x, z) = (body.Position.X, body.Position.Z);
        }

        var parts = destination.Shape == DestinationShape.Area ? _areas[destination.Value].Parts : null;
        resolved = new ResolvedDestination(in destination, parts, terrain, sin, cos, x, z);
        return RouteStatus.Success;
    }

    /// <summary>
    /// Another acceptable arrival position in the area the corridor ends in, taken from the committed structure and
    /// accepted by <paramref name="filter"/>: the nearest to the given point. It changes nothing; false when that
    /// area offers none, which says nothing about other ways there.
    /// </summary>
    public bool SelectTerminal(
        SimContext context,
        int profile,
        NavigationCorridor corridor,
        in ResolvedDestination destination,
        double fromX,
        double fromZ,
        ITerminalFilter filter,
        NavigationQuery query,
        out NavPoint terminal)
    {
        ArgumentNullException.ThrowIfNull(corridor);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(query);
        terminal = default;
        if (corridor.Legs.Length == 0)
        {
            return false;
        }

        Admit(context);
        lock (_gate)
        {
            var chosen = _profiles[profile];
            var last = corridor.Legs[^1];
            if (last.Context != destination.Context || Held(chosen.Geometry, last.Leaf) is not { } leaf)
            {
                return false;
            }

            var previous = query.Filter;
            query.Filter = filter;
            var found = Terminal(context, chosen, leaf, last.Component, in destination, fromX, fromZ, query, out var x, out var z, out var rejected);
            query.Filter = previous;
            if (!found || rejected)
            {
                return false;
            }

            terminal = new NavPoint(destination.Context, x, z);
            return true;
        }
    }

    /// <summary>
    /// The first leg at or after <paramref name="from"/> whose area holds a point, looking no further than the next
    /// connection; the furthest such. -1 when the point has left the corridor.
    /// </summary>
    public int Locate(SimContext context, int profile, NavigationCorridor corridor, int from, TerrainContextId terrain, double x, double z)
    {
        ArgumentNullException.ThrowIfNull(corridor);
        Admit(context);
        lock (_gate)
        {
            var chosen = _profiles[profile];
            var tolerance = Tolerance(chosen.Source.Radius);
            var legs = corridor.Legs;
            var found = -1;
            for (var i = Math.Max(0, from); i < legs.Length; i++)
            {
                var leg = legs[i];
                var box = leg.Leaf;
                if (leg.Context == terrain && x >= box.MinX && x <= box.MaxX && z >= box.MinZ && z <= box.MaxZ &&
                    Held(chosen.Geometry, in box) is { } leaf && leg.Component < leaf.Components.Length &&
                    leaf.Components[leg.Component].Distance(x - box.MinX, z - box.MinZ) <= tolerance)
                {
                    found = i;
                }

                // A transition is never skipped.
                if (leg.Connection >= 0)
                {
                    break;
                }
            }

            return found;
        }
    }

    private static double Tolerance(int radius) => MeshBuilder.MeshRadius(radius) - radius + 1;

    /// <summary>Whether any component of any area the destination reaches holds an acceptable position.</summary>
    private bool AnyTerminal(
        SimContext context, Profile profile, int ordinal, in ResolvedDestination goal, NavigationQuery query, ref bool failed)
    {
        if (Tree(context, profile.Geometry, ordinal) is not { } tree)
        {
            return false;
        }

        var (minX, minZ, maxX, maxZ) = goal.Bounds();
        var leaves = new List<Summary>();
        Gather(context, profile.Geometry, tree, ordinal, tree.Root, minX, minZ, maxX, maxZ, touching: true, leaves);
        var previous = query.Filter;
        query.Filter = null;
        var found = false;
        foreach (var leaf in leaves)
        {
            failed |= leaf.Unknown;
            for (var c = 0; !found && !leaf.Unknown && c < leaf.Components.Length; c++)
            {
                found = Terminal(context, profile, leaf, c, in goal, minX, minZ, query, out _, out _, out _);
            }
        }

        query.Filter = previous;
        return found;
    }

    /// <summary>
    /// A whole centimetre position that is acceptable, lies in this component and keeps clearance, near the point
    /// it is reached from. Where the region and the component meet at all, one of the candidates lies in both: a
    /// corner of one inside the other, or a crossing of their boundaries.
    /// </summary>
    private bool Terminal(
        SimContext context,
        Profile profile,
        Summary leaf,
        int component,
        in ResolvedDestination goal,
        double fromX,
        double fromZ,
        NavigationQuery query,
        out int x,
        out int z,
        out bool rejected)
    {
        (x, z, rejected) = (0, 0, false);
        var box = leaf.Box;
        var bounds = goal.Bounds();
        if (bounds.MaxX < box.MinX || bounds.MinX > box.MaxX || bounds.MaxZ < box.MinZ || bounds.MinZ > box.MaxZ)
        {
            return false;
        }

        var shape = leaf.Components[component];
        var candidates = query.Candidates;
        candidates.Clear();
        var (nearX, nearZ, _) = goal.Closest(fromX, fromZ);
        candidates.Add((nearX, nearZ));

        Span<double> points = stackalloc double[ResolvedDestination.MaxCorners * 2];
        for (var p = 0; p < goal.Parts; p++)
        {
            var count = goal.Part(p, points, out var radius);
            double sumX = 0, sumZ = 0;
            for (var i = 0; i < count; i++)
            {
                sumX += points[2 * i];
                sumZ += points[(2 * i) + 1];
            }

            var (centreX, centreZ) = (sumX / count, sumZ / count);
            candidates.Add((centreX, centreZ));
            for (var i = 0; count > 1 && i < count; i++)
            {
                double cx = points[2 * i], cz = points[(2 * i) + 1];
                var away = Math.Sqrt(((centreX - cx) * (centreX - cx)) + ((centreZ - cz) * (centreZ - cz)));
                var t = away > CornerInset ? CornerInset / away : 1;
                candidates.Add((cx + ((centreX - cx) * t), cz + ((centreZ - cz) * t)));
            }

            foreach (var ring in shape.Rings)
            {
                for (var i = 0; i < ring.Length; i += 2)
                {
                    var j = (i + 2) % ring.Length;
                    double ax = ring[i] + box.MinX, az = ring[i + 1] + box.MinZ, ex = ring[j] + box.MinX - ax, ez = ring[j + 1] + box.MinZ - az;
                    var length = (ex * ex) + (ez * ez);

                    // The component's corner, and where its edge passes nearest the part's corners and centre.
                    candidates.Add((ax, az));
                    var t = length > 0 ? Math.Clamp((((centreX - ax) * ex) + ((centreZ - az) * ez)) / length, 0, 1) : 0;
                    candidates.Add((ax + (ex * t), az + (ez * t)));
                    for (var k = 0; count > 1 && k < count; k++)
                    {
                        var m = (k + 1) % count;
                        double fx = points[2 * m] - points[2 * k], fz = points[(2 * m) + 1] - points[(2 * k) + 1];
                        var denominator = (ex * fz) - (ez * fx);
                        if (Math.Abs(denominator) < 1e-12)
                        {
                            continue;
                        }

                        var u = (((points[2 * k] - ax) * fz) - ((points[(2 * k) + 1] - az) * fx)) / denominator;
                        var v = (((points[2 * k] - ax) * ez) - ((points[(2 * k) + 1] - az) * ex)) / denominator;
                        if (u is >= 0 and <= 1 && v is >= 0 and <= 1)
                        {
                            candidates.Add((ax + (ex * u), az + (ez * u)));
                        }
                    }
                }
            }
        }

        var clearance = profile.Source.Radius;
        if (query.Filter is not null)
        {
            // Alternatives spread over the shared ground, a body apart.
            double minX = Math.Max(bounds.MinX, box.MinX), minZ = Math.Max(bounds.MinZ, box.MinZ);
            double maxX = Math.Min(bounds.MaxX, box.MaxX), maxZ = Math.Min(bounds.MaxZ, box.MaxZ);
            var spacing = Math.Max((2 * clearance) + 1, Math.Max(maxX - minX, maxZ - minZ) / 16);
            for (var sz = minZ; sz <= maxZ; sz += spacing)
            {
                for (var sx = minX; sx <= maxX; sx += spacing)
                {
                    candidates.Add((sx, sz));
                }
            }
        }

        var tolerance = Tolerance(clearance);
        var (best, other) = (double.MaxValue, double.MaxValue);
        var (otherX, otherZ) = (0, 0);
        foreach (var (cx, cz) in candidates)
        {
            var away = ((cx - fromX) * (cx - fromX)) + ((cz - fromZ) * (cz - fromZ));

            // Rounding moves a candidate at most three centimetres; skip those that cannot win.
            var reach = Math.Sqrt(away) - 3;
            var limit = query.Filter is null ? best : Math.Max(best, other);
            if (limit < double.MaxValue && reach > 0 && reach * reach >= limit)
            {
                continue;
            }

            if (!Witness(leaf, shape, in goal, clearance, tolerance, cx, cz, out var wx, out var wz))
            {
                if (goal.Contains(cx, cz) && shape.Distance(cx - box.MinX, cz - box.MinZ) <= 1e-6)
                {
                    query.Unwitnessed = true;
                }

                continue;
            }

            var distance = ((wx - fromX) * (wx - fromX)) + ((wz - fromZ) * (wz - fromZ));
            if (query.Filter is null || query.Filter.Accepts(wx, wz))
            {
                if (distance < best || (distance == best && (wx, wz).CompareTo((x, z)) < 0))
                {
                    (best, x, z) = (distance, wx, wz);
                }
            }
            else if (distance < other || (distance == other && (wx, wz).CompareTo((otherX, otherZ)) < 0))
            {
                (other, otherX, otherZ) = (distance, wx, wz);
            }
        }

        candidates.Clear();
        if (best < double.MaxValue)
        {
            return true;
        }

        if (other < double.MaxValue)
        {
            (x, z, rejected) = (otherX, otherZ, true);
            return true;
        }

        return false;
    }

    /// <summary>The first whole position within two centimetres of a candidate that qualifies.</summary>
    private static bool Witness(
        Summary leaf, Component shape, in ResolvedDestination goal, int clearance, double tolerance, double cx, double cz, out int x, out int z)
    {
        var box = leaf.Box;
        var (bx, bz) = ((long)Math.Round(cx), (long)Math.Round(cz));
        for (var ring = 0; ring <= 2; ring++)
        {
            for (var dz = -ring; dz <= ring; dz++)
            {
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != ring)
                    {
                        continue;
                    }

                    long px = bx + dx, pz = bz + dz;
                    double lx = px - box.MinX, lz = pz - box.MinZ;
                    if (px >= box.MinX && px <= box.MaxX && pz >= box.MinZ && pz <= box.MaxZ &&
                        goal.Contains(px, pz) && shape.Distance(lx, lz) <= tolerance && leaf.IsClear(lx, lz, lx, lz, clearance))
                    {
                        (x, z) = ((int)px, (int)pz);
                        return true;
                    }
                }
            }
        }

        (x, z) = (0, 0);
        return false;
    }
}
