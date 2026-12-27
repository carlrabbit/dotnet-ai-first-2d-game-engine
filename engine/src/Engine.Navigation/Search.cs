using Engine.Simulation;

namespace Engine.Navigation;

public sealed partial class NavigationService
{
    /// <summary>
    /// A* over portals. A node is a portal stretch of at most <see cref="PortalSpacing"/>, priced at its middle;
    /// each triangle has one material, so a step costs its length times that material. The corridor of the
    /// result is then pulled straight. The route is good, not provably shortest.
    /// </summary>
    private RouteStatus Search(SimContext context, Profile profile, NavPoint start, NavPoint goal, NavigationQuery query)
    {
        query.Clear();
        var startContext = Ordinal(start.Context);
        var goalContext = Ordinal(goal.Context);
        var geometry = profile.Geometry;
        if (geometry.Domains[startContext] is null || geometry.Domains[goalContext] is null)
        {
            return RouteStatus.NoDomain;
        }

        var failed = false;
        if (!Attach(context, profile, startContext, start.X, start.Z, out var from, out var fromTriangle, ref failed))
        {
            return failed ? RouteStatus.Unavailable : RouteStatus.InvalidStart;
        }

        if (!Attach(context, profile, goalContext, goal.X, goal.Z, out var to, out var toTriangle, ref failed))
        {
            return failed ? RouteStatus.Unavailable : RouteStatus.InvalidGoal;
        }

        var ends = LocateConnections(context, profile, query, ref failed);

        // A connection can jump any distance, so no distance bound holds while one is permitted.
        var heuristic = ends == 0 ? profile.MinimumCost : 0;
        Push(query, default, new SearchNode
        {
            Region = from, Triangle = fromTriangle, Context = startContext, X = start.X, Z = start.Z, Parent = -1, Connection = -1,
        }, goal, heuristic);

        while (query.Open.TryDequeue(out var at, out _))
        {
            var node = query.Nodes[at];
            if (node.Closed)
            {
                continue;
            }

            if (node.Region is null)
            {
                Reconstruct(query, at, start, goal);
                query.Cost = node.G;
                return RouteStatus.Success;
            }

            node.Closed = true;
            query.Nodes[at] = node;
            query.Expanded++;
            Expand(context, profile, query, at, in node, to, toTriangle, goal, heuristic, ends, ref failed);
        }

        return failed ? RouteStatus.Unavailable : RouteStatus.Unreachable;
    }

