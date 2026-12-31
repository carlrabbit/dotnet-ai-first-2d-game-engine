using Engine.Simulation;

namespace Engine.Navigation;

public sealed partial class NavigationService
{
    /// <summary>Shared stretches longer than this are tried at their ends as well.</summary>
    private const double LongStretch = 200;

    private long _labels;

    /// <summary>A corridor, then each of its legs in detail.</summary>
    private RouteStatus Route(
        SimContext context, Profile profile, NavPoint start, in ResolvedDestination goal, NavigationQuery query, NavigationDemand? demand)
    {
        while (true)
        {
            var status = Plan(context, profile, start, in goal, query, query.Corridor, out var expanded);
            if (status != RouteStatus.Success)
            {
                return status;
            }

            if (Assemble(profile, start, query, demand))
            {
                query.Expanded = expanded;
                return status;
            }

            // A leaf proved underivable in detail; it is unknown now, so another way is looked for.
            query.Points.Clear();
            query.Depends.Clear();
        }
    }

    private bool Assemble(Profile profile, NavPoint start, NavigationQuery query, NavigationDemand? demand)
    {
        var legs = query.Corridor.Legs;
        double x = start.X, z = start.Z, cost = 0;
        for (var i = 0; i < legs.Length; i++)
        {
            ref readonly var leg = ref legs[i];
            var ordinal = leg.Leaf.Context;
            if (Held(profile.Geometry, leg.Leaf) is not { } leaf || !RefineLeg(profile, leaf, in leg, query, out var meshed))
            {
                return false;
            }

            if (meshed)
            {
                demand?.Note(leaf);
            }

            foreach (var corner in query.Corners)
            {
                cost += Weigh(profile, ordinal, leaf.Materials, x, z, corner.X, corner.Z);
                (x, z) = corner;
            }

            if (query.Depends.Count == 0 || query.Depends[^1] != leg.Leaf)
            {
                query.Depends.Add(leg.Leaf);
            }

            if (leg.Connection >= 0)
            {
                // The entry and, in its own context, the exit.
                var next = legs[i + 1];
                (x, z) = (next.FromX, next.FromZ);
                query.Points.Add(new RouteWaypoint(next.Context, x, z, -1));
                cost += profile.Source.ConnectionCost;
            }
        }

        Simplify(query.Points, start);
        query.Cost = cost;
        return true;
    }

    /// <summary>
    /// Removes the points a leg boundary left in the middle of a straight stretch. A connection's entry and the
    /// exit that follows it are where the route leaves and rejoins walking: both stay, whatever their shape.
    /// </summary>
    private static void Simplify(List<RouteWaypoint> points, NavPoint start)
    {
        var kept = 0;
        double x = start.X, z = start.Z;
        var context = start.Context;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (i + 1 < points.Count && point.Connection < 0 && (kept == 0 || points[kept - 1].Connection < 0) && point.Context == context && points[i + 1].Context == context &&
                Geometry2.PointSegment(point.X, point.Z, x, z, points[i + 1].X, points[i + 1].Z) < 1e-6)
            {
                continue;
            }

            points[kept++] = point;
            (x, z, context) = (point.X, point.Z, point.Context);
        }

