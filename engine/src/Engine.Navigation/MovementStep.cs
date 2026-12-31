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
    private readonly NavigationCorridor _spare = new();
    private readonly List<EntityId> _moving = [];
    private readonly List<EntityId> _stale = [];
    private readonly List<Proposal> _proposals = [];
    // The batch's paths, one run of timed points a proposal, and the cells they cross.
    private readonly List<PathPoint> _path = [];
    private readonly Dictionary<long, int> _sweepCells = [];
    private readonly List<(int Proposal, int Next)> _sweepLinks = [];
    private readonly List<int> _oversize = [];
    private readonly List<int> _seen = [];
    private readonly List<int> _found = [];
    private readonly List<int> _restricted = [];
    private readonly Dictionary<EntityId, int> _sweeping = [];
    private readonly SpatialResults _others = new(64);
    private double _largestRadius;
    private int _search;
    private readonly Lock _gate = new();
    private long _routeSerial;
    private Occupancy? _occupancy;

    // How long an actor whose whole destination is taken waits before it looks again for another way there.
    private static readonly SimulationDuration ReselectPause = SimulationDuration.FromSeconds(1);

    /// <summary>The periodic movement batch; schedule of its own, registered by <see cref="Compose"/>.</summary>
    public Operation<PeriodicTick, CommitResult> Step => _step ??= Operation.Define<PeriodicTick, CommitResult>(
        "movement.step",
        AccessSet.Union(
            AccessSet.Of([Access.Write(_bodies), Access.Write(Movers), Access.Read(Interactions), .. _groups.Select(g => g.RootClaim)]),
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
            _path.TrimExcess();
            _sweepCells.TrimExcess();
            _sweepLinks.TrimExcess();
            _oversize.TrimExcess();
            _seen.TrimExcess();
            _found.TrimExcess();
            _restricted.TrimExcess();
            _sweeping.TrimExcess();
            _stale.TrimExcess();
            _moving.TrimExcess();
            _proposals.TrimExcess();
            _occupancy?.Trim();
            _grid.Trim();
            _waiting.TrimExcess();
            _granted.TrimExcess();
            _spare.TrimExcess();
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
        var result = context.Atomic(this, static (scope, service) =>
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

        if (result.IsCommitted)
        {
            lock (_gate)
            {
                // Where each route's actor is now meant to stand; anywhere else next time is a deviation.
                foreach (ref readonly var p in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_proposals))
                {
                    if (p.Body is { } body)
                    {
                        Arrive(p.Actor, body.Position.X, body.Position.Z);
                        if (Accepted is { } trace)
                        {
                            Trace(trace, context.Now, in p);
                        }
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// For independent verification only: each committed path as physical resolution laid it out in time. Instants
    /// are seconds of semantic time; the actor stands before the first and after the last. Null costs nothing.
    /// </summary>
    internal Action<AcceptedPath>? Accepted { get; set; }

    internal readonly record struct AcceptedPath(EntityId Actor, (double At, double X, double Z)[] Points);

    private void Trace(Action<AcceptedPath> trace, SimulationInstant now, in Proposal proposal)
    {
        var start = ((now - default(SimulationInstant)).Microseconds / 1e6) - proposal.Seconds;
        var points = new (double, double, double)[proposal.Count];
        for (var i = 0; i < points.Length; i++)
        {
            var point = _path[proposal.First + i];
            points[i] = (start + point.T, point.X, point.Z);
        }

        trace(new AcceptedPath(proposal.Actor, points));
    }

    /// <summary>Records a move movement itself made, in another context when a transition made it.</summary>
    private void Arrive(EntityId actor, int x, int z, TerrainContextId context = default)
    {
        lock (_gate)
        {
            if (_routes.TryGetValue(actor, out var buffer))
            {
                (buffer.X, buffer.Z) = (x, z);
                if (context != default)
                {
                    buffer.Context = context;
                }
            }
        }
    }

    private void Propose(SimContext context)
    {
        _moving.Clear();
        _proposals.Clear();
        _path.Clear();
        _sweeping.Clear();
        _largestRadius = LargestRadius(context);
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

        // Entity order decides every tie, whatever the storage order.
        _moving.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        Grant(context);
        var spent = _grid.Work;
        foreach (var actor in _moving)
        {
            var mover = movers.Get(actor);
            if (!Running(context, actor, mover.Owner, out var changed))
            {
                continue;
            }

            // Suspended time counts neither as waiting nor against progress.
            mover = Timed(in mover, Suspension(context, actor, mover.Owner));
            var from = mover.Since > changed ? mover.Since : changed;
            var seconds = (context.Now - from).Microseconds / 1e6;
            if (seconds > 0)
            {
                _proposals.Add(Propose(context, actor, in mover, seconds));
            }

            // An allowance granted and not asked for is another's again.
            if (_granted.Remove(actor))
            {
                _reserved -= _options.SearchWork;
            }
        }

        _peakStepWork = (int)Math.Max(_peakStepWork, _grid.Work - spent);
        Resolve(context);
    }

    private Proposal Propose(SimContext context, EntityId actor, in Mover mover, double seconds)
    {
        var policy = _policies[mover.Policy];
        var now = context.Now;
        if (!context.Read(_bodies).TryGet(actor, out var body) ||
            !context.Read(_navigation.Members).TryGet(actor, out var member) || member.Role != NavigationRole.Actor ||
            !context.Read(Interactions).TryGet(actor, out var interaction))
        {
            return Stop(actor, in mover, policy, MovementReason.InvalidStart, seconds, now);
        }

        var ordinal = System.Numerics.BitOperations.TrailingZeroCount(member.Contexts);
        var terrain = _navigation.Content.Context(_navigation.Content.Contexts[ordinal]);
        double px = body.Position.X, pz = body.Position.Z;
        if (!_navigation.IsClear(context, policy.Profile, terrain, px, pz, px, pz))
        {
            // A structural change closed over the actor: nothing teleports it out.
            return Stop(actor, in mover, policy, MovementReason.InvalidStart, seconds, now);
        }

        var next = mover;
        double x = px + mover.FractionX, z = pz + mover.FractionZ;
        ResolvedDestination goal = default;
        if (mover.Intent == MovementIntent.Destination)
        {
            var placed = _navigation.Resolve(context, mover.Goal, out goal);
            if (placed != RouteStatus.Success)
            {
                return Proposal.Of(actor, Unreachable(
                    in mover, placed == RouteStatus.InvalidTarget ? MovementReason.InvalidTarget : MovementReason.InvalidGoal, now));
            }

            // Arrival is where the actor stands against the geometry as it is now.
            if (!goal.IsPoint && goal.Context == terrain && goal.Contains(px, pz))
            {
                return Proposal.Of(actor, Arrived(next with { Reason = MovementReason.None, Blocked = 0, Since = now }));
            }
        }

        var arrived = false;
        NavPoint terminal = default;
        var entry = -1;
        var entryAtTo = false;
        var remaining = seconds;
        var pace = 0.0;
        var first = _path.Count;
        var memory = mover.Maneuver;
        var strategy = _locomotions[mover.Locomotion];
        var steering = Steering.Follow();
        RouteBuffer? walked = null;
        var (atLeg, atWaypoint) = (0, 0);

        // Seconds are counted from the start of this actor's own span.
        _path.Add(new PathPoint(px, pz, 0));
        if (mover.Intent == MovementIntent.Direction)
        {
            if (!ReferenceEquals(strategy, Locomotion.Direct))
            {
                steering = Decide(
                    context, actor, policy, terrain, in body, interaction, in mover, strategy, ref memory,
                    x + (mover.DirectionX * 1000), z + (mover.DirectionZ * 1000), seconds, now);
                remaining = seconds * Math.Clamp(steering.SpeedScale, 0, 1);
                if (steering.Mode == SteeringMode.To)
                {
                    Straight(policy, terrain, ref x, ref z, steering.X, steering.Z, ref remaining, seconds, first);
                    remaining = 0;
                }
            }

            for (var i = 0; remaining > 1e-9 && i < 100_000; i++)
            {
                var speed = SpeedAt(policy, terrain, x, z, mover.DirectionX, mover.DirectionZ, IntegrationStep);
                if (i > 0 && speed != pace)
                {
                    _path.Add(new PathPoint(x, z, seconds - remaining));
                }

                pace = speed;
                var step = Math.Min(IntegrationStep, speed * remaining);
                x += mover.DirectionX * step;
                z += mover.DirectionZ * step;
                remaining -= step / speed;
            }
        }
        else
        {
            if (!Route(context, actor, policy, terrain, in mover, in goal, body.Position, out var route, out var reason))
            {
                _path.RemoveRange(first, _path.Count - first);
                return reason is MovementReason.Unreachable or MovementReason.InvalidGoal or MovementReason.NoDomain
                    ? Proposal.Of(actor, Unreachable(in mover, reason, now))
                    : Stop(actor, in mover, policy, reason, seconds, now);
            }

            var same = route.Serial == mover.Route;
            var leg = same ? mover.Leg : 0;
            var waypoint = same ? mover.Waypoint : 0;
            route.Drop(_navigation, leg);
            if (!goal.IsPoint && Reselect(context, actor, policy, terrain, route, in goal, in body, interaction, leg, x, z))
            {
                waypoint = 0;
                leg = route.Serial == mover.Route ? leg : 0;
                same = route.Serial == mover.Route;
            }

            // A new corridor starts the local behaviour afresh; a search still waits its turn.
            if (!same && mover.Route != 0)
            {
                memory = new Maneuver { DeferredSince = memory.DeferredSince, Data = memory.Data };
            }

            // A local path walked to its goal: the guidance goes on from there, not from where it was left.
            if (memory.Reconnect && Reached(in memory, x, z))
            {
                var at = _navigation.Locate(context, policy.Profile, route.Corridor, leg, terrain, x, z);
                if (at >= 0)
                {
                    route.Corridor.List[at] = route.Corridor.Legs[at] with { FromX = x, FromZ = z };
                    route.Rewind(_navigation, at);
                    (leg, waypoint) = (at, 0);
                }

                memory.Reconnect = false;
                memory.Path = default;
                memory.PathAt = 0;
            }

            // Off the straight guidance, it is taken up again from where the actor really is.
            if (memory.Deviated && !Rejoin(context, policy, terrain, route, ref leg, ref waypoint, x, z))
            {
                Retire(actor);
                _path.RemoveRange(first, _path.Count - first);
                return Stop(actor, mover with { Maneuver = memory with { Deviated = false } }, policy, MovementReason.Obstructed, seconds, now);
            }

            terminal = route.Terminal;
            walked = route;
            var legs = route.Corridor.Legs.Length;
            if (!ReferenceEquals(strategy, Locomotion.Direct) && leg < legs && Load(context, policy, route, leg))
            {
                var guide = route.Leg(leg);
                while (waypoint < guide.Length - 1 && guide[waypoint].Connection < 0 &&
                    Distance(x, z, guide[waypoint].X, guide[waypoint].Z) <= 1)
                {
                    waypoint++;
                }

                if (waypoint >= guide.Length && leg + 1 < legs)
                {
                    (leg, waypoint) = (leg + 1, 0);
                    guide = Load(context, policy, route, leg) ? route.Leg(leg) : default;
                }

                if (waypoint < guide.Length)
                {
                    steering = Decide(
                        context, actor, policy, terrain, in body, interaction, in mover, strategy, ref memory,
                        guide[waypoint].X, guide[waypoint].Z, seconds, now, route, goal, leg, waypoint);
                    remaining = seconds * Math.Clamp(steering.SpeedScale, 0, 1);
                    if (steering.Mode == SteeringMode.To)
                    {
                        Straight(policy, terrain, ref x, ref z, steering.X, steering.Z, ref remaining, seconds, first);
                        memory.Deviated = true;
                        remaining = 0;

                        // Points passed within a body's reach are done with when the way on is clear.
                        while (waypoint < route.Leg(leg).Length)
                        {
                            var point = route.Leg(leg)[waypoint];
                            var last = leg == legs - 1 && waypoint == route.Leg(leg).Length - 1;
                            var near = Distance(x, z, point.X, point.Z);

                            // A point somebody stands on is given up once the way past it is clear.
                            if (!last && point.Connection < 0 && Covered(point.X, point.Z, interaction.Radius))
                            {
                                var (ax, az) = waypoint + 1 < route.Leg(leg).Length
                                    ? (route.Leg(leg)[waypoint + 1].X, route.Leg(leg)[waypoint + 1].Z)
                                    : (route.Corridor.Legs[leg + 1].ToX, route.Corridor.Legs[leg + 1].ToZ);
                                if (_navigation.IsClear(context, policy.Profile, terrain, x, z, ax, az))
                                {
                                    waypoint++;
                                    continue;
                                }
                            }

                            if (near > (last || point.Connection >= 0 ? 0.75 : interaction.Radius) ||
                                (!last && point.Connection < 0 && near > 0.75 && waypoint + 1 < route.Leg(leg).Length &&
                                    !_navigation.IsClear(context, policy.Profile, terrain, x, z, route.Leg(leg)[waypoint + 1].X, route.Leg(leg)[waypoint + 1].Z)))
                            {
                                break;
                            }

                            if (point.Connection >= 0)
                            {
                                entry = point.Connection;
                                var from = _navigation.Content.Connections[entry].From;
                                entryAtTo = point.Context != from.Context || point.X != from.Position.X || point.Z != from.Position.Z;
                                break;
                            }

                            waypoint++;
                        }

                        if (waypoint >= route.Leg(leg).Length && leg + 1 < legs)
                        {
                            (leg, waypoint) = (leg + 1, 0);
                        }
                        else if (waypoint >= route.Leg(leg).Length)
                        {
                            leg = legs;
                        }
                    }
                }
            }

            for (var i = 0; leg < legs && steering.Mode != SteeringMode.To && i < 100_000; i++)
            {
                if (!Load(context, policy, route, leg))
                {
                    Retire(actor);
                    _path.RemoveRange(first, _path.Count - first);
                    return Stop(actor, in mover, policy, MovementReason.Unavailable, seconds, now);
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
                    if (pace != 0 && speed != pace)
                    {
                        Mark(first, x, z, seconds - remaining);
                    }

                    pace = speed;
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

                memory.Deviated = false;
                if (++waypoint < points.Length || leg + 1 < legs)
                {
                    Mark(first, x, z, seconds - remaining);
                }
            }

            arrived = leg >= legs;
            (atLeg, atWaypoint) = (leg, waypoint);
            next = next with { Route = route.Serial, Leg = leg, Waypoint = waypoint };
        }

        if (!(Math.Abs(x) < int.MaxValue && Math.Abs(z) < int.MaxValue))
        {
            _path.RemoveRange(first, _path.Count - first);
            return Stop(actor, in mover, policy, MovementReason.Obstructed, seconds, now);
        }

        int rx = (int)Math.Round(x), rz = (int)Math.Round(z);
        if (arrived)
        {
            (rx, rz) = (terminal.X, terminal.Z);
        }

        Mark(first, rx, rz, seconds - Math.Max(0, remaining));
        Straighten(context, policy, terrain, first);

        // A region is arrived at where the path first takes the actor into it.
        if (mover.Intent == MovementIntent.Destination && !goal.IsPoint && goal.Context == terrain &&
            Enter(context, policy, terrain, in goal, first, out rx, out rz, rx, rz))
        {
            arrived = true;
            entry = -1;
        }

        if (!Structural(context, policy, terrain, first))
        {
            _path.RemoveRange(first, _path.Count - first);
            return Stop(actor, mover with { Maneuver = memory }, policy, MovementReason.Obstructed, seconds, now);
        }

        var moved = rx != body.Position.X || rz != body.Position.Z;
        var walkedLength = 0.0;
        for (var k = first + 1; k < _path.Count; k++)
        {
            walkedLength += Distance(_path[k - 1].X, _path[k - 1].Z, _path[k].X, _path[k].Z);
        }

        next = next with
        {
            Status = MovementStatus.Active,
            Reason = steering.Mode == SteeringMode.Wait ? MovementReason.Waiting : MovementReason.None,
            Blocked = 0,
            Maneuver = memory,
            Progress = Advance(
                in mover, walked, atLeg, atWaypoint, moved ? walkedLength : 0, x, z, interaction.Radius, seconds, now),
            VelocityX = moved ? (rx - body.Position.X) / seconds : 0,
            VelocityZ = moved ? (rz - body.Position.Z) / seconds : 0,
            MovedAt = moved ? now : mover.MovedAt,
            Since = now,
            FractionX = arrived || entry >= 0 ? 0 : x - rx,
            FractionZ = arrived || entry >= 0 ? 0 : z - rz,
        };
        if (arrived)
        {
            next = Arrived(next);
        }
        else if (entry >= 0)
        {
            next = next with
            {
                Status = MovementStatus.AwaitingTransition, Connection = entry, EntryAtTo = entryAtTo, Transition = mover.Transition + 1,
            };
        }

        return new Proposal(actor, moved ? body with { Position = new WorldPosition(rx, body.Position.Y, rz) } : null, next)
        {
            Prior = mover,
            First = first,
            Count = _path.Count - first,
            Seconds = seconds,
            Radius = interaction.Radius,
            Collides = interaction.Collides,
            PassiveRole = interaction.PassiveRole,
            Categories = CategoriesOf(in body),
            Context = terrain,
            Tolerance = policy.Source.BlockedTolerance,
        };
    }

    private static Mover Arrived(in Mover mover) => mover with
    {
        Intent = MovementIntent.None,
        Status = MovementStatus.Arrived,
        Reason = MovementReason.None,
        Terminal = true,
        FractionX = 0,
        FractionZ = 0,
    };

    private static Mover Unreachable(in Mover mover, MovementReason reason, SimulationInstant now) => mover with
    {
        Status = MovementStatus.Unreachable,
        Reason = reason,
        Terminal = true,
        Since = now,
        FractionX = 0,
        FractionZ = 0,
    };

    /// <summary>
    /// Cuts the path where it first reaches the destination at a whole centimetre pose that is in it, and sets that
    /// pose. False leaves the path and pose as they are.
    /// </summary>
    private bool Enter(
        SimContext context, Compiled policy, TerrainContextId terrain, in ResolvedDestination goal, int first,
        out int x, out int z, int endX, int endZ)
    {
        for (var i = first + 1; i < _path.Count; i++)
        {
            var (a, b) = (_path[i - 1], _path[i]);
            var at = goal.Entry(a.X, a.Z, b.X, b.Z);
            if (at > 1)
            {
                continue;
            }

            // Rounding may leave the boundary point just outside: go on along the segment a little.
            var length = Distance(a.X, a.Z, b.X, b.Z);
            for (var further = 0.0; further <= 4; further += 0.5)
            {
                var t = length > 0 ? Math.Min(1, at + (further / length)) : 1;
                double px = Math.Round(a.X + ((b.X - a.X) * t)), pz = Math.Round(a.Z + ((b.Z - a.Z) * t));
                if (goal.Contains(px, pz) && _navigation.IsClear(context, policy.Profile, terrain, px, pz, px, pz))
                {
                    _path.RemoveRange(i, _path.Count - i);
                    _path.Add(new PathPoint(px, pz, a.T + ((b.T - a.T) * t)));
                    (x, z) = ((int)px, (int)pz);
                    return true;
                }
            }
        }

        (x, z) = (endX, endZ);
        return false;
    }

    /// <summary>
    /// Once in the destination's area and close to the chosen position: if actors stand there, picks another the
    /// same way, or failing that looks for another approach. The receipt and the request stay.
    /// </summary>
    private bool Reselect(
        SimContext context, EntityId actor, Compiled policy, TerrainContextId terrain, RouteBuffer route,
        in ResolvedDestination goal, in SpatialBody body, ActorInteraction interaction, int leg, double x, double z)
    {
        var legs = route.Corridor.Legs;
        if (leg < 0 || leg != legs.Length - 1 || context.Now < route.Saturated)
        {
            return false;
        }

        var chosen = route.Terminal;
        if (Distance(x, z, chosen.X, chosen.Z) > (4 * interaction.Radius) + 100)
        {
            return false;
        }

        var filter = _occupancy ??= new Occupancy(this);
        var self = new Body(actor, interaction.Radius, interaction.Collides, interaction.PassiveRole, CategoriesOf(in body), terrain);
        filter.Gather(context, in self, chosen.X, chosen.Z, chosen.X, chosen.Z);
        if (filter.Accepts(chosen.X, chosen.Z))
        {
            return false;
        }

        var (minX, minZ, maxX, maxZ) = goal.Bounds();
        filter.Gather(context, in self, minX, minZ, maxX, maxZ);

        if (_navigation.SelectTerminal(context, policy.Profile, route.Corridor, in goal, x, z, filter, _query, out var other))
        {
            // Guidance goes on from where the actor is; the rest of the corridor is unchanged.
            route.Corridor.List[leg] = legs[leg] with { FromX = x, FromZ = z, ToX = other.X, ToZ = other.Z };
            route.Terminal = other;
            route.Rewind(_navigation, leg);
            return true;
        }

        route.Saturated = context.Now + ReselectPause;
        var start = new NavPoint(terrain, body.Position.X, body.Position.Z);
        _query.Filter = filter;
        var spare = _spare;
        var found = _navigation.Plan(context, policy.Profile, start, goal.Source, _query, spare) == RouteStatus.Success &&
            !_query.TerminalRejected;
        _query.Filter = null;
        if (!found)
        {
            return false;
        }

        route.Drop(_navigation, int.MaxValue);
        route.Corridor.List.Clear();
        route.Corridor.List.AddRange(spare.List);
        route.Corridor.Epoch = spare.Epoch;
        route.Terminal = _query.Terminal;
        route.Start(++_routeSerial, route.Token, route.Request);
        return true;
    }

    /// <summary>Appends a point, or moves the last one's time on when it names the same place.</summary>
    private void Mark(int first, double x, double z, double seconds)
    {
        var last = _path[^1];
        if (_path.Count - first > 1 && last.X == x && last.Z == z && last.T == seconds)
        {
            return;
        }

        _path.Add(new PathPoint(x, z, seconds));
    }

    /// <summary>
    /// Drops points within a centimetre of either end where the straight way past them is clear. Such a corner is
    /// an artefact of whole centimetre poses: keeping it would walk the actor back before it goes on. A point the
    /// actor reaches or leaves much later or earlier than the straight way would is not one: it stays.
    /// </summary>
    private void Straighten(SimContext context, Compiled policy, TerrainContextId terrain, int first)
    {
        while (_path.Count - first > 2 && Near(_path[first + 1], _path[first]) &&
               InTime(_path[first], _path[first + 1], _path[first + 2]) &&
               _navigation.IsClear(context, policy.Profile, terrain, _path[first].X, _path[first].Z, _path[first + 2].X, _path[first + 2].Z))
        {
            _path.RemoveAt(first + 1);
        }

        while (_path.Count - first > 2 && Near(_path[^2], _path[^1]) && InTime(_path[^3], _path[^2], _path[^1]) &&
               _navigation.IsClear(context, policy.Profile, terrain, _path[^3].X, _path[^3].Z, _path[^1].X, _path[^1].Z))
        {
            _path.RemoveAt(_path.Count - 2);
        }

        static bool Near(in PathPoint a, in PathPoint b) => ((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)) <= 1;

        // Without the point, the actor is within two centimetres of it at the instant it would have been there:
        // as far as rounding alone can put the two apart, one in place and one in distance already covered.
        static bool InTime(in PathPoint from, in PathPoint point, in PathPoint to)
        {
            if (to.T <= from.T)
            {
                return true;
            }

            var part = (point.T - from.T) / (to.T - from.T);
            var x = from.X + ((to.X - from.X) * part) - point.X;
            var z = from.Z + ((to.Z - from.Z) * part) - point.Z;
            return (x * x) + (z * z) <= 4;
        }
    }

    /// <summary>Whether the whole path, corners included, keeps clear of walls.</summary>
    private bool Structural(SimContext context, Compiled policy, TerrainContextId terrain, int first)
    {
        for (var i = first + 1; i < _path.Count; i++)
        {
            var (a, b) = (_path[i - 1], _path[i]);
            if ((a.X != b.X || a.Z != b.Z || _path.Count - first == 2) &&
                !_navigation.IsClear(context, policy.Profile, terrain, a.X, a.Z, b.X, b.Z))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A step that was not taken: the pose stays, its time is spent, and no displacement builds up.</summary>
    private static Proposal Stop(
        EntityId actor, in Mover mover, Compiled policy, MovementReason reason, double seconds, SimulationInstant now) =>
        Proposal.Of(actor, Stopped(in mover, policy.Source.BlockedTolerance, reason, seconds, now));

    private static Mover Stopped(
        in Mover mover, SimulationDuration? tolerance, MovementReason reason, double seconds, SimulationInstant now)
    {
        var span = SimulationDuration.FromMicroseconds((long)Math.Round(seconds * 1e6));
        var since = mover.Blocked == 0 ? now - span : mover.BlockedSince;
        return mover with
        {
            Status = MovementStatus.Blocked,
            Reason = reason,
            Blocked = mover.Blocked + 1,
            BlockedSince = since,
            Progress = mover.Progress with { Active = mover.Progress.Active + span, Waiting = mover.Progress.Waiting + span },
            VelocityX = 0,
            VelocityZ = 0,
            Terminal = tolerance is { } limit && now - since >= limit,
            FractionX = 0,
            FractionZ = 0,
            Since = now,
        };
    }

    /// <summary>What a strategy decides for one actor, from committed state.</summary>
    private Steering Decide(
        SimContext context, EntityId actor, Compiled policy, TerrainContextId terrain, in SpatialBody body,
        ActorInteraction interaction, in Mover mover, Locomotion strategy, ref Maneuver memory,
        double targetX, double targetZ, double seconds, SimulationInstant now,
        RouteBuffer? route = null, ResolvedDestination goal = default, int leg = 0, int waypoint = 0)
    {
        Observe(context, actor, in body, interaction, terrain, strategy.ObservationRadius);
        if (route is not null)
        {
            (targetX, targetZ) = Ahead(route, leg, waypoint, interaction.Radius);
        }

        var geometry = _local ??= new Geometry(this);
        geometry.Set(policy.Profile, terrain, route, in goal, leg, waypoint);
        double x = body.Position.X, z = body.Position.Z;
        var fresh = mover.MovedAt >= now - (Schedule.Interval + Schedule.Interval);
        var view = new LocomotionContext(context, geometry, ref memory)
        {
            Actor = actor,
            X = x,
            Z = z,
            Radius = interaction.Radius,
            TargetX = targetX,
            TargetZ = targetZ,
            Speed = SpeedAt(policy, terrain, x, z, 1, 0, 0),
            Seconds = seconds,
            Now = now,
            Obstructed = mover.Blocked > 0,
            VelocityX = fresh ? mover.VelocityX : 0,
            VelocityZ = fresh ? mover.VelocityZ : 0,
            Progress = mover.Progress,
            Observations = _observed.AsSpan(0, _observedCount),
        };
        _decisions++;
        var steering = strategy.Steer(ref view);
        if (_granted.Remove(actor))
        {
            // It had its turn and did not search: it waits for none.
            _reserved -= _options.SearchWork;
            memory.DeferredSince = default;
        }

        // Whatever a strategy says is bounded here; a heading that is no number stands.
        return double.IsFinite(steering.X) && double.IsFinite(steering.Z) && double.IsFinite(steering.SpeedScale)
            ? steering
            : Steering.Wait;
    }

    /// <summary>Whether a local path is walked to its end, or has been consumed.</summary>
    private static bool Reached(in Maneuver memory, double x, double z)
    {
        if (memory.Path.Count == 0)
        {
            return true;
        }

        var (gx, gz) = memory.Path[memory.Path.Count - 1];
        return Distance(x, z, gx, gz) <= 2;
    }

    /// <summary>A straight stretch at a point, no further than it, in the material's speed.</summary>
    private void Straight(
        Compiled policy, TerrainContextId terrain, ref double x, ref double z, double toX, double toZ,
        ref double remaining, double seconds, int first)
    {
        var distance = Distance(x, z, toX, toZ);
        if (distance <= 1e-6)
        {
            return;
        }

        double dx = (toX - x) / distance, dz = (toZ - z) / distance, pace = 0;
        while (distance > 1e-6 && remaining > 1e-9)
        {
            var piece = Math.Min(distance, IntegrationStep);
            var speed = SpeedAt(policy, terrain, x, z, dx, dz, piece);
            if (pace != 0 && speed != pace)
            {
                Mark(first, x, z, seconds - remaining);
            }

            pace = speed;
            var step = Math.Min(piece, speed * remaining);
            x += dx * step;
            z += dz * step;
            distance -= step;
            remaining -= step / speed;
        }
    }

    /// <summary>
    /// Takes the guidance up from a position off it: in the corridor, from that leg; false when it was left.
    /// </summary>
    private bool Rejoin(
        SimContext context, Compiled policy, TerrainContextId terrain, RouteBuffer route, ref int leg, ref int waypoint,
        double x, double z)
    {
        var legs = route.Corridor.Legs;
        if (leg >= legs.Length || !Load(context, policy, route, leg))
        {
            return true;
        }

        var points = route.Leg(leg);
        if (waypoint < points.Length && _navigation.IsClear(context, policy.Profile, terrain, x, z, points[waypoint].X, points[waypoint].Z))
        {
            return true;
        }

        var at = _navigation.Locate(context, policy.Profile, route.Corridor, leg, terrain, x, z);
        if (at < 0)
        {
            return false;
        }

        route.Corridor.List[at] = route.Corridor.Legs[at] with { FromX = x, FromZ = z };
        route.Rewind(_navigation, at);
        (leg, waypoint) = (at, 0);
        return true;
    }

    /// <summary>The request's progress after an accepted step.</summary>
    private MovementProgress Advance(
        in Mover mover, RouteBuffer? route, int leg, int waypoint, double travelled, double x, double z, int radius,
        double seconds, SimulationInstant now)
    {
        var progress = mover.Progress;
        var span = SimulationDuration.FromMicroseconds((long)Math.Round(seconds * 1e6));
        progress.Active += span;
        progress.Travelled += travelled;
        if (travelled <= 0)
        {
            progress.Waiting += span;
        }

        if (route is null)
        {
            progress.Advanced = travelled > 0 ? now : progress.Advanced;
            return progress;
        }

        // The loaded waypoints, then straight to the end of each leg not detailed yet: cheap, and no search.
        var left = 0.0;
        var legs = route.Corridor.Legs;
        var (atX, atZ) = (x, z);
        for (var i = leg; i < legs.Length; i++)
        {
            if (i < route.End)
            {
                var points = route.Leg(i);
                for (var w = i == leg ? waypoint : 0; w < points.Length; w++)
                {
                    left += Distance(atX, atZ, points[w].X, points[w].Z);
                    (atX, atZ) = (points[w].X, points[w].Z);
                }
            }
            else
            {
                left += Distance(atX, atZ, legs[i].ToX, legs[i].ToZ);
                (atX, atZ) = (legs[i].ToX, legs[i].ToZ);
            }

            if (legs[i].Connection >= 0 && i + 1 < legs.Length)
            {
                (atX, atZ) = (legs[i + 1].FromX, legs[i + 1].FromZ);
            }
        }

        if (progress.Basis != route.Serial)
        {
            // Another corridor's estimates do not compare; the effort and the time since progress stay.
            (progress.Basis, progress.Best) = (route.Serial, left);
        }
        else
        {
            progress.Excursion += Math.Max(0, travelled - Math.Max(0, progress.Remaining - left));
            if (left < progress.Best - radius || left <= 1)
            {
                (progress.Best, progress.Advanced) = (left, now);
            }
        }

        progress.Remaining = left;
        return progress;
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
        in ResolvedDestination goal,
        WorldPosition position,
        out RouteBuffer route,
        out MovementReason reason)
    {
        reason = MovementReason.None;

        // A route belongs to its request and to where its actor was left, not to any progress along it: one that
        // was refused its very first step is as good as any other.
        if (_routes.TryGetValue(actor, out route!) && route.Token == mover.Token && route.Request == mover.Request &&
            route.X == position.X && route.Z == position.Z && route.Context == terrain && Still(in goal, route.Terminal))
        {
            var leg = route.Serial == mover.Route ? mover.Leg : 0;
            if (_navigation.Revalidate(context, policy.Profile, route.Corridor, leg))
            {
                return true;
            }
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
        var selected = _query.Terminal;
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
        route.Terminal = selected;
        route.Saturated = default;
        (route.X, route.Z, route.Context) = (position.X, position.Z, terrain);
        return true;
    }

    /// <summary>
    /// Whether a route chosen for earlier geometry still ends in the destination. A target that moved a little
    /// keeps its route; one that left the chosen position is planned to again.
    /// </summary>
    private static bool Still(in ResolvedDestination goal, NavPoint terminal) =>
        terminal.Context == goal.Context &&
        (goal.IsPoint ? goal.Distance(terminal.X, terminal.Z) <= 1e-3 : goal.Contains(terminal.X, terminal.Z));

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
    /// Whether a segment goes further below the surface of a body's map than its own start lies. It is sampled
    /// every centimetre and at its end; as each segment is held to its start, depth never builds up.
    /// </summary>
    private bool Deepens(in SpatialBody body, int role, double ax, double az, double bx, double bz)
    {
        var state = _navigation.Catalog.Find(body.Definition, body.State)!;
        var mask = state.Geometry[role].Mask!;
        var turn = SpatialGeometry.Turn(state.BakedYaw - (double)body.Yaw.Degrees);
        var (x0, z0) = SpatialGeometry.Rotate(turn, ax - body.Position.X, az - body.Position.Z);
        var (x1, z1) = SpatialGeometry.Rotate(turn, bx - body.Position.X, bz - body.Position.Z);
        var limit = Depth(mask, x0, z0) + 1e-6;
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

    /// <summary>
    /// What stands in and around an area now, as it bears on where one actor could stand there: the same pairs and
    /// separations physical resolution keeps apart.
    /// </summary>
    private sealed class Occupancy(MovementService service) : ITerminalFilter
    {
        private readonly List<(double X, double Z, double Separation)> _circles = [];
        private readonly List<SpatialBody> _masks = [];
        private int _radius;
        private int _role;

        public void Gather(SimContext context, in Body mover, double minX, double minZ, double maxX, double maxZ)
        {
            _circles.Clear();
            _masks.Clear();
            (_radius, _role) = (mover.Radius, mover.PassiveRole);
            var reach = mover.Radius + service._largestRadius + service._boundsGap + 1;
            var area = new SpatialArea(
                Saturate(Math.Floor(minX - reach)), Saturate(Math.Floor(minZ - reach)),
                Saturate(Math.Ceiling(maxX + reach)), Saturate(Math.Ceiling(maxZ + reach)));
            context.Spatial(service._bodies).Query(in area, service._others);
            var members = context.Read(service._navigation.Members);
            var bodies = context.Read(service._bodies);
            var interactions = context.Read(service.Interactions);
            var bit = 1UL << (mover.Context.Value - 1);
            foreach (var other in service._others.Items)
            {
                if (other == mover.Actor || !members.TryGet(other, out var member) ||
                    member.Role != NavigationRole.Actor || member.Contexts != bit)
                {
                    continue;
                }

                var body = bodies.Get(other);
                if (interactions.TryGet(other, out var interaction))
                {
                    if (Matches(mover.Collides, service.CategoriesOf(in body)) || Matches(interaction.Collides, mover.Categories))
                    {
                        _circles.Add((body.Position.X, body.Position.Z, mover.Radius + interaction.Radius));
                    }
                }
                else if (Matches(mover.Collides, service.CategoriesOf(in body)))
                {
                    _masks.Add(body);
                }
            }
        }

        public void Trim()
        {
            _circles.TrimExcess();
            _masks.TrimExcess();
        }

        public bool Accepts(int x, int z)
        {
            foreach (var (cx, cz, separation) in _circles)
            {
                if (((x - cx) * (x - cx)) + ((z - cz) * (z - cz)) < (separation * separation) - 1e-6)
                {
                    return false;
                }
            }

            foreach (ref readonly var mask in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_masks))
            {
                if (service.MaskDistance(in mask, _role, x, z, x, z) < _radius - 1e-6)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>What one actor's step would do; <see cref="Body"/> is null when its pose stays.</summary>
    private record struct Proposal(EntityId Actor, SpatialBody? Body, Mover Mover)
    {
        // Set only for a path that has to be resolved against others.
        public Mover Prior;
        public int First;
        public int Count;
        public double Seconds;
        public int Radius;
        public uint Collides;
        public int PassiveRole;
        public uint Categories;
        public TerrainContextId Context;
        public SimulationDuration? Tolerance;
        public bool Sweeps;
        public bool Refused;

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

        /// <summary>Where the actor was planned from, or left by the last step published.</summary>
        public int X { get; set; }

        public int Z { get; set; }

        public TerrainContextId Context { get; set; }

        /// <summary>The arrival position the corridor ends at.</summary>
        public NavPoint Terminal { get; set; }

        public SimulationInstant Saturated { get; set; }

        /// <summary>Forgets every refined leg so that refinement starts again at <paramref name="leg"/>.</summary>
        public void Rewind(NavigationService navigation, int leg)
        {
            Drop(navigation, int.MaxValue);
            _first = leg;
        }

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