    private void Expand(
        SimContext context,
        Profile profile,
        NavigationQuery query,
        int at,
        in SearchNode node,
        Region goalRegion,
        int goalTriangle,
        NavPoint goal,
        double heuristic,
        int ends,
        ref bool failed)
    {
        var region = node.Region!;
        var triangle = node.Triangle;
        var cost = profile.Cost(region.Material[triangle]);
        if (region == goalRegion && triangle == goalTriangle)
        {
            var reached = node.G + (Distance(node.X, node.Z, goal.X, goal.Z) * cost);
            query.Nodes.Add(new SearchNode { Parent = at, G = reached, Context = node.Context, Connection = -1 });
            query.Open.Enqueue(query.Nodes.Count - 1, reached);
        }

        for (var i = region.First[triangle]; i < region.First[triangle + 1]; i++)
        {
            var link = region.Links[i];
            var right = (X: region.OriginX + link.Rx, Z: region.OriginZ + link.Rz);
            var left = (X: region.OriginX + link.Lx, Z: region.OriginZ + link.Lz);
            if (link.To >= 0)
            {
                Cross(query, at, in node, cost, region, link.To, new Segment(right.X, right.Z, left.X, left.Z), goal, heuristic);
                continue;
            }

            // Sides are west, east, south, north; the neighbor's opposite side is the side with the low bit flipped.
            var side = -1 - link.To;
            var x = (int)Math.Round(region.OriginX / RegionSize) + (side == 0 ? -1 : side == 1 ? 1 : 0);
            var z = (int)Math.Round(region.OriginZ / RegionSize) + (side == 2 ? -1 : side == 3 ? 1 : 0);
            if (RegionAt(context, profile.Geometry, node.Context, x, z) is not { } next)
            {
                continue;
            }

            if (next.Failure is not null)
            {
                failed = true;
                continue;
            }

            var alongZ = side < 2;
            var lo = alongZ ? Math.Min(link.Rz, link.Lz) : Math.Min(link.Rx, link.Lx);
            var hi = alongZ ? Math.Max(link.Rz, link.Lz) : Math.Max(link.Rx, link.Lx);
            var others = next.Sides[side ^ 1];
            var first = 0;
            var count = others.Length;
            while (count > 0)
            {
                var half = count / 2;
                if (others[first + half].Hi <= lo)
                {
                    first += half + 1;
                    count -= half + 1;
                }
                else
                {
                    count = half;
                }
            }

            for (var k = first; k < others.Length && others[k].Lo < hi; k++)
            {
                var a = Math.Max(lo, others[k].Lo);
                var b = Math.Min(hi, others[k].Hi);
                if (b - a <= 0.01)
                {
                    continue;
                }

                // Right is the low end when leaving east or north, the high end when leaving west or south.
                var (r, l) = side is 1 or 2 ? (a, b) : (b, a);
                var portal = alongZ
                    ? new Segment(right.X, region.OriginZ + r, right.X, region.OriginZ + l)
                    : new Segment(region.OriginX + r, right.Z, region.OriginX + l, right.Z);
                Cross(query, at, in node, cost, next, others[k].Triangle, portal, goal, heuristic);
            }
        }

        for (var e = 0; e < ends; e++)
        {
            ref readonly var end = ref query.Ends[e];
            if (end.From != region || end.FromTriangle != triangle)
            {
                continue;
            }

            Push(query, new NodeKey(end.To.Revision, end.ToTriangle, region.Revision, triangle, -1 - e), new SearchNode
            {
                Region = end.To,
                Triangle = end.ToTriangle,
                Context = end.To.Context,
                X = end.ToX,
                Z = end.ToZ,
                EntryX = end.FromX,
                EntryZ = end.FromZ,
                Parent = at,
                Connection = end.Connection,
                G = node.G + (Distance(node.X, node.Z, end.FromX, end.FromZ) * cost) + profile.Source.ConnectionCost,
            }, goal, heuristic);
        }
    }

    private void Cross(
        NavigationQuery query,
        int at,
        in SearchNode node,
        double cost,
        Region next,
        int triangle,
        Segment portal,
        NavPoint goal,
        double heuristic)
    {
        var width = Distance(portal.Ax, portal.Az, portal.Bx, portal.Bz);
        var pieces = Math.Max(1, (int)Math.Ceiling(width / PortalSpacing));
        for (var p = 0; p < pieces; p++)
        {
            var t = (p + 0.5) / pieces;
            var x = portal.Ax + ((portal.Bx - portal.Ax) * t);
            var z = portal.Az + ((portal.Bz - portal.Az) * t);
            Push(query, new NodeKey(next.Revision, triangle, node.Region!.Revision, node.Triangle, p), new SearchNode
            {
                Region = next,
                Triangle = triangle,
                Context = node.Context,
                X = x,
                Z = z,
                Portal = portal,
                Parent = at,
                Connection = -1,
                G = node.G + (Distance(node.X, node.Z, x, z) * cost),
            }, goal, heuristic);
        }
    }

    private static void Push(NavigationQuery query, NodeKey key, SearchNode node, NavPoint goal, double heuristic)
    {
        var priority = node.G + (heuristic * Distance(node.X, node.Z, goal.X, goal.Z));
        if (key != default && query.Index.TryGetValue(key, out var known))
        {
            var old = query.Nodes[known];
            if (old.Closed || old.G <= node.G)
            {
                return;
            }

            query.Nodes[known] = node;
            query.Open.Enqueue(known, priority);
            return;
        }

        if (key != default)
        {
            query.Index.Add(key, query.Nodes.Count);
        }

        query.Nodes.Add(node);
        query.Open.Enqueue(query.Nodes.Count - 1, priority);
    }

