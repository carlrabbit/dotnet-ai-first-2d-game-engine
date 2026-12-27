using Engine.Gameplay;
using Engine.Simulation;

namespace Engine.Navigation;

public sealed partial class MovementService
{
    /// <summary>The longest stretch integrated at one material's speed, in centimetres.</summary>
    public const double IntegrationStep = 25;

    private const int SweepCell = 400;

    // Derived and reused: retired with their requests, pooled, never a history. A buffer holds its corridor and
    // the legs refined from the current one on, with whatever detail meshes those needed.
    private readonly Dictionary<EntityId, RouteBuffer> _routes = [];
    private readonly Stack<RouteBuffer> _pool = new();
    private readonly NavigationQuery _query = new();
    private readonly List<EntityId> _moving = [];
    private readonly List<EntityId> _stale = [];
    private readonly List<Proposal> _proposals = [];
    private readonly List<(double X, double Z)> _path = [];
    private readonly List<Sweep> _sweeps = [];
    private readonly Dictionary<long, int> _sweepCells = [];
    private readonly List<(int Sweep, int Next)> _sweepLinks = [];
    private readonly SpatialResults _others = new(64);
    private readonly Lock _gate = new();
    private long _routeSerial;

    /// <summary>The periodic movement batch; schedule of its own, registered by <see cref="Compose"/>.</summary>
    public Operation<PeriodicTick, CommitResult> Step => _step ??= Operation.Define<PeriodicTick, CommitResult>(
        "movement.step",
        AccessSet.Union(
            AccessSet.Of([Access.Write(_bodies), Access.Write(Movers), .. _groups.Select(g => g.RootClaim)]),
            _navigation.ReadAccess),
        Advance);

    private Operation<PeriodicTick, CommitResult>? _step;

    /// <summary>Derived route buffers in use and pooled.</summary>
    public (int Live, int Pooled) Routes
    {
        get
        {
            lock (_gate)
            {
                return (_routes.Count, _pool.Count);
            }
        }
    }

    /// <summary>Releases pooled buffers and scratch capacity, and the meshes live routes hold.</summary>
    public void Trim()
    {
        lock (_gate)
        {
            foreach (var buffer in _routes.Values)
            {
                buffer.Drop(_navigation, int.MaxValue);
            }

            _pool.Clear();
            _pool.TrimExcess();
            _query.TrimExcess();
            _routes.TrimExcess();
            _sweeps.TrimExcess();
            _sweepCells.TrimExcess();
            _sweepLinks.TrimExcess();
            _moving.TrimExcess();
            _proposals.TrimExcess();
            _navigation.Reclaim();
        }
    }

    private void Retire(EntityId actor)
    {
        lock (_gate)
        {
            if (_routes.Remove(actor, out var buffer))
            {
                buffer.Drop(_navigation, int.MaxValue);
                buffer.Corridor.Clear();
                _pool.Push(buffer);
            }
        }
    }

    private CommitResult Advance(SimContext context, PeriodicTick tick)
    {
        // One batch at a time owns the scratch; the lock is released before the commit.
        lock (_gate)
        {
            Propose(context);

            // The batch is over: meshes its movers no longer hold go now, not between two of them.
            _navigation.Reclaim();
        }

        // Proposals were evaluated against committed state and are published together or not at all.
        return context.Atomic(this, static (scope, service) =>
        {
            var movers = scope.Write(service.Movers);
            var bodies = scope.Write(service._bodies);
            foreach (ref readonly var p in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(service._proposals))
            {
                if (p.Body is { } body)
                {
                    bodies.Set(p.Actor, body);
                }

                movers.Set(p.Actor, p.Mover);
            }

            return Decision.Commit;
        });
    }

