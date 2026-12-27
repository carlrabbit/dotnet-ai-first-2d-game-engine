using Engine.Gameplay;
using Engine.Simulation;

namespace Engine.Navigation;

public sealed partial class MovementService
{
    /// <summary>The longest stretch integrated at one material's speed, in centimetres.</summary>
    public const double IntegrationStep = 25;

    private const int SweepCell = 400;

    // Derived and reused: retired with their requests, pooled, never a history.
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

    /// <summary>Releases pooled buffers and scratch capacity.</summary>
    public void Trim()
    {
        lock (_gate)
        {
            _pool.Clear();
            _pool.TrimExcess();
            _query.TrimExcess();
            _routes.TrimExcess();
            _sweeps.TrimExcess();
            _sweepCells.TrimExcess();
            _sweepLinks.TrimExcess();
            _moving.TrimExcess();
            _proposals.TrimExcess();
        }
    }

    private void Retire(EntityId actor)
    {
        lock (_gate)
        {
            if (_routes.Remove(actor, out var buffer))
            {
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
            if (!context.IsAlive(actor) || !movers.TryGet(actor, out var mover) || mover.Token != buffer.Token || mover.Terminal)
            {
                _stale.Add(actor);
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

            next = next with { Route = route.Serial, Waypoint = route.Serial == mover.Route ? mover.Waypoint : 0 };
            var waypoint = next.Waypoint;
            var remaining = seconds;
            for (var i = 0; waypoint < route.Count && i < 100_000; i++)
            {
                var target = route.Points[waypoint];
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
                    // Stop at the entry; the waypoint after it is the exit.
                    entry = target.Connection;
                    break;
                }

                if (++waypoint < route.Count)
                {
                    _path.Add((x, z));
                }
            }

            arrived = waypoint >= route.Count;
            next = next with { Waypoint = waypoint };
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
        if (!Free(context, actor, policy, terrain))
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
            next = next with { Status = MovementStatus.AwaitingTransition, Connection = entry, Transition = mover.Transition + 1 };
        }

        Claim(terrain, policy.Radius);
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
            _navigation.Revalidate(context, policy.Profile, route.Dependencies.AsSpan(0, route.DependencyCount)))
        {
            return true;
        }

        var status = _navigation.Find(context, policy.Profile, new NavPoint(terrain, position.X, position.Z), mover.Goal, _query);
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

        if (route is null)
        {
            if (!_pool.TryPop(out route!))
            {
                route = new RouteBuffer();
            }

            _routes.Add(actor, route);
        }

        route.Fill(_query, ++_routeSerial, mover.Token);
        return true;
    }

    /// <summary>Whether the whole path keeps clear of walls, committed actors and accepted sweeps.</summary>
    private bool Free(SimContext context, EntityId actor, Compiled policy, TerrainContextId terrain)
    {
        for (var i = 1; i < _path.Count; i++)
        {
            var (ax, az) = _path[i - 1];
            var (bx, bz) = _path[i];
            if ((ax == bx && az == bz && _path.Count > 2) ||
                (_navigation.IsClear(context, policy.Profile, terrain, ax, az, bx, bz) &&
                 !Collides(context, actor, policy, terrain, ax, az, bx, bz) &&
                 !Crosses(terrain, policy.Radius, ax, az, bx, bz)))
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
            if (movers.TryGet(other, out var mover) && mover.Status != MovementStatus.Released)
            {
                double cx = body.Position.X, cz = body.Position.Z;
                separation = policy.Radius + _policies[mover.Policy].Radius;
                distance = Geometry2.PointSegment(cx, cz, ax, az, bx, bz);
                initial = starting ? Geometry2.PointSegment(cx, cz, own.X, own.Z, own.X, own.Z) : double.MaxValue;
            }
            else
            {
                separation = policy.Radius;
                distance = MaskDistance(in body, policy.CollisionRole, ax, az, bx, bz);
                initial = starting ? MaskDistance(in body, policy.CollisionRole, own.X, own.Z, own.X, own.Z) : double.MaxValue;
            }

            // Actors that already overlap may only move apart.
            if (distance < separation - 1e-6 && (initial >= separation || distance < initial - 1e-6))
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

    private static int Saturate(double value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private static int Cell(double value) => (int)Math.Floor(value / SweepCell);

    private bool Crosses(TerrainContextId terrain, double radius, double ax, double az, double bx, double bz)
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
                    if (s.Context == terrain.Value &&
                        Geometry2.SegmentSegment(ax, az, bx, bz, s.Ax, s.Az, s.Bx, s.Bz) < radius + s.Radius - 1e-6)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>Records the accepted path, so that later actors cannot cross it.</summary>
    private void Claim(TerrainContextId terrain, double radius)
    {
        for (var i = 1; i < _path.Count; i++)
        {
            var (ax, az) = _path[i - 1];
            var (bx, bz) = _path[i];
            var index = _sweeps.Count;
            _sweeps.Add(new Sweep(terrain.Value, radius, ax, az, bx, bz));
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

    private readonly record struct Sweep(int Context, double Radius, double Ax, double Az, double Bx, double Bz);

    private readonly record struct Proposal(EntityId Actor, SpatialBody? Body, Mover Mover)
    {
        public static Proposal Of(EntityId actor, Mover mover) => new(actor, null, mover);
    }

    private sealed class RouteBuffer
    {
        public RouteWaypoint[] Points = new RouteWaypoint[8];
        public RouteDependency[] Dependencies = new RouteDependency[4];

        public int Count { get; private set; }

        public int DependencyCount { get; private set; }

        public long Serial { get; private set; }

        public long Token { get; private set; }

        public void Fill(NavigationQuery query, long serial, long token)
        {
            var points = query.Waypoints;
            var depends = query.Dependencies;
            if (points.Length > Points.Length)
            {
                Points = new RouteWaypoint[Math.Max(points.Length, Points.Length * 2)];
            }

            if (depends.Length > Dependencies.Length)
            {
                Dependencies = new RouteDependency[Math.Max(depends.Length, Dependencies.Length * 2)];
            }

            points.CopyTo(Points);
            depends.CopyTo(Dependencies);
            (Count, DependencyCount, Serial, Token) = (points.Length, depends.Length, serial, token);
        }
    }
}