    private static double Distance(double ax, double az, double bx, double bz) =>
        Math.Sqrt(((bx - ax) * (bx - ax)) + ((bz - az) * (bz - az)));

    /// <summary>
    /// A point of free space and its triangle. It must keep the profile's clearance; lying within the mesh's
    /// rounding margin of the boundary, it may be that far outside the mesh itself.
    /// </summary>
    private bool Attach(
        SimContext context, Profile profile, int ordinal, double x, double z, out Region region, out int triangle, ref bool failed)
    {
        var radius = profile.Source.Radius;
        var tolerance = RegionBuilder.MeshRadius(radius) - radius + 1;
        (region, triangle) = (null!, -1);
        var best = double.MaxValue;
        for (var rz = RegionOf(z - tolerance); rz <= RegionOf(z + tolerance); rz++)
        {
            for (var rx = RegionOf(x - tolerance); rx <= RegionOf(x + tolerance); rx++)
            {
                if (RegionAt(context, profile.Geometry, ordinal, rx, rz) is not { } candidate)
                {
                    continue;
                }

                if (candidate.Failure is not null)
                {
                    failed = true;
                    continue;
                }

                var found = candidate.Locate(x - candidate.OriginX, z - candidate.OriginZ, tolerance, out var distance);
                if (found >= 0 && distance < best)
                {
                    (region, triangle, best) = (candidate, found, distance);
                }
            }
        }

        return triangle >= 0 && Clear(context, profile, ordinal, x, z, x, z);
    }

    private int LocateConnections(SimContext context, Profile profile, NavigationQuery query, ref bool failed)
    {
        var count = 0;
        if (query.Ends.Length < profile.Connections.Length * 2)
        {
            query.Ends = new LinkEnd[profile.Connections.Length * 2];
        }

        foreach (var index in profile.Connections)
        {
            var connection = Content.Connections[index];
            var a = connection.From;
            var b = connection.To;
            int ac = a.Context.Value - 1, bc = b.Context.Value - 1;
            if (!Attach(context, profile, ac, a.Position.X, a.Position.Z, out var ar, out var at, ref failed) ||
                !Attach(context, profile, bc, b.Position.X, b.Position.Z, out var br, out var bt, ref failed))
            {
                continue;
            }

            query.Ends[count++] = new LinkEnd(index, ar, at, a.Position.X, a.Position.Z, br, bt, b.Position.X, b.Position.Z);
            if (connection.Bidirectional)
            {
                query.Ends[count++] = new LinkEnd(index, br, bt, b.Position.X, b.Position.Z, ar, at, a.Position.X, a.Position.Z);
            }
        }

        return count;
    }

    private void Reconstruct(NavigationQuery query, int goalNode, NavPoint start, NavPoint goal)
    {
        for (var at = goalNode; at >= 0; at = query.Nodes[at].Parent)
        {
            query.Path.Add(at);
        }

        query.Path.Reverse();
        double x = start.X, z = start.Z;
        var context = start.Context;
        for (var i = 0; i < query.Path.Count; i++)
        {
            var node = query.Nodes[query.Path[i]];
            if (node.Region is { } region)
            {
                Depend(query, region);
            }

            if (i == 0 || node.Region is null)
            {
                continue;
            }

            if (node.Connection >= 0)
            {
                Funnel(query, context, x, z, node.EntryX, node.EntryZ);
                if (query.Points.Count == 0 || query.Points[^1].X != node.EntryX || query.Points[^1].Z != node.EntryZ || query.Points[^1].Connection >= 0)
                {
                    query.Points.Add(new RouteWaypoint(context, node.EntryX, node.EntryZ, -1));
                }

                query.Points[^1] = query.Points[^1] with { Connection = node.Connection };
                context = Content.Context(Content.Contexts[node.Context]);
                (x, z) = (node.X, node.Z);
                query.Points.Add(new RouteWaypoint(context, x, z, -1));
                query.Portals.Clear();
            }
            else
            {
                query.Portals.Add(node.Portal);
            }
        }

        Funnel(query, context, x, z, goal.X, goal.Z);
        if (query.Points.Count == 0 || query.Points[^1].X != goal.X || query.Points[^1].Z != goal.Z || query.Points[^1].Connection >= 0)
        {
            query.Points.Add(new RouteWaypoint(context, goal.X, goal.Z, -1));
        }

        query.Portals.Clear();
    }