    private void Propose(SimContext context)
    {
        _moving.Clear();
        _proposals.Clear();
        _sweeps.Clear();
        _sweepCells.Clear();
        _sweepLinks.Clear();
        var movers = context.Read(Movers);
        foreach (var actor in movers)
        {
            var mover = movers.Get(actor);
            if (mover.Intent != MovementIntent.None && !mover.Terminal && mover.Status is MovementStatus.Active or MovementStatus.Blocked)
            {
                _moving.Add(actor);
            }
        }

        // Retire what no request names any more, also after destruction.
        _stale.Clear();
        foreach (var (actor, buffer) in _routes)
        {
            if (!context.IsAlive(actor) || !movers.TryGet(actor, out var mover) || mover.Token != buffer.Token ||
                mover.Request != buffer.Request || mover.Terminal)
            {
                _stale.Add(actor);
            }
            else if (mover.Status is not (MovementStatus.Active or MovementStatus.Blocked) || !Running(context, actor, mover.Owner, out _))
            {
                // Waiting or suspended: the corridor stays, the detail is derived again on resumption.
                buffer.Drop(_navigation, int.MaxValue);
            }
        }

        foreach (var actor in _stale)
        {
            Retire(actor);
        }

        // Entity order: the earlier of two conflicting actors wins, whatever the storage order.
        _moving.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        foreach (var actor in _moving)
        {
            var mover = movers.Get(actor);
            if (!Running(context, actor, mover.Owner, out var changed))
            {
                continue;
            }

            var from = mover.Since > changed ? mover.Since : changed;
            var seconds = (context.Now - from).Microseconds / 1e6;
            if (seconds > 0)
            {
                _proposals.Add(Propose(context, actor, in mover, seconds));
            }
        }
    }

    private Proposal Propose(SimContext context, EntityId actor, in Mover mover, double seconds)
    {
        var policy = _policies[mover.Policy];
        var now = context.Now;
        if (!context.Read(_bodies).TryGet(actor, out var body) ||
            !context.Read(_navigation.Members).TryGet(actor, out var member) || member.Role != NavigationRole.Actor)
        {
            return Stop(actor, in mover, policy, MovementReason.InvalidStart, now);
        }

        var ordinal = System.Numerics.BitOperations.TrailingZeroCount(member.Contexts);
        var terrain = _navigation.Content.Context(_navigation.Content.Contexts[ordinal]);
        double px = body.Position.X, pz = body.Position.Z;
        if (!_navigation.IsClear(context, policy.Profile, terrain, px, pz, px, pz))
        {
            // A structural change closed over the actor: nothing teleports it out.
            return Stop(actor, in mover, policy, MovementReason.InvalidStart, now);
        }

        var next = mover;
        double x = px + mover.FractionX, z = pz + mover.FractionZ;
        var arrived = false;
        var entry = -1;
        var entryAtTo = false;
        _path.Clear();
        _path.Add((px, pz));
        if (mover.Intent == MovementIntent.Direction)
        {
            var remaining = seconds;
            for (var i = 0; remaining > 1e-9 && i < 100_000; i++)
            {
                var speed = SpeedAt(policy, terrain, x, z, mover.DirectionX, mover.DirectionZ, IntegrationStep);
                var step = Math.Min(IntegrationStep, speed * remaining);
                x += mover.DirectionX * step;
                z += mover.DirectionZ * step;
                remaining -= step / speed;
            }
        }
        else
        {
            if (!Route(context, actor, policy, terrain, in mover, body.Position, out var route, out var reason))
            {
                return reason is MovementReason.Unreachable or MovementReason.InvalidGoal or MovementReason.NoDomain
                    ? Proposal.Of(actor, mover with
                    {
                        Status = MovementStatus.Unreachable, Reason = reason, Terminal = true, Since = now, FractionX = 0, FractionZ = 0,
                    })
                    : Stop(actor, in mover, policy, reason, now);
            }

            var same = route.Serial == mover.Route;
            var leg = same ? mover.Leg : 0;
            var waypoint = same ? mover.Waypoint : 0;
            route.Drop(_navigation, leg);
            var legs = route.Corridor.Legs.Length;
            var remaining = seconds;
            for (var i = 0; leg < legs && i < 100_000; i++)
            {
                if (!Load(context, policy, route, leg))
                {
                    Retire(actor);
                    return Stop(actor, in mover, policy, MovementReason.Unavailable, now);
                }

                var points = route.Leg(leg);
                if (waypoint >= points.Length)
                {
                    (leg, waypoint) = (leg + 1, 0);
                    continue;
                }

                var target = points[waypoint];
                double dx = target.X - x, dz = target.Z - z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance > 1e-6)
                {
                    if (remaining <= 1e-9)
                    {
                        break;
                    }

                    (dx, dz) = (dx / distance, dz / distance);
                    var length = Math.Min(distance, IntegrationStep);
                    var speed = SpeedAt(policy, terrain, x, z, dx, dz, length);
                    var step = Math.Min(length, speed * remaining);
                    remaining -= step / speed;
                    if (step < distance - 1e-9)
                    {
                        x += dx * step;
                        z += dz * step;
                        continue;
                    }

                    (x, z) = (target.X, target.Z);
                }

                if (target.Connection >= 0)
                {
                    // Stop at the entry; the next leg starts at the exit.
                    entry = target.Connection;
                    var from = _navigation.Content.Connections[entry].From;
                    entryAtTo = target.Context != from.Context || target.X != from.Position.X || target.Z != from.Position.Z;
                    break;
                }

                if (++waypoint < points.Length || leg + 1 < legs)
                {
                    _path.Add((x, z));
                }
            }

            arrived = leg >= legs;
            next = next with { Route = route.Serial, Leg = leg, Waypoint = waypoint };
        }