        points.RemoveRange(kept, points.Count - kept);
    }

    /// <summary>
    /// A* over the portals between the connected components of the leaves. A node is a component entered at a
    /// point of a shared stretch; how long the stretch is does not change how many points are tried. The
    /// connectivity is exact for the clearance adjusted free space, the costs are straight line estimates.
    /// </summary>
    private RouteStatus Plan(
        SimContext context,
        Profile profile,
        NavPoint start,
        in ResolvedDestination goal,
        NavigationQuery query,
        NavigationCorridor corridor,
        out int expanded)
    {
        query.Terminal = default;
        query.TerminalRejected = false;
        query.Unwitnessed = false;
        query.Points.Clear();
        query.Depends.Clear();
        query.Nodes.Clear();
        query.Index.Clear();
        query.Entered.Clear();
        query.Open.Clear();
        query.Path.Clear();
        corridor.Clear();
        query.Cost = 0;
        query.Expanded = expanded = 0;
        query.Crossings = 0;
        query.Dominated = 0;
        query.Detailed = 0;

        var startContext = Ordinal(start.Context);
        var goalContext = Ordinal(goal.Context);
        var exact = goal.IsPoint ? goal.Bounds() : default;
        var geometry = profile.Geometry;
        if (geometry.Domains[startContext] is null || geometry.Domains[goalContext] is null)
        {
            return RouteStatus.NoDomain;
        }

        corridor.Epoch = geometry.Epoch;
        var failed = false;
        if (!Attach(context, profile, startContext, start.X, start.Z, query, out var from, out var fromComponent, ref failed))
        {
            return failed ? RouteStatus.Unavailable : RouteStatus.InvalidStart;
        }

        // An exact point must be free ground of one component. Other geometry is met component by component.
        Summary to = null!;
        var toComponent = -1;
        if (goal.IsPoint && !Attach(context, profile, goalContext, exact.MinX, exact.MinZ, query, out to, out toComponent, ref failed))
        {
            return failed ? RouteStatus.Unavailable : RouteStatus.InvalidGoal;
        }

        var undirected = profile.Connections.Length == 0;
        if (undirected && goal.IsPoint)
        {
            // An earlier exhaustive search may already have told these two apart.
            var (a, b) = (from.Components[fromComponent], to.Components[toComponent]);
            bool known = a.LabelEpoch == geometry.Epoch, other = b.LabelEpoch == geometry.Epoch;
            if ((known || other) && !(known && other && a.Label == b.Label))
            {
                return RouteStatus.Unreachable;
            }
        }

        // A connection can jump any distance, so no distance bound holds while one is permitted.
        var heuristic = undirected ? profile.MinimumCost : 0;
        Push(query, default, new SearchNode
        {
            Leaf = from, Component = fromComponent, Context = startContext, X = start.X, Z = start.Z, Parent = -1, Connection = -1,
        }, in goal, heuristic);

        while (query.Open.TryDequeue(out var at, out _))
        {
            var node = query.Nodes[at];
            if (node.Closed)
            {
                continue;
            }

            if (node.Departure != 0)
            {
                node.Closed = true;
                query.Nodes[at] = node;
                Depart(context, profile, query, in node, in goal, heuristic, ref failed);
                continue;
            }

            if (node.Leaf is null)
            {
                query.Terminal = new NavPoint(goal.Context, (int)Math.Round(node.X), (int)Math.Round(node.Z));
                query.TerminalRejected = node.Rejected;
                Reconstruct(profile, query, corridor, at, start);
                return RouteStatus.Success;
            }

            node.Closed = true;
            query.Nodes[at] = node;
            if (Dominated(profile, query, at, ref node))
            {
                query.Dominated++;
                continue;
            }

            query.Expanded = ++expanded;
            Expand(context, profile, query, at, in node, to, toComponent, in goal, goalContext, heuristic, ref failed);
        }

        if (failed)
        {
            return RouteStatus.Unavailable;
        }

        if (undirected)
        {
            var label = ++_labels;
            foreach (ref readonly var node in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(query.Nodes))
            {
                if (node.Leaf is { } leaf)
                {
                    var component = leaf.Components[node.Component];
                    (component.Label, component.LabelEpoch) = (label, geometry.Epoch);
                }
            }
        }

        if (goal.IsPoint)
        {
            return RouteStatus.Unreachable;
        }

        // Only an answer about all acceptable ground may call the destination invalid or unreachable.
        if (query.Unwitnessed)
        {
            return RouteStatus.Unavailable;
        }

        var any = AnyTerminal(context, profile, goalContext, in goal, query, ref failed);
        return failed || query.Unwitnessed ? RouteStatus.Unavailable : any ? RouteStatus.Unreachable : RouteStatus.InvalidGoal;
    }

    /// <summary>
    /// Whether an entry already expanded into this component reaches this one at no more than it cost. By the
    /// triangle inequality any point beyond is then reached from there as cheaply, so reachability is unaffected
    /// and only the choice among the few crossing points offered per shared stretch can differ. It drops the
    /// entries another one explains, leaving a leaf's work at its exits times its independent entries. Where
    /// materials of other cost lie in the leaf, straight costs obey no such inequality and every entry counts.
    /// </summary>
    private bool Dominated(Profile profile, NavigationQuery query, int at, ref SearchNode node)
    {
        var leaf = node.Leaf!;
        var box = leaf.Box;
        if (Weighted(profile, leaf.Context, leaf.Materials, box.MinX, box.MinZ, box.MaxX, box.MaxZ))
        {
            return false;
        }

        var key = (leaf.Generation, node.Component);
        var latest = query.Entered.GetValueOrDefault(key);
        for (var i = latest; i != 0; i = query.Nodes[i - 1].Before)
        {
            var other = query.Nodes[i - 1];
            if (node.G >= other.G + (profile.DefaultCost * Geometry2.Distance(other.X, other.Z, node.X, node.Z)) - 1e-9)
            {
                return true;
            }
        }

        node.Before = latest;
        query.Nodes[at] = node;
        query.Entered[key] = at + 1;
        return false;
    }

    private void Expand(
        SimContext context,
        Profile profile,
        NavigationQuery query,
        int at,
        in SearchNode node,
        Summary goalLeaf,
        int goalComponent,
        in ResolvedDestination goal,
        int goalContext,
        double heuristic,
        ref bool failed)
    {
        var leaf = node.Leaf!;
        if (goal.IsPoint)
        {
            if (leaf == goalLeaf && node.Component == goalComponent)
            {
                var (gx, gz, _, _) = goal.Bounds();
                Reach(profile, query, at, in node, gx, gz, rejected: false);
            }
        }
        else if (node.Context == goalContext &&
            Terminal(context, profile, leaf, node.Component, in goal, node.X, node.Z, query, out var tx, out var tz, out var rejected))
        {
            Reach(profile, query, at, in node, tx, tz, rejected);
        }

        foreach (ref readonly var exit in AdjacencyOf(context, profile.Geometry, leaf, node.Component).Exits.AsSpan())
        {
            query.Crossings++;
            if (exit.Next.Unknown)
            {
                failed = true;
                continue;
            }

            Cross(profile, query, at, in node, in exit, in goal, heuristic);
        }

        if (profile.Departures[node.Context] is not { } departures)
        {
            return;
        }

        var tolerance = MeshBuilder.MeshRadius(profile.Source.Radius) - profile.Source.Radius + 1;
        var box = leaf.Box;
        query.Departing.Clear();
        departures.Query(box.MinX - tolerance, box.MinZ - tolerance, box.MaxX + tolerance, box.MaxZ + tolerance, query.Departing);
        foreach (var index in query.Departing)
        {
            // Nothing about either end is derived unless reaching the entry is cheaper than the goal.
            ref readonly var departure = ref departures.Items[index];
            Push(query, new StrategicKey(-1 - index, 0, leaf.Generation, node.Component, 0, 0, 0), new SearchNode
            {
                Leaf = leaf,
                Component = node.Component,
                Context = node.Context,
                X = departure.X,
                Z = departure.Z,
                Parent = at,
                Connection = -1,
                Departure = index + 1,
                G = node.G + Weigh(profile, node.Context, leaf.Materials, node.X, node.Z, departure.X, departure.Z),
            }, in goal, heuristic);
        }
    }

    /// <summary>Offers to end at a position of this node's component.</summary>
    private void Reach(Profile profile, NavigationQuery query, int at, in SearchNode node, double x, double z, bool rejected)
    {
        var reached = node.G + Weigh(profile, node.Context, node.Leaf!.Materials, node.X, node.Z, x, z);
        query.Nodes.Add(new SearchNode { Parent = at, G = reached, Context = node.Context, X = x, Z = z, Connection = -1, Rejected = rejected });
        query.Open.Enqueue(query.Nodes.Count - 1, rejected ? reached + 1e15 : reached);
    }

    /// <summary>Takes a connection whose entry is now the cheapest thing left: validates both ends.</summary>
    private void Depart(
        SimContext context,
        Profile profile,
        NavigationQuery query,
        in SearchNode waiting,
        in ResolvedDestination goal,
        double heuristic,
        ref bool failed)
    {
        var departure = profile.Departures[waiting.Context]!.Items[waiting.Departure - 1];
        if (!Resolve(context, profile, departure.Entry, query, out var from, out var fromComponent, ref failed) ||
            from != waiting.Leaf || fromComponent != waiting.Component ||
            !Resolve(context, profile, departure.Exit, query, out var to, out var toComponent, ref failed))
        {
            return;
        }

        var (_, x, z) = Endpoint(departure.Exit);
        Push(query, new StrategicKey(to.Generation, toComponent, from.Generation, fromComponent, -1 - departure.Entry, 0, 0), new SearchNode
        {
            Leaf = to,
            Component = toComponent,
            Context = to.Context,
            X = x,
            Z = z,
            EntryX = departure.X,
            EntryZ = departure.Z,
            Parent = waiting.Parent,
            Connection = departure.Connection,
            G = waiting.G + profile.Source.ConnectionCost,
        }, in goal, heuristic);
    }

    /// <summary>
    /// Offers a shared stretch at the point on the way to the goal, at its middle and, when long, near its ends.
    /// </summary>
    private void Cross(
        Profile profile,
        NavigationQuery query,
        int at,
        in SearchNode node,
        in Exit exit,
        in ResolvedDestination goal,
        double heuristic)
    {
        var (next, component, gate, own, other) = exit;
        var alongZ = gate.Ax == gate.Bx;
        var line = alongZ ? gate.Ax : gate.Az;
        var lo = alongZ ? Math.Min(gate.Az, gate.Bz) : Math.Min(gate.Ax, gate.Bx);
        var hi = alongZ ? Math.Max(gate.Az, gate.Bz) : Math.Max(gate.Ax, gate.Bx);

        // Where the straight way from here to the goal meets the line, kept within the stretch.
        var target = goal.Closest(node.X, node.Z);
        if (goal.IsPoint)
        {
            (target.X, target.Z, _, _) = goal.Bounds();
        }

        double across = alongZ ? target.X - node.X : target.Z - node.Z;
        var t = Math.Abs(across) > 1e-9 ? Math.Clamp((line - (alongZ ? node.X : node.Z)) / across, 0, 1) : 0;
        var toward = Math.Clamp(alongZ ? node.Z + ((target.Z - node.Z) * t) : node.X + ((target.X - node.X) * t), lo, hi);
        var long_ = hi - lo > LongStretch;
        Span<double> points = [toward, (lo + hi) / 2, lo + 1, hi - 1];
        var tried = long_ ? 4 : 2;
        for (var c = 0; c < tried; c++)
        {
            var p = points[c];
            if (c > 0 && Math.Abs(p - points[0]) < 1)
            {
                continue;
            }

            double x = alongZ ? line : p, z = alongZ ? p : line;
            // Keyed by the crossing itself: the point toward the goal differs with the entry it is seen from.
            Push(query, new StrategicKey(next.Generation, component, node.Leaf!.Generation, node.Component, own, other, (int)Math.Round(p)), new SearchNode
            {
                Leaf = next,
                Component = component,
                Context = node.Context,
                X = x,
                Z = z,
                Gate = gate,
                Parent = at,
                Connection = -1,
                G = node.G + Weigh(profile, node.Context, node.Leaf!.Materials, node.X, node.Z, x, z),
            }, in goal, heuristic);
        }
    }

    private static void Push(
        NavigationQuery query, StrategicKey key, SearchNode node, in ResolvedDestination goal, double heuristic)
    {
        // Distance to the whole acceptable set is a lower bound; the factor is zero where connections jump.
        var priority = node.G + (heuristic == 0 ? 0 : heuristic * goal.Distance(node.X, node.Z));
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

    /// <summary>The length of a segment, weighted by the materials it runs through.</summary>
    private double Weigh(Profile profile, int ordinal, int[] materials, double ax, double az, double bx, double bz)
    {
        var length = Geometry2.Distance(ax, az, bx, bz);
        if (materials.Length == 0)
        {
            return length * profile.DefaultCost;
        }

        var rects = Content.MaterialRegions(Content.Context(Content.Contexts[ordinal]));
        var cost = length * profile.DefaultCost;
        foreach (var index in materials)
        {
            ref readonly var rect = ref rects[index];
            double from = 0, to = 1;
            if (Geometry2.Clip(ax, az, bx - ax, bz - az, rect.MinX, rect.MinZ, rect.MaxX, rect.MaxZ, ref from, ref to))
            {
                cost += (to - from) * length * (profile.Cost(rect.Value) - profile.DefaultCost);
            }
        }

        return Math.Max(cost, length * profile.MinimumCost);
    }

    /// <summary>Whether a material of another cost than the default comes near a rectangle of the plane.</summary>
    private bool Weighted(Profile profile, int ordinal, int[] materials, double minX, double minZ, double maxX, double maxZ)
    {
        if (materials.Length == 0)
        {
            return false;
        }

        var rects = Content.MaterialRegions(Content.Context(Content.Contexts[ordinal]));
        foreach (var index in materials)
        {
            ref readonly var rect = ref rects[index];
            if (rect.MaxX > minX && rect.MinX < maxX && rect.MaxZ > minZ && rect.MinZ < maxZ && profile.Cost(rect.Value) != profile.DefaultCost)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A point of free space and its component. It must keep the profile's clearance; lying within the rounding
    /// margin of the boundary, it may be that far outside the component itself.
    /// </summary>
    private bool Attach(
        SimContext context,
        Profile profile,
        int ordinal,
        double x,
        double z,
        NavigationQuery query,
        out Summary leaf,
        out int component,
        ref bool failed)
    {
        var radius = profile.Source.Radius;
        var tolerance = MeshBuilder.MeshRadius(radius) - radius + 1;
        (leaf, component) = (null!, -1);
        if (Tree(context, profile.Geometry, ordinal) is not { } tree)
        {
            return false;
        }

        query.Near.Clear();
        Gather(
            context, profile.Geometry, tree, ordinal, tree.Root,
            x - tolerance, z - tolerance, x + tolerance, z + tolerance, touching: true, query.Near);
        var best = double.MaxValue;
        foreach (var candidate in query.Near)
        {
            if (candidate.Unknown)
            {
                failed = true;
                continue;
            }

            for (var c = 0; c < candidate.Components.Length; c++)
            {
                var distance = candidate.Components[c].Distance(x - candidate.Box.MinX, z - candidate.Box.MinZ);
                if (distance <= tolerance && distance < best)
                {
                    (leaf, component, best) = (candidate, c, distance);
                }
            }
        }

        return component >= 0 && Clear(context, profile.Geometry, ordinal, x, z, x, z, radius);
    }

    private void Reconstruct(Profile profile, NavigationQuery query, NavigationCorridor corridor, int goalNode, NavPoint start)
    {
        var goal = query.Terminal;
        for (var at = goalNode; at >= 0; at = query.Nodes[at].Parent)
        {
            query.Path.Add(at);
        }

        query.Path.Reverse();
        var legs = corridor.List;
        query.Gates.Clear();
        var first = query.Nodes[query.Path[0]];
        var (leaf, component) = (first.Leaf!, first.Component);
        var terrain = start.Context;
        double x = start.X, z = start.Z;
        for (var i = 1; i < query.Path.Count; i++)
        {
            var node = query.Nodes[query.Path[i]];
            if (node.Leaf is not { } next)
            {
                break;
            }

            if (node.Connection >= 0)
            {
                legs.Add(new CorridorLeg(terrain, x, z, node.EntryX, node.EntryZ, node.Connection, leaf.Dependency, component));
                query.Gates.Add(default);
                terrain = Content.Context(Content.Contexts[node.Context]);
            }
            else
            {
                var gate = node.Gate;
                legs.Add(new CorridorLeg(terrain, x, z, node.X, node.Z, -1, leaf.Dependency, component)
                {
                    Portal = new PortalInterval(gate.Ax, gate.Az, gate.Bx, gate.Bz),
                });
                query.Gates.Add(gate);
            }

            (x, z, leaf, component) = (node.X, node.Z, next, node.Component);
        }

        legs.Add(new CorridorLeg(terrain, x, z, goal.X, goal.Z, -1, leaf.Dependency, component));
        query.Gates.Add(default);
        Straighten(profile, query, corridor);
    }

    /// <summary>
    /// Moves the crossing points of each run of legs onto the taut line through its shared stretches, which
    /// each leaf being a rectangle makes valid. Left alone where materials make a bent line the better one.
    /// </summary>
    private void Straighten(Profile profile, NavigationQuery query, NavigationCorridor corridor)
    {
        var legs = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(corridor.List);
        for (var a = 0; a < legs.Length;)
        {
            var b = a;
            while (b + 1 < legs.Length && legs[b].Connection < 0)
            {
                b++;
            }

            if (b > a && !WeightedRun(profile, legs[a..(b + 1)]))
            {
                query.Portals.Clear();
                for (var i = a; i < b; i++)
                {
                    query.Portals.Add(query.Gates[i]);
                }

                Funnel(query, legs[a].FromX, legs[a].FromZ, legs[b].ToX, legs[b].ToZ);
                var (at, px, pz) = (0, legs[a].FromX, legs[a].FromZ);
                for (var i = a; i < b; i++)
                {
                    var gate = query.Gates[i];
                    var alongZ = gate.Ax == gate.Bx;
                    var line = alongZ ? gate.Ax : gate.Az;

                    // Advance along the taut line to the piece that reaches this stretch's line.
                    while (at + 1 < query.Corners.Count &&
                        (line - (alongZ ? px : pz)) * (line - (alongZ ? query.Corners[at].X : query.Corners[at].Z)) > 0)
                    {
                        (px, pz) = query.Corners[at++];
                    }

                    var (qx, qz) = query.Corners[at];
                    var span = alongZ ? qx - px : qz - pz;
                    var t = Math.Abs(span) > 1e-9 ? Math.Clamp((line - (alongZ ? px : pz)) / span, 0, 1) : 0;
                    var p = alongZ
                        ? Math.Clamp(pz + ((qz - pz) * t), Math.Min(gate.Az, gate.Bz), Math.Max(gate.Az, gate.Bz))
                        : Math.Clamp(px + ((qx - px) * t), Math.Min(gate.Ax, gate.Bx), Math.Max(gate.Ax, gate.Bx));
                    double x = alongZ ? line : p, z = alongZ ? p : line;
                    legs[i] = legs[i] with { ToX = x, ToZ = z };
                    legs[i + 1] = legs[i + 1] with { FromX = x, FromZ = z };
                }
            }

            a = b + 1;
        }

        query.Portals.Clear();
    }

    private bool WeightedRun(Profile profile, ReadOnlySpan<CorridorLeg> run)
    {
        foreach (ref readonly var leg in run)
        {
            var box = leg.Leaf;
            if (Held(profile.Geometry, in box) is { } leaf &&
                Weighted(profile, box.Context, leaf.Materials, box.MinX, box.MinZ, box.MaxX, box.MaxZ))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The points of one leg after its start, in the query's corners and appended to its waypoints: straight
    /// where that keeps the mesh's clearance and costs nothing extra, else through the leaf's detail mesh.
    /// </summary>
    private bool RefineLeg(Profile profile, Summary leaf, in CorridorLeg leg, NavigationQuery query, out bool meshed)
    {
        meshed = false;
        query.Corners.Clear();
        var box = leaf.Box;
        var radius = profile.Source.Radius;
        double ax = leg.FromX - box.MinX, az = leg.FromZ - box.MinZ, bx = leg.ToX - box.MinX, bz = leg.ToZ - box.MinZ;
        if ((Geometry2.Distance(ax, az, bx, bz) < 1e-3 || leaf.IsClear(ax, az, bx, bz, radius + MeshBuilder.Slack)) &&
            !Weighted(
                profile, leaf.Context, leaf.Materials,
                Math.Min(leg.FromX, leg.ToX), Math.Min(leg.FromZ, leg.ToZ),
                Math.Max(leg.FromX, leg.ToX) + 1e-3, Math.Max(leg.FromZ, leg.ToZ) + 1e-3))
        {
            query.Corners.Add((leg.ToX, leg.ToZ));
        }
        else
        {
            if (Detail(leaf) is not { } mesh)
            {
                return false;
            }

            meshed = true;
            var tolerance = MeshBuilder.MeshRadius(radius) - radius + 1;
            var from = mesh.Locate(ax, az, tolerance);
            var to = mesh.Locate(bx, bz, tolerance);
            if (from < 0 || to < 0 || !Traverse(profile, leaf, mesh, query, from, ax, az, to, bx, bz))
            {
                // A component's points are always joined in its mesh; if not, the mesh is wrong.
                leaf.DetailFailure = "the mesh does not join two points of one component";
                return false;
            }
        }

        foreach (var (x, z) in query.Corners)
        {
            var last = query.Points.Count == 0 ? default : query.Points[^1];
            if (query.Points.Count == 0 || !Same(last.X, last.Z, x, z) || last.Context != leg.Context)
            {
                query.Points.Add(new RouteWaypoint(leg.Context, x, z, -1));
            }
        }

        if (leg.Connection >= 0)
        {
            if (query.Points.Count == 0 || !Same(query.Points[^1].X, query.Points[^1].Z, leg.ToX, leg.ToZ) || query.Points[^1].Connection >= 0)
            {
                query.Points.Add(new RouteWaypoint(leg.Context, leg.ToX, leg.ToZ, -1));
            }

            query.Points[^1] = query.Points[^1] with { Connection = leg.Connection };
        }

        return true;
    }

    /// <summary>
    /// A* over the triangles of one mesh between two points, then the corridor pulled straight into the
    /// query's corners, in world coordinates.
    /// </summary>
    private bool Traverse(
        Profile profile, Summary leaf, DetailMesh mesh, NavigationQuery query, int from, double ax, double az, int to, double bx, double bz)
    {
        query.MeshNodes.Clear();
        query.MeshIndex.Clear();
        query.MeshOpen.Clear();
        double ox = leaf.Box.MinX, oz = leaf.Box.MinZ;
        query.MeshNodes.Add(new MeshNode { Triangle = from, X = ax, Z = az, Parent = -1 });
        query.MeshOpen.Enqueue(0, 0);
        Span<double> points = stackalloc double[4];
        while (query.MeshOpen.TryDequeue(out var at, out _))
        {
            var node = query.MeshNodes[at];
            if (node.Closed)
            {
                continue;
            }

            if (node.Triangle < 0)
            {
                query.Path.Clear();
                for (var i = query.MeshNodes[at].Parent; i >= 0; i = query.MeshNodes[i].Parent)
                {
                    query.Path.Add(i);
                }

                query.Portals.Clear();
                for (var i = query.Path.Count - 2; i >= 0; i--)
                {
                    var portal = query.MeshNodes[query.Path[i]].Portal;
                    query.Portals.Add(new Segment(portal.Ax + ox, portal.Az + oz, portal.Bx + ox, portal.Bz + oz));
                }

                Funnel(query, ax + ox, az + oz, bx + ox, bz + oz);
                query.Portals.Clear();
                return true;
            }

            node.Closed = true;
            query.MeshNodes[at] = node;
            query.Detailed++;
            var triangle = node.Triangle;
            var material = mesh.Material[triangle];
            var cost = profile.Cost(material);
            if (triangle == to)
            {
                var reached = node.G + (Geometry2.Distance(node.X, node.Z, bx, bz) * cost);
                query.MeshNodes.Add(new MeshNode { Triangle = -1, Parent = at, G = reached });
                query.MeshOpen.Enqueue(query.MeshNodes.Count - 1, reached);
            }

            for (var i = mesh.First[triangle]; i < mesh.First[triangle + 1]; i++)
            {
                var link = mesh.Links[i];
                var width = Geometry2.Distance(link.Rx, link.Rz, link.Lx, link.Lz);
                double dx = link.Lx - link.Rx, dz = link.Lz - link.Rz;
                var count = 1;
                points[0] = 0.5;
                if (width > 800)
                {
                    // The ends and the point nearest the goal, whatever the length.
                    points[1] = Math.Min(0.5, 1 / width);
                    points[2] = 1 - points[1];
                    points[3] = Math.Clamp((((bx - link.Rx) * dx) + ((bz - link.Rz) * dz)) / (width * width), points[1], points[2]);
                    count = 4;
                }

                for (var piece = 0; piece < count; piece++)
                {
                    double x = link.Rx + (dx * points[piece]), z = link.Rz + (dz * points[piece]);
                    var g = node.G + (Geometry2.Distance(node.X, node.Z, x, z) * cost);
                    var priority = g + (profile.MinimumCost * Geometry2.Distance(x, z, bx, bz));
                    var next = new MeshNode
                    {
                        Triangle = link.To, X = x, Z = z, Portal = new Segment(link.Rx, link.Rz, link.Lx, link.Lz), Parent = at, G = g,
                    };
                    var key = (triangle, link.To, piece);
                    if (query.MeshIndex.TryGetValue(key, out var known))
                    {
                        var old = query.MeshNodes[known];
                        if (!old.Closed && old.G > g)
                        {
                            query.MeshNodes[known] = next;
                            query.MeshOpen.Enqueue(known, priority);
                        }

                        continue;
                    }

                    query.MeshIndex.Add(key, query.MeshNodes.Count);
                    query.MeshNodes.Add(next);
                    query.MeshOpen.Enqueue(query.MeshNodes.Count - 1, priority);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The shortest path through the collected portals from one point to another (the simple stupid funnel
    /// algorithm), leaving its corners and the end in the query's corners.
    /// </summary>
    private static void Funnel(NavigationQuery query, double sx, double sz, double ex, double ez)
    {
        var portals = query.Portals;
        query.Corners.Clear();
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
                    Corner(query, lx, lz);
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
                    Corner(query, rx, rz);
                    (ax, az, apex) = (rx, rz, right);
                    (rx, rz, right, lx, lz, left) = (ax, az, apex, ax, az, apex);
                    i = apex;
                }
            }
        }

        portals.Clear();
        Corner(query, ex, ez);
    }

    private static void Corner(NavigationQuery query, double x, double z)
    {
        if (query.Corners.Count == 0 || !Same(query.Corners[^1].X, query.Corners[^1].Z, x, z))
        {
            query.Corners.Add((x, z));
        }
    }

    private static bool Same(double ax, double az, double bx, double bz) => Math.Abs(ax - bx) < 1e-3 && Math.Abs(az - bz) < 1e-3;

    private static double Turn(double ox, double oz, double ax, double az, double bx, double bz) =>
        ((ax - ox) * (bz - oz)) - ((az - oz) * (bx - ox));
}