    private void Depend(NavigationQuery query, Region region)
    {
        var (x, z) = ((int)Math.Round(region.OriginX / RegionSize), (int)Math.Round(region.OriginZ / RegionSize));
        foreach (var known in query.Depends)
        {
            if (known.Context == region.Context && known.X == x && known.Z == z)
            {
                return;
            }
        }

        query.Depends.Add(new RouteDependency(region.Context, x, z, query.Stamp));
    }

    /// <summary>
    /// The shortest path through the collected portals from one point to another (the simple stupid funnel
    /// algorithm), appending its corners and the end.
    /// </summary>
    private static void Funnel(NavigationQuery query, TerrainContextId context, double sx, double sz, double ex, double ez)
    {
        var portals = query.Portals;
        portals.Add(new Segment(ex, ez, ex, ez));
        double ax = sx, az = sz, rx = sx, rz = sz, lx = sx, lz = sz;
        int apex = -1, right = -1, left = -1;
        for (var i = 0; i < portals.Count; i++)
        {
            var portal = portals[i];

            // A side the apex stands on is already crossed; seen edge on it would collapse the funnel.
            if (i < portals.Count - 1 && Same(ax, az, rx, rz) && Same(ax, az, lx, lz) &&
                Geometry2.PointSegment(ax, az, portal.Ax, portal.Az, portal.Bx, portal.Bz) < 1e-3)
            {
                continue;
            }

            // Positive means counterclockwise, to the walker's left.
            if (Turn(ax, az, rx, rz, portal.Ax, portal.Az) >= 0)
            {
                if (Same(ax, az, rx, rz) || Turn(ax, az, lx, lz, portal.Ax, portal.Az) < 0)
                {
                    (rx, rz, right) = (portal.Ax, portal.Az, i);
                }
                else
                {
                    Corner(query, context, lx, lz);
                    (ax, az, apex) = (lx, lz, left);
                    (rx, rz, right, lx, lz, left) = (ax, az, apex, ax, az, apex);
                    i = apex;
                    continue;
                }
            }

            if (Turn(ax, az, lx, lz, portal.Bx, portal.Bz) <= 0)
            {
                if (Same(ax, az, lx, lz) || Turn(ax, az, rx, rz, portal.Bx, portal.Bz) > 0)
                {
                    (lx, lz, left) = (portal.Bx, portal.Bz, i);
                }
                else
                {
                    Corner(query, context, rx, rz);
                    (ax, az, apex) = (rx, rz, right);
                    (rx, rz, right, lx, lz, left) = (ax, az, apex, ax, az, apex);
                    i = apex;
                }
            }
        }

        portals.Clear();
        Corner(query, context, ex, ez);
    }

    private static void Corner(NavigationQuery query, TerrainContextId context, double x, double z)
    {
        if (query.Points.Count == 0 || !Same(query.Points[^1].X, query.Points[^1].Z, x, z) || query.Points[^1].Context != context)
        {
            query.Points.Add(new RouteWaypoint(context, x, z, -1));
        }
    }

    private static bool Same(double ax, double az, double bx, double bz) => Math.Abs(ax - bx) < 1e-3 && Math.Abs(az - bz) < 1e-3;

    private static double Turn(double ox, double oz, double ax, double az, double bx, double bz) =>
        ((ax - ox) * (bz - oz)) - ((az - oz) * (bx - ox));
}