        if (!(Math.Abs(x) < int.MaxValue && Math.Abs(z) < int.MaxValue))
        {
            return Stop(actor, in mover, policy, MovementReason.Obstructed, now);
        }

        int rx = (int)Math.Round(x), rz = (int)Math.Round(z);
        if (arrived)
        {
            (rx, rz) = (mover.Goal.X, mover.Goal.Z);
        }

        _path.Add((rx, rz));
        if (!Free(context, actor, policy, terrain, in body))
        {
            return Stop(actor, in mover, policy, MovementReason.Obstructed, now);
        }

        next = next with
        {
            Status = MovementStatus.Active,
            Reason = MovementReason.None,
            Blocked = 0,
            Since = now,
            FractionX = arrived || entry >= 0 ? 0 : x - rx,
            FractionZ = arrived || entry >= 0 ? 0 : z - rz,
        };
        if (arrived)
        {
            next = next with { Intent = MovementIntent.None, Status = MovementStatus.Arrived, Terminal = true };
        }
        else if (entry >= 0)
        {
            next = next with
            {
                Status = MovementStatus.AwaitingTransition, Connection = entry, EntryAtTo = entryAtTo, Transition = mover.Transition + 1,
            };
        }

        // Only an actor that leaves its place sweeps: one that stays is judged as any stationary actor.
        var own = (Filter: policy.Source.CollisionCategories, Categories: CategoriesOf(in body));
        if (Leaves(body.Position))
        {
            Claim(terrain, policy.Radius, own.Filter, own.Categories);
        }

        var moved = rx != body.Position.X || rz != body.Position.Z;
        return new Proposal(actor, moved ? body with { Position = new WorldPosition(rx, body.Position.Y, rz) } : null, next);
    }

    /// <summary>A step that was not taken: the pose stays, its time is spent, and no displacement builds up.</summary>
    private static Proposal Stop(EntityId actor, in Mover mover, Compiled policy, MovementReason reason, SimulationInstant now)
    {
        var blocked = mover.Blocked + 1;
        return Proposal.Of(actor, mover with
        {
            Status = MovementStatus.Blocked,
            Reason = reason,
            Blocked = blocked,
            Terminal = blocked > policy.Source.BlockedRetries,
            FractionX = 0,
            FractionZ = 0,
            Since = now,
        });
    }

    private double SpeedAt(Compiled policy, TerrainContextId context, double x, double z, double dx, double dz, double length)
    {
        var mx = x + (dx * length / 2);
        var mz = z + (dz * length / 2);
        var material = Math.Abs(mx) < int.MaxValue && Math.Abs(mz) < int.MaxValue
            ? _navigation.Content.MaterialAt(context, (int)Math.Floor(mx), (int)Math.Floor(mz))
            : -1;
        return policy.Speed(material);
    }

    /// <summary>The corridor of the actor's request: the one held while it is current, else planned anew.</summary>
    private bool Route(
        SimContext context,
        EntityId actor,
        Compiled policy,
        TerrainContextId terrain,
        in Mover mover,
        WorldPosition position,
        out RouteBuffer route,
        out MovementReason reason)
    {
        reason = MovementReason.None;
        if (_routes.TryGetValue(actor, out route!) && route.Serial == mover.Route && route.Token == mover.Token &&
            _navigation.Revalidate(context, policy.Profile, route.Corridor, mover.Leg))
        {
            return true;
        }

        if (route is null)
        {
            if (!_pool.TryPop(out route!))
            {
                route = new RouteBuffer();
            }

            _routes.Add(actor, route);
        }

        route.Drop(_navigation, int.MaxValue);
        var status = _navigation.Plan(
            context, policy.Profile, new NavPoint(terrain, position.X, position.Z), mover.Goal, _query, route.Corridor);
        if (status != RouteStatus.Success)
        {
            Retire(actor);
            reason = status switch
            {
                RouteStatus.Unreachable => MovementReason.Unreachable,
                RouteStatus.InvalidGoal => MovementReason.InvalidGoal,
                RouteStatus.NoDomain => MovementReason.NoDomain,
                RouteStatus.InvalidStart => MovementReason.InvalidStart,
                _ => MovementReason.Unavailable,
            };
            return false;
        }

        route.Start(++_routeSerial, mover.Token, mover.Request);
        return true;
    }

    /// <summary>Refines the corridor's legs up to <paramref name="leg"/> into the buffer.</summary>
    private bool Load(SimContext context, Compiled policy, RouteBuffer route, int leg)
    {
        while (route.End <= leg)
        {
            if (!_navigation.RefineHeld(context, policy.Profile, route.Corridor, route.End, _query, out var held))
            {
                return false;
            }

            route.Append(_query.Waypoints, held);
        }

        return true;
    }

    /// <summary>Whether the whole path keeps clear of walls, committed actors and accepted sweeps.</summary>
    private bool Free(SimContext context, EntityId actor, Compiled policy, TerrainContextId terrain, in SpatialBody body)
    {
        var categories = CategoriesOf(in body);
        for (var i = 1; i < _path.Count; i++)
        {
            var (ax, az) = _path[i - 1];
            var (bx, bz) = _path[i];
            if ((ax == bx && az == bz && _path.Count > 2) ||
                (_navigation.IsClear(context, policy.Profile, terrain, ax, az, bx, bz) &&
                 !Collides(context, actor, policy, terrain, ax, az, bx, bz) &&
                 !Crosses(terrain, policy.Radius, policy.Source.CollisionCategories, categories, ax, az, bx, bz)))
            {
                continue;
            }

            return false;
        }

        return true;
    }

    private bool Occupied(SimContext context, EntityId actor, Compiled policy, TerrainContextId terrain, int x, int z)
    {
        lock (_gate)
        {
            return Collides(context, actor, policy, terrain, x, z, x, z, starting: false);
        }
    }

    /// <summary>
    /// Every other actor of the context is taken where it was committed, whether or not it moves this step,
    /// so that a refused mover never turns out to stand in a place already given away.
    /// </summary>
    private bool Collides(
        SimContext context,
        EntityId actor,
        Compiled policy,
        TerrainContextId terrain,
        double ax,
        double az,
        double bx,
        double bz,
        bool starting = true)
    {
        var reach = policy.Radius + _largestRadius + 1;
        var area = new SpatialArea(
            Saturate(Math.Floor(Math.Min(ax, bx) - reach)), Saturate(Math.Floor(Math.Min(az, bz) - reach)),
            Saturate(Math.Ceiling(Math.Max(ax, bx) + reach)), Saturate(Math.Ceiling(Math.Max(az, bz) + reach)));
        context.Spatial(_bodies).Query(in area, _others, policy.Source.CollisionCategories);
        var members = context.Read(_navigation.Members);
        var bodies = context.Read(_bodies);
        var movers = context.Read(Movers);
        var bit = 1UL << (terrain.Value - 1);
        var own = starting ? bodies.Get(actor).Position : default;
        foreach (var other in _others.Items)
        {
            if (other == actor || !members.TryGet(other, out var member) || member.Role != NavigationRole.Actor || member.Contexts != bit)
            {
                continue;
            }

            var body = bodies.Get(other);
            double distance, separation, initial;
            var masked = false;
            if (movers.TryGet(other, out var mover) && mover.Status != MovementStatus.Released)
            {
                double cx = body.Position.X, cz = body.Position.Z;
                separation = policy.Radius + _policies[mover.Policy].Radius;
                distance = Geometry2.PointSegment(cx, cz, ax, az, bx, bz);
                initial = starting ? Geometry2.PointSegment(cx, cz, own.X, own.Z, own.X, own.Z) : double.MaxValue;
            }
            else
            {
                masked = true;
                separation = policy.Radius;
                distance = MaskDistance(in body, policy.CollisionRole, ax, az, bx, bz);
                initial = starting ? MaskDistance(in body, policy.CollisionRole, own.X, own.Z, own.X, own.Z) : double.MaxValue;
            }

            // Actors that already overlap may only move apart.
            if (distance < separation - 1e-6 && (initial >= separation || distance < initial - 1e-6))
            {
                return true;
            }

            // Inside a mask every distance is zero, so there the depth below its surface must not grow.
            if (masked && initial <= 0 && distance <= 0 && Deepens(in body, policy.CollisionRole, own, ax, az, bx, bz))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Distance from a segment to the occupied cells of a body's map, in the body's own frame.</summary>
    private double MaskDistance(in SpatialBody body, int role, double ax, double az, double bx, double bz)
    {
        var state = _navigation.Catalog.Find(body.Definition, body.State)!;
        if (state.Geometry[role].Mask is not { Count: > 0 } mask)
        {
            return double.MaxValue;
        }

        var turn = SpatialGeometry.Turn(state.BakedYaw - (double)body.Yaw.Degrees);
        var (x0, z0) = SpatialGeometry.Rotate(turn, ax - body.Position.X, az - body.Position.Z);
        var (x1, z1) = SpatialGeometry.Rotate(turn, bx - body.Position.X, bz - body.Position.Z);
        var cell = mask.CellCentimeters;
        var best = double.MaxValue;
        for (var row = mask.MinRow; row <= mask.MaxRow; row++)
        {
            for (var column = mask.Next(row, mask.MinColumn, mask.MaxColumn); column >= 0; column = mask.Next(row, column + 1, mask.MaxColumn))
            {
                double left = (mask.OffsetX + column) * cell, top = (mask.OffsetZ + row) * cell;
                double right = left + cell, bottom = top + cell;
                if (x0 >= left && x0 <= right && z0 >= top && z0 <= bottom)
                {
                    return 0;
                }

                best = Math.Min(best, Geometry2.SegmentSegment(x0, z0, x1, z1, left, top, right, top));
                best = Math.Min(best, Geometry2.SegmentSegment(x0, z0, x1, z1, right, top, right, bottom));
                best = Math.Min(best, Geometry2.SegmentSegment(x0, z0, x1, z1, right, bottom, left, bottom));
                best = Math.Min(best, Geometry2.SegmentSegment(x0, z0, x1, z1, left, bottom, left, top));
            }
        }

        return best;
    }

    /// <summary>
    /// Whether a segment goes further below the surface of a body's map than <paramref name="own"/> lies. It is
    /// sampled every centimetre and at its end; as committed positions are segment ends, depth never builds up.
    /// </summary>
    private bool Deepens(in SpatialBody body, int role, WorldPosition own, double ax, double az, double bx, double bz)
    {
        var state = _navigation.Catalog.Find(body.Definition, body.State)!;
        var mask = state.Geometry[role].Mask!;
        var turn = SpatialGeometry.Turn(state.BakedYaw - (double)body.Yaw.Degrees);
        var (ox, oz) = SpatialGeometry.Rotate(turn, (double)own.X - body.Position.X, (double)own.Z - body.Position.Z);
        var (x0, z0) = SpatialGeometry.Rotate(turn, ax - body.Position.X, az - body.Position.Z);
        var (x1, z1) = SpatialGeometry.Rotate(turn, bx - body.Position.X, bz - body.Position.Z);
        var limit = Depth(mask, ox, oz) + 1e-6;
        var samples = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((z1 - z0) * (z1 - z0)))));
        for (var i = 1; i <= samples; i++)
        {
            var t = (double)i / samples;
            if (Depth(mask, x0 + ((x1 - x0) * t), z0 + ((z1 - z0) * t)) > limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How far a local point lies from the nearest free ground of a map; 0 outside its occupied cells.</summary>
    private static double Depth(GroundMask mask, double x, double z)
    {
        var cell = (double)mask.CellCentimeters;
        var column = (int)Math.Floor(x / cell) - mask.OffsetX;
        var row = (int)Math.Floor(z / cell) - mask.OffsetZ;
        if (!mask.IsSet(column, row))
        {
            return 0;
        }

        // Rings of cells around the point, until none further out can be nearer. Beyond the map all is free.
        var best = double.MaxValue;
        for (var ring = 1; (ring - 1) * cell < best; ring++)
        {
            for (var r = row - ring; r <= row + ring; r++)
            {
                var stride = r == row - ring || r == row + ring ? 1 : 2 * ring;
                for (var c = column - ring; c <= column + ring; c += stride)
                {
                    if (mask.IsSet(c, r))
                    {
                        continue;
                    }

                    double left = (mask.OffsetX + c) * cell, top = (mask.OffsetZ + r) * cell;
                    var dx = Math.Max(0, Math.Max(left - x, x - left - cell));
                    var dz = Math.Max(0, Math.Max(top - z, z - top - cell));
                    best = Math.Min(best, Math.Sqrt((dx * dx) + (dz * dz)));
                }
            }
        }

        return best;
    }

    private uint CategoriesOf(in SpatialBody body) => _navigation.Catalog.Find(body.Definition, body.State)!.Categories;

    /// <summary>The spatial query's rule: the unrestricted filter matches every body, also one without categories.</summary>
    private static bool Matches(uint filter, uint categories) =>
        filter == SpatialReader.AllCategories || (filter & categories) != 0;

    private static int Saturate(double value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static int Cell(double value) => (int)Math.Floor(value / SweepCell);

    private bool Crosses(
        TerrainContextId terrain, double radius, uint filter, uint categories, double ax, double az, double bx, double bz)
    {
        if (_sweeps.Count == 0)
        {
            return false;
        }

        var reach = radius + _largestRadius;
        for (var cz = Cell(Math.Min(az, bz) - reach); cz <= Cell(Math.Max(az, bz) + reach); cz++)
        {
            for (var cx = Cell(Math.Min(ax, bx) - reach); cx <= Cell(Math.Max(ax, bx) + reach); cx++)
            {
                if (!_sweepCells.TryGetValue(NavigationService.Key(cx, cz), out var link))
                {
                    continue;
                }

                for (; link >= 0; link = _sweepLinks[link].Next)
                {
                    var s = _sweeps[_sweepLinks[link].Sweep];
                    // Either side's policy is enough: an accepted path is protected from those it ignores too.
                    if (s.Context == terrain.Value && (Matches(filter, s.Categories) || Matches(s.Filter, categories)) &&
                        Geometry2.SegmentSegment(ax, az, bx, bz, s.Ax, s.Az, s.Bx, s.Bz) < radius + s.Radius - 1e-6)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool Leaves(WorldPosition from)
    {
        foreach (var (x, z) in _path)
        {
            if (x != from.X || z != from.Z)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Records the accepted path, so that later actors cannot cross it.</summary>
    private void Claim(TerrainContextId terrain, double radius, uint filter, uint categories)
    {
        for (var i = 1; i < _path.Count; i++)
        {
            var (ax, az) = _path[i - 1];
            var (bx, bz) = _path[i];
            var index = _sweeps.Count;
            _sweeps.Add(new Sweep(terrain.Value, radius, filter, categories, ax, az, bx, bz));
            for (var cz = Cell(Math.Min(az, bz)); cz <= Cell(Math.Max(az, bz)); cz++)
            {
                for (var cx = Cell(Math.Min(ax, bx)); cx <= Cell(Math.Max(ax, bx)); cx++)
                {
                    var key = NavigationService.Key(cx, cz);
                    var head = _sweepCells.TryGetValue(key, out var first) ? first : -1;
                    _sweepCells[key] = _sweepLinks.Count;
                    _sweepLinks.Add((index, head));
                }
            }
        }
    }

    private readonly record struct Sweep(
        int Context, double Radius, uint Filter, uint Categories, double Ax, double Az, double Bx, double Bz);

    private readonly record struct Proposal(EntityId Actor, SpatialBody? Body, Mover Mover)
    {
        public static Proposal Of(EntityId actor, Mover mover) => new(actor, null, mover);
    }

    /// <summary>A corridor and the waypoints of consecutive legs of it, from the current one on.</summary>
    private sealed class RouteBuffer
    {
        private readonly List<RouteWaypoint> _points = [];
        private readonly List<(int Count, Summary? Held)> _loaded = [];
        private int _first;

        public NavigationCorridor Corridor { get; } = new();

        public long Serial { get; private set; }

        public long Token { get; private set; }

        public long Request { get; private set; }

        /// <summary>The first leg not refined yet.</summary>
        public int End => _first + _loaded.Count;

        public void Start(long serial, long token, long request) => (Serial, Token, Request, _first) = (serial, token, request, 0);

        public void Append(ReadOnlySpan<RouteWaypoint> points, Summary? held)
        {
            _points.AddRange(points);
            _loaded.Add((points.Length, held));
        }

        public ReadOnlySpan<RouteWaypoint> Leg(int leg)
        {
            var start = 0;
            for (var i = 0; i < leg - _first; i++)
            {
                start += _loaded[i].Count;
            }

            return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_points).Slice(start, _loaded[leg - _first].Count);
        }

        /// <summary>
        /// Lets go of the legs before <paramref name="leg"/> and their demand; past the last refined one, of all.
        /// Refinement then continues from <paramref name="leg"/>, or from the first of what was dropped.
        /// </summary>
        public void Drop(NavigationService navigation, int leg)
        {
            var count = Math.Clamp(leg - _first, 0, _loaded.Count);
            var points = 0;
            for (var i = 0; i < count; i++)
            {
                points += _loaded[i].Count;
                if (_loaded[i].Held is { } held)
                {
                    navigation.Release(held);
                }
            }

            _points.RemoveRange(0, points);
            _loaded.RemoveRange(0, count);
            _first += count;

            // Jumping ahead of everything refined leaves nothing to skip over.
            if (_loaded.Count == 0 && leg != int.MaxValue)
            {
                _first = leg;
            }
        }
    }
}
