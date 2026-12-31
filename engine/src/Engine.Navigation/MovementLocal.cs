using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>Composition of local movement beyond the policies themselves.</summary>
public sealed record MovementOptions
{
    /// <summary>Strategies policies name and requests switch between; <see cref="Locomotion.Direct"/> is always one.</summary>
    public IReadOnlyList<Locomotion> Locomotions { get; init; } = [];

    /// <summary>
    /// Work units all local searches of one step share. They cover what a search does itself: choosing its goals and
    /// searching. Observing neighbours is paid by every observing strategy, searching or not, and is bounded by
    /// <see cref="Neighbours"/>.
    /// </summary>
    public int SearchAllowance { get; init; } = 16_000;

    /// <summary>Work units one search may use, never passed; a step starts one only with this much left.</summary>
    public int SearchWork { get; init; } = 4_000;

    /// <summary>Half the side of the search window, in cells.</summary>
    public int SearchCells { get; init; } = 12;

    /// <summary>Most neighbours a strategy observes, the nearest.</summary>
    public int Neighbours { get; init; } = 24;
}

/// <summary>Request scoped, committed accounting of how a destination is being approached.</summary>
public record struct MovementProgress
{
    /// <summary>Accepted distance, in centimetres.</summary>
    public double Travelled { get; set; }

    /// <summary>Semantic time the request progressed or waited, suspension excluded.</summary>
    public SimulationDuration Active { get; set; }

    /// <summary>The part of it without displacement.</summary>
    public SimulationDuration Waiting { get; set; }

    /// <summary>Accepted distance that did not bring the estimate nearer: cumulative, across every maneuver.</summary>
    public double Excursion { get; set; }

    /// <summary>Guidance length left, when <see cref="Basis"/> is not zero. An estimate, not a promise.</summary>
    public double Remaining { get; set; }

    /// <summary>The least <see cref="Remaining"/> seen on the current basis.</summary>
    public double Best { get; set; }

    /// <summary>Which guidance the estimates are comparable within; zero when unknown.</summary>
    public long Basis { get; set; }

    /// <summary>When the request last got meaningfully nearer.</summary>
    public SimulationInstant Advanced { get; set; }

    public readonly bool Stalled(SimulationInstant now, SimulationDuration patience) => now - Advanced >= patience;
}

/// <summary>What a composed movement has spent deciding, since composition. Derived; not simulation state.</summary>
public readonly record struct LocomotionStatistics(
    long Decisions, long Reconsiderations, long Searches, long Deferred, long Cells, long Bodies, long Clearances, long Expansions,
    int PeakStepWork, long Queued, long Retraced, long Candidates)
{
    public long Work => Cells + Bodies + Clearances + Expansions + Queued + Retraced + Candidates;
}

public readonly record struct MovementReport(MovementStatus Status, MovementReason Reason, MovementProgress Progress);

public sealed partial class MovementService
{
    // Reused by every step; a strategy sees them only during its call.
    private LocalObservation[] _observed = [];
    private double[] _observedAway = [];
    private int _observedCount;
    private readonly LocalGrid _grid = new();
    private Geometry? _local;
    private long _decisions;
    private long _reconsiderations;
    private long _searches;
    private long _deferrals;
    private int _allowance;
    private int _reserved;
    private int _peakStepWork;
    private readonly List<(SimulationInstant Since, EntityId Actor)> _waiting = [];
    private readonly HashSet<EntityId> _granted = [];

    public LocomotionStatistics LocomotionStatistics
    {
        get
        {
            lock (_gate)
            {
                return new(
                    _decisions, _reconsiderations, _searches, _deferrals, _grid.Cells, _grid.Bodies, _grid.Clearances, _grid.Expansions,
                    _peakStepWork, _grid.Queued, _grid.Retraced, _grid.Candidates);
            }
        }
    }

    public int LocomotionIndex(string name)
    {
        for (var i = 0; i < _locomotions.Length; i++)
        {
            if (_locomotions[i].Name == name)
            {
                return i;
            }
        }

        throw new SimulationException("movement.invalid", $"no locomotion '{name}'");
    }

    /// <summary>Searches that have waited longest are given the allowance first.</summary>
    private void Grant(SimContext context)
    {
        _allowance = _options.SearchAllowance;
        _reserved = 0;
        _waiting.Clear();
        _granted.Clear();
        var movers = context.Read(Movers);
        foreach (var actor in _moving)
        {
            // Who cannot walk now cannot search now: a suspended run keeps its place and holds no allowance.
            var mover = movers.Get(actor);
            if (mover.Maneuver.DeferredSince is var since && since != default && Running(context, actor, mover.Owner, out _))
            {
                _waiting.Add((since, actor));
            }
        }

        _waiting.Sort(static (a, b) => a.Since != b.Since ? a.Since.CompareTo(b.Since) : a.Actor.Index.CompareTo(b.Actor.Index));
        foreach (var (_, actor) in _waiting)
        {
            if (_options.SearchWork > _allowance - _reserved)
            {
                break;
            }

            _granted.Add(actor);
            _reserved += _options.SearchWork;
        }
    }

    private void Observe(SimContext context, EntityId actor, in SpatialBody body, ActorInteraction own, TerrainContextId terrain, int radius)
    {
        _observedCount = 0;
        if (radius <= 0)
        {
            return;
        }

        var (x, z) = (body.Position.X, body.Position.Z);
        var area = new SpatialArea(Saturate((double)x - radius), Saturate((double)z - radius), Saturate((double)x + radius), Saturate((double)z + radius));
        context.Spatial(_bodies).Query(in area, _others);
        var members = context.Read(_navigation.Members);
        var bodies = context.Read(_bodies);
        var interactions = context.Read(Interactions);
        var movers = context.Read(Movers);
        var bit = 1UL << (terrain.Value - 1);
        var categories = CategoriesOf(in body);
        var fresh = context.Now - (Schedule.Interval + Schedule.Interval);
        foreach (var other in _others.Items)
        {
            if (other == actor || !members.TryGet(other, out var member) || member.Role != NavigationRole.Actor || member.Contexts != bit)
            {
                continue;
            }

            var there = bodies.Get(other);
            double ox = there.Position.X, oz = there.Position.Z;
            var away = ((ox - x) * (ox - x)) + ((oz - z) * (oz - z));
            if (away > (double)radius * radius)
            {
                continue;
            }

            var theirs = CategoriesOf(in there);
            int reach;
            bool hard;
            if (interactions.TryGet(other, out var interaction))
            {
                reach = interaction.Radius;
                hard = Matches(own.Collides, theirs) || Matches(interaction.Collides, categories);
            }
            else
            {
                // A passive body is seen as the circle that holds its footprint.
                reach = SpatialGeometry.Bounds(_navigation.Catalog, in there, out var bounds, out _) is null
                    ? (int)Math.Max(Math.Max(ox - bounds.MinX, bounds.MaxX - ox), Math.Max(oz - bounds.MinZ, bounds.MaxZ - oz))
                    : 0;
                hard = Matches(own.Collides, theirs);
            }

            double vx = 0, vz = 0;
            if (movers.TryGet(other, out var mover) && mover.MovedAt >= fresh)
            {
                (vx, vz) = (mover.VelocityX, mover.VelocityZ);
            }

            // Keep the nearest, in order of distance and then entity.
            var at = _observedCount;
            while (at > 0 && (_observedAway[at - 1] > away || (_observedAway[at - 1] == away && _observed[at - 1].Actor.Index > other.Index)))
            {
                at--;
            }

            if (at >= _observed.Length)
            {
                continue;
            }

            var moved = Math.Min(_observedCount, _observed.Length - 1) - at;
            Array.Copy(_observed, at, _observed, at + 1, moved);
            Array.Copy(_observedAway, at, _observedAway, at + 1, moved);
            (_observed[at], _observedAway[at]) = (new LocalObservation(other, ox, oz, vx, vz, reach, theirs, hard), away);
            _observedCount = Math.Min(_observedCount + 1, _observed.Length);
        }
    }

    /// <summary>Whether an observed body leaves no room to stand at a point of the guidance.</summary>
    private bool Covered(double x, double z, int radius)
    {
        for (var i = 0; i < _observedCount; i++)
        {
            ref readonly var o = ref _observed[i];
            double separation = radius + o.Radius + 1;
            if (((o.X - x) * (o.X - x)) + ((o.Z - z) * (o.Z - z)) < separation * separation)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where to make for along a route: its next point that nobody observed stands on. A connection entry and the
    /// terminal are never looked past.
    /// </summary>
    private (double X, double Z) Ahead(RouteBuffer route, int leg, int waypoint, int radius)
    {
        var legs = route.Corridor.Legs;
        for (var i = leg; ; i++)
        {
            if (i < route.End)
            {
                var points = route.Leg(i);
                for (var w = i == leg ? waypoint : 0; w < points.Length; w++)
                {
                    var last = w == points.Length - 1 && i == legs.Length - 1;
                    if (last || points[w].Connection >= 0 || !Covered(points[w].X, points[w].Z, radius))
                    {
                        return (points[w].X, points[w].Z);
                    }
                }
            }
            else if (i == legs.Length - 1 || legs[i].Connection >= 0 || !Covered(legs[i].ToX, legs[i].ToZ, radius))
            {
                return (legs[i].ToX, legs[i].ToZ);
            }
        }
    }

    /// <summary>The structural queries and searches a strategy's context reaches, for one actor at a time.</summary>
    private sealed class Geometry(MovementService service) : ILocalGeometry
    {
        // How much guidance is looked along, and how many places on it are offered from each end of what is past
        // the bodies in the way.
        private const int Vertices = 16;
        private const int Offered = 6;

        private readonly (double X, double Z)[] _guide = new (double, double)[Vertices];
        private readonly (double X, double Z, double Along, double OnX, double OnZ)[] _samples =
            new (double, double, double, double, double)[2 * Offered];
        private int _profile;
        private TerrainContextId _terrain;
        private RouteBuffer? _route;
        private ResolvedDestination _goal;
        private int _leg;
        private int _waypoint;

        public void Set(int profile, TerrainContextId terrain, RouteBuffer? route, in ResolvedDestination goal, int leg, int waypoint) =>
            (_profile, _terrain, _route, _goal, _leg, _waypoint) = (profile, terrain, route, goal, leg, waypoint);

        public bool Clear(SimContext context, double x0, double z0, double x1, double z1) =>
            service._navigation.IsClear(context, _profile, _terrain, x0, z0, x1, z1);

        public void Count() => service._reconsiderations++;

        public LocalSearchOutcome Search(in LocomotionContext context)
        {
            ref var memory = ref context.Memory;
            var granted = service._granted.Remove(context.Actor);
            if (granted)
            {
                service._reserved -= service._options.SearchWork;
            }

            if (service._options.SearchWork > service._allowance - service._reserved)
            {
                service._deferrals++;
                if (memory.DeferredSince == default)
                {
                    memory.DeferredSince = context.Now;
                }

                return LocalSearchOutcome.Deferred;
            }

            memory.DeferredSince = default;
            service._searches++;
            var grid = service._grid;
            var before = grid.Work;
            grid.Begin(in context, service._options.SearchCells, service._options.SearchWork);
            Offer(in context, grid);

            // Toward the guidance as far as the window shows it, to judge progress when nothing can be offered.
            double px = context.TargetX, pz = context.TargetZ, reach = grid.Reach - grid.Cell, distance = context.Distance;
            if (distance > reach)
            {
                (px, pz) = (context.X + ((px - context.X) * reach / distance), context.Z + ((pz - context.Z) * reach / distance));
            }

            var outcome = grid.Solve(in context, px, pz);
            service._allowance -= (int)(grid.Work - before);
            return outcome;
        }

        /// <summary>
        /// The places the way can be taken up again: along the guidance past whatever is on it, elsewhere in the
        /// stretches the next areas are left through, and in the destination round the chosen arrival.
        /// </summary>
        private void Offer(in LocomotionContext context, LocalGrid grid)
        {
            var count = Guidance(in context, grid);
            var observed = context.Observations.Length;

            // How far along the guidance the last body on it reaches.
            double blocked = 0, along = 0;
            var (ax, az) = (context.X, context.Z);
            for (var i = 0; i < count && along <= 2 * grid.Reach; i++)
            {
                var (bx, bz) = _guide[i];
                double dx = bx - ax, dz = bz - az, length = Math.Sqrt((dx * dx) + (dz * dz));
                if (length > 1e-9)
                {
                    if (!grid.TryInspect(observed))
                    {
                        return;
                    }

                    (dx, dz) = (dx / length, dz / length);
                    foreach (ref readonly var o in context.Observations)
                    {
                        double rx = o.X - ax, rz = o.Z - az, on = (rx * dx) + (rz * dz), separation = context.Radius + o.Radius + 1;
                        var within = (separation * separation) - ((rx * rx) + (rz * rz) - (on * on));
                        if (within <= 0)
                        {
                            continue;
                        }

                        var half = Math.Sqrt(within);
                        if (on + half > 0 && on - half < length)
                        {
                            blocked = Math.Max(blocked, along + Math.Min(length, on + half));
                        }
                    }
                }

                (ax, az, along) = (bx, bz, along + length);
            }

            // Places past it, spaced along the guidance and at its corners: the nearest few and the furthest few.
            var (near, far, furthest) = (0, 0, 0.0);
            var spacing = 2 * grid.Cell;
            (ax, az, along) = (context.X, context.Z, 0);
            for (var i = 0; i < count && along <= 2 * grid.Reach; i++)
            {
                var (bx, bz) = _guide[i];
                double dx = bx - ax, dz = bz - az, length = Math.Sqrt((dx * dx) + (dz * dz));

                // Only the stretch in the window is stepped along, however long the segment is. The marks stay whole
                // multiples of the spacing from the start of the guidance.
                var end = along + length;
                var within = grid.Clip(ax, az, dx, dz, out var from, out var to);
                var mark = within ? Math.Max(1, Math.Ceiling((along + (from * length)) / spacing)) * spacing : 0;
                while (within)
                {
                    var corner = mark >= end || mark > along + (to * length);
                    if (corner && to < 1)
                    {
                        break;
                    }

                    if (!grid.TryPrepare())
                    {
                        return;
                    }

                    var at = corner ? end : mark;
                    var t = length > 1e-9 ? (at - along) / length : 1;
                    double x = ax + (dx * t), z = az + (dz * t);
                    if (at > blocked && grid.Inside(x, z))
                    {
                        var (ox, oz) = corner && i + 1 < count ? _guide[i + 1] : (bx, bz);
                        furthest = at;
                        if (near < Offered)
                        {
                            _samples[near++] = (x, z, at, ox, oz);
                        }
                        else
                        {
                            _samples[Offered + (far++ % Offered)] = (x, z, at, ox, oz);
                        }
                    }

                    if (corner)
                    {
                        break;
                    }

                    mark += spacing;
                }

                (ax, az, along) = (bx, bz, along + length);
            }

            for (var i = 0; i < near + Math.Min(far, Offered); i++)
            {
                var s = _samples[i];
                grid.Offer(in context, s.X, s.Z, furthest - s.Along, s.OnX, s.OnZ);
            }

            if (_route is { } route)
            {
                Crossings(in context, grid, route, furthest);
                Arrivals(in context, grid, route);
            }
        }

        /// <summary>The guidance ahead, never past a connection entry: that is taken, not walked round.</summary>
        private int Guidance(in LocomotionContext context, LocalGrid grid)
        {
            if (_route is not { } route)
            {
                _guide[0] = (context.TargetX, context.TargetZ);
                return 1;
            }

            var count = 0;
            var legs = route.Corridor.Legs;
            for (var i = _leg; i < legs.Length && count < Vertices; i++)
            {
                if (i < route.End)
                {
                    var points = route.Leg(i);
                    for (var w = i == _leg ? _waypoint : 0; w < points.Length && count < Vertices; w++)
                    {
                        if (!grid.TryPrepare())
                        {
                            return count;
                        }

                        _guide[count++] = (points[w].X, points[w].Z);
                        if (points[w].Connection >= 0)
                        {
                            return count;
                        }
                    }
                }
                else
                {
                    if (!grid.TryPrepare())
                    {
                        return count;
                    }

                    _guide[count++] = (legs[i].ToX, legs[i].ToZ);
                    if (legs[i].Connection >= 0)
                    {
                        return count;
                    }
                }

                if (count > 0 && !grid.Inside(_guide[count - 1].X, _guide[count - 1].Z))
                {
                    break;
                }
            }

            return count;
        }

        /// <summary>Other places of the next portals, a body apart, outward from the preferred crossing.</summary>
        private void Crossings(in LocomotionContext context, LocalGrid grid, RouteBuffer route, double furthest)
        {
            var legs = route.Corridor.Legs;
            for (var i = _leg; i < legs.Length - 1 && i < _leg + 3 && legs[i].Connection < 0; i++)
            {
                var (leg, portal) = (legs[i], legs[i].Portal);
                double ex = portal.Bx - portal.Ax, ez = portal.Bz - portal.Az, width = Math.Sqrt((ex * ex) + (ez * ez));
                if (width < 1)
                {
                    continue;
                }

                var preferred = (((leg.ToX - portal.Ax) * ex) + ((leg.ToZ - portal.Az) * ez)) / width;
                var step = (2 * context.Radius) + 1;
                var to = Math.Sqrt(((leg.ToX - context.X) * (leg.ToX - context.X)) + ((leg.ToZ - context.Z) * (leg.ToZ - context.Z)));
                for (var k = 1; k <= 3; k++)
                {
                    for (var side = -1; side <= 1; side += 2)
                    {
                        if (!grid.TryPrepare())
                        {
                            return;
                        }

                        var at = preferred + (side * k * step);
                        if (at >= 0 && at <= width)
                        {
                            grid.Offer(
                                in context, portal.Ax + (ex * at / width), portal.Az + (ez * at / width),
                                Math.Max(0, furthest - to) + (k * step), legs[i + 1].ToX, legs[i + 1].ToZ);
                        }
                    }
                }
            }
        }

        /// <summary>Other positions of a region round the chosen one, when that is within reach.</summary>
        private void Arrivals(in LocomotionContext context, LocalGrid grid, RouteBuffer route)
        {
            var chosen = route.Terminal;
            if (_goal.IsPoint || chosen.Context != _terrain || !grid.Inside(chosen.X, chosen.Z))
            {
                return;
            }

            var step = (2.0 * context.Radius) + 1;
            for (var i = 0; i < 8; i++)
            {
                if (!grid.TryPrepare())
                {
                    return;
                }

                var (sin, cos) = Math.SinCos(i * Math.PI / 4);
                double x = chosen.X + (cos * step), z = chosen.Z + (sin * step);
                if (_goal.Contains(Math.Round(x), Math.Round(z)))
                {
                    grid.Offer(in context, x, z, step, x, z);
                }
            }
        }
    }
}

/// <summary>
/// A bounded A* over a temporary grid round one actor toward a small set of goals: points at which the guidance can
/// be taken up again. It avoids structure and the observed bodies where they are now, on every edge it keeps.
/// <para>
/// One unit of work is one guidance vertex, sample or other candidate considered (kept or not), goal or cell
/// prepared, body inspected, clearance asked, queue entry taken, node expanded or path node retraced. Each is paid
/// for before it is done, and what retracing the path found so far would cost stays in reserve, so the limit is
/// never passed.
/// </para>
/// </summary>
internal sealed class LocalGrid
{
    public const int MaxGoals = 24;

    private const byte Seen = 1;
    private const byte Listed = 2;
    private const byte Blocked = 3;
    private const byte Closed = 4;

    private static readonly (int X, int Z)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

    private readonly PriorityQueue<int, (double, int)> _open = new();
    private readonly List<int> _chain = [];
    private readonly List<(int X, int Z)> _points = [];
    private readonly (int X, int Z, double Cost)[] _goals = new (int, int, double)[MaxGoals];

    // Cells are valid when stamped with this search's generation, so nothing is cleared between searches.
    private int[] _stamp = [];
    private byte[] _state = [];
    private double[] _cost = [];
    private int[] _parent = [];
    private int[] _depth = [];
    private ulong[] _near = [];
    private int _generation;
    private int _goalCount;
    private long _began;
    private int _limit;
    private int _reserve;
    private bool _short;
    private int _half;
    private int _side;
    private double _cell;
    private double _x;
    private double _z;

    public long Cells { get; private set; }

    public long Bodies { get; private set; }

    public long Clearances { get; private set; }

    public long Expansions { get; private set; }

    public long Queued { get; private set; }

    public long Retraced { get; private set; }

    public long Candidates { get; private set; }

    public long Work => Cells + Bodies + Clearances + Expansions + Queued + Retraced + Candidates;

    /// <summary>Half the side of the window in centimetres.</summary>
    public double Reach => _half * _cell;

    public double Cell => _cell;

    public int Goals => _goalCount;

    public void Trim()
    {
        _open.Clear();
        _open.TrimExcess();
        _chain.Clear();
        _chain.TrimExcess();
        _points.Clear();
        _points.TrimExcess();
        (_stamp, _state, _cost, _parent, _depth, _near) = ([], [], [], [], [], []);
    }

    /// <summary>Starts a search of at most <paramref name="limit"/> units; goals are offered next.</summary>
    public void Begin(in LocomotionContext context, int half, int limit)
    {
        (_half, _side, _limit, _began) = (half, (2 * half) + 1, limit, Work);
        (_cell, _x, _z) = (Math.Max(context.Radius, 20), context.X, context.Z);
        (_goalCount, _reserve, _short) = (0, 1, false);
    }

    public bool Inside(double x, double z) => Math.Abs(x - _x) <= Reach && Math.Abs(z - _z) <= Reach;

    /// <summary>
    /// The part of a segment, as shares of its length, that may lie in the window (a centimetre wider, so that
    /// <see cref="Inside"/> still decides); false when none does.
    /// </summary>
    public bool Clip(double x, double z, double dx, double dz, out double from, out double to)
    {
        (from, to) = (0, 1);
        return Slab(x - _x, dx, Reach + 1, ref from, ref to) && Slab(z - _z, dz, Reach + 1, ref from, ref to);

        static bool Slab(double at, double delta, double reach, ref double from, ref double to)
        {
            if (delta == 0)
            {
                return Math.Abs(at) <= reach;
            }

            double a = (-reach - at) / delta, b = (reach - at) / delta;
            (from, to) = (Math.Max(from, Math.Min(a, b)), Math.Min(to, Math.Max(a, b)));
            return from <= to;
        }
    }

    /// <summary>Pays for considering one candidate, before it is computed; false ends the search.</summary>
    public bool TryPrepare()
    {
        if (!Can(1))
        {
            return false;
        }

        Candidates++;
        return true;
    }

    /// <summary>Pays for work done while choosing goals; false, ending the search, when it is not affordable.</summary>
    public bool TryInspect(int bodies)
    {
        if (!Can(bodies))
        {
            return false;
        }

        Bodies += bodies;
        return true;
    }

    /// <summary>
    /// Offers a place to take the guidance up again, <paramref name="rest"/> centimetres of guidance short of the
    /// furthest offered. It is kept when it is in the window, away from the start, clear of structure and of
    /// bodies, and the first stretch toward <paramref name="onwardX"/> is free of bodies too.
    /// </summary>
    public void Offer(in LocomotionContext context, double x, double z, double rest, double onwardX, double onwardZ)
    {
        int gx = (int)Math.Round(x), gz = (int)Math.Round(z);
        var observations = context.Observations;
        if (_goalCount == MaxGoals || !Inside(gx, gz) || Away(gx, gz, _x, _z) < _cell || !Can(2 + (2 * observations.Length)))
        {
            return;
        }

        for (var i = 0; i < _goalCount; i++)
        {
            if (_goals[i].X == gx && _goals[i].Z == gz)
            {
                return;
            }
        }

        Cells++;
        double ox = onwardX - gx, oz = onwardZ - gz, length = Math.Sqrt((ox * ox) + (oz * oz));
        var probe = Math.Min(length, 2 * context.Radius);
        var (px, pz) = length > 0 ? (gx + (ox * probe / length), gz + (oz * probe / length)) : (gx, (double)gz);
        foreach (ref readonly var o in observations)
        {
            Bodies++;
            double separation = context.Radius + o.Radius + 1;
            if (Away(o.X, o.Z, gx, gz) < separation || (probe > 0 && Geometry2.PointSegment(o.X, o.Z, gx, gz, px, pz) < separation - 1))
            {
                return;
            }
        }

        Clearances++;
        if (context.Segment(gx, gz, gx, gz))
        {
            _goals[_goalCount++] = (gx, gz, Math.Max(0, rest));
        }
    }

    /// <summary>
    /// Searches toward the goals offered and keeps the way found in the context's memory. Without a goal it can only
    /// report progress toward the proxy, never completion.
    /// </summary>
    public LocalSearchOutcome Solve(in LocomotionContext context, double proxyX, double proxyZ)
    {
        var count = _side * _side;
        if (_stamp.Length < count)
        {
            (_stamp, _state, _cost) = (new int[count], new byte[count], new double[count]);
            (_parent, _depth, _near) = (new int[count], new int[count], new ulong[count]);
        }

        if (++_generation == int.MaxValue)
        {
            Array.Clear(_stamp);
            _generation = 1;
        }

        _open.Clear();
        var observed = context.Observations.Length;
        var start = (_half * _side) + _half;
        if (_short || !Can(1 + observed))
        {
            return LocalSearchOutcome.Exhausted;
        }

        Prepare(in context, start, _x, _z, start: true);
        (_state[start], _cost[start], _parent[start], _depth[start]) = (Listed, 0, -1, 0);
        var first = Heuristic(_x, _z, proxyX, proxyZ);
        _open.Enqueue(start, (first / _cell, start));
        var (best, bestAway) = (start, first);
        var (found, goal) = (-1, -1);
        while (found < 0 && _open.Count > 0 && Can(2))
        {
            var at = _open.Dequeue();
            Queued++;
            if (_state[at] == Closed)
            {
                continue;
            }

            _state[at] = Closed;
            Expansions++;
            var (column, row) = (at % _side, at / _side);
            double x = _x + ((column - _half) * _cell), z = _z + ((row - _half) * _cell);
            var away = Heuristic(x, z, proxyX, proxyZ);
            if (away < bestAway)
            {
                (best, bestAway) = (at, away);
            }

            var total = double.MaxValue;
            for (var g = 0; g < _goalCount; g++)
            {
                var (gx, gz, rest) = _goals[g];
                var last = Away(x, z, gx, gz);
                if (last > 1.5 * _cell || last + rest >= total || !Can(1 + Near(at, observed)))
                {
                    continue;
                }

                Clearances++;
                if (context.Segment(x, z, gx, gz) && Open(in context, x, z, gx, gz, _near[at]))
                {
                    (found, goal, total) = (at, g, last + rest);
                }
            }

            if (found >= 0 || _short)
            {
                break;
            }

            foreach (var (stepX, stepZ) in Steps)
            {
                int nc = column + stepX, nr = row + stepZ;
                if ((uint)nc >= (uint)_side || (uint)nr >= (uint)_side)
                {
                    continue;
                }

                var next = (nr * _side) + nc;
                var seen = _stamp[next] == _generation;
                if (seen && _state[next] is Blocked or Closed)
                {
                    continue;
                }

                double nx = _x + ((nc - _half) * _cell), nz = _z + ((nr - _half) * _cell);
                if (!seen)
                {
                    if (!Can(1 + observed))
                    {
                        break;
                    }

                    Prepare(in context, next, nx, nz, start: false);
                    if (_state[next] == Blocked)
                    {
                        continue;
                    }
                }

                var cost = _cost[at] + (stepX != 0 && stepZ != 0 ? 1.41421356 : 1);
                var mask = _near[at] | _near[next];

                // One more than the edge needs: a longer path also needs more in reserve.
                if (cost >= _cost[next] || !Can(2 + (observed > 64 ? observed : System.Numerics.BitOperations.PopCount(mask))))
                {
                    continue;
                }

                Clearances++;
                if (!context.Segment(x, z, nx, nz) || !Open(in context, x, z, nx, nz, mask))
                {
                    continue;
                }

                (_cost[next], _parent[next], _state[next]) = (cost, at, Listed);
                _depth[next] = _depth[at] + 1;
                _reserve = Math.Max(_reserve, _depth[next] + 1);
                _open.Enqueue(next, (cost + (Heuristic(nx, nz, proxyX, proxyZ) / _cell), next));
            }
        }

        var end = found >= 0 ? found : best;
        var nothing = _short ? LocalSearchOutcome.Exhausted : LocalSearchOutcome.NoLocalSolution;
        if (found < 0 && (end == start || first - bestAway < _cell))
        {
            return nothing;
        }

        var (path, reached) = Retain(in context, end, goal);
        if (reached)
        {
            Keep(in context, path, reconnect: true);
            return LocalSearchOutcome.Complete;
        }

        // A prefix is worth walking only if where it ends is itself nearer.
        var (ex, ez) = path.Count > 0 ? path[path.Count - 1] : ((int)_x, (int)_z);
        if (first - Heuristic(ex, ez, proxyX, proxyZ) < _cell)
        {
            return nothing;
        }

        Keep(in context, path, reconnect: false);
        return LocalSearchOutcome.Partial;
    }

    private static void Keep(in LocomotionContext context, LocalPath path, bool reconnect)
    {
        ref var memory = ref context.Memory;
        (memory.Path, memory.PathAt, memory.Reconnect) = (path, 0, reconnect);
    }

    private bool Can(int cost)
    {
        if (!_short && Work - _began + cost + _reserve <= _limit)
        {
            return true;
        }

        _short = true;
        return false;
    }

    private int Near(int cell, int observed) =>
        observed > 64 ? observed : System.Numerics.BitOperations.PopCount(_near[cell]);

    /// <summary>Notes whether an actor could stand at a cell and which bodies can matter to an edge from it.</summary>
    private void Prepare(in LocomotionContext context, int cell, double x, double z, bool start)
    {
        Cells++;
        (_stamp[cell], _state[cell], _cost[cell], _near[cell]) = (_generation, Seen, double.MaxValue, 0);
        var observations = context.Observations;
        for (var i = 0; i < observations.Length; i++)
        {
            Bodies++;
            ref readonly var o = ref observations[i];
            double separation = context.Radius + o.Radius + 1, away = Away(o.X, o.Z, x, z);
            if (away < separation && !start)
            {
                _state[cell] = Blocked;
                return;
            }

            // Edges are at most a cell and a half long.
            if (away < separation + (1.5 * _cell))
            {
                _near[cell] |= 1UL << (i & 63);
            }
        }
    }

    /// <summary>
    /// Whether no observed body is in the way of a segment. A body already overlapped at its start blocks only
    /// closing in further, as physical authority judges it.
    /// </summary>
    private bool Open(in LocomotionContext context, double ax, double az, double bx, double bz, ulong mask)
    {
        var observations = context.Observations;
        var all = observations.Length > 64;
        for (var i = 0; i < observations.Length; i++)
        {
            if (!all && (mask & (1UL << i)) == 0)
            {
                continue;
            }

            Bodies++;
            ref readonly var o = ref observations[i];
            double separation = context.Radius + o.Radius;
            var closest = Geometry2.PointSegment(o.X, o.Z, ax, az, bx, bz);
            if (closest < separation - 1e-6 && closest < Away(o.X, o.Z, ax, az) - 1e-6)
            {
                return false;
            }
        }

        return true;
    }

    private double Heuristic(double x, double z, double proxyX, double proxyZ)
    {
        if (_goalCount == 0)
        {
            return Away(x, z, proxyX, proxyZ);
        }

        var best = double.MaxValue;
        for (var g = 0; g < _goalCount; g++)
        {
            var (gx, gz, rest) = _goals[g];
            best = Math.Min(best, Away(x, z, gx, gz) + rest);
        }

        return best;
    }

    private static double Away(double ax, double az, double bx, double bz) =>
        Math.Sqrt(((ax - bx) * (ax - bx)) + ((az - bz) * (az - bz)));

    /// <summary>
    /// The path's corners, as many as are kept: cells in one direction are one stretch, which needs no further
    /// check, and longer straight stretches are taken where the work left allows checking them. True when the
    /// whole way to the goal is kept.
    /// </summary>
    private (LocalPath Path, bool Reached) Retain(in LocomotionContext context, int end, int goal)
    {
        _chain.Clear();
        for (var at = end; at >= 0; at = _parent[at])
        {
            _chain.Add(at);
            Retraced++;
        }

        // What was held in reserve is spent.
        _reserve = 0;
        _short = false;
        _points.Clear();
        for (var i = _chain.Count - 2; i >= 0; i--)
        {
            var at = _chain[i];
            _points.Add(((int)(_x + (((at % _side) - _half) * _cell)), (int)(_z + (((at / _side) - _half) * _cell))));
        }

        if (goal >= 0 && (_points.Count == 0 || _points[^1] != (_goals[goal].X, _goals[goal].Z)))
        {
            _points.Add((_goals[goal].X, _goals[goal].Z));
        }

        var observed = context.Observations.Length;
        var path = default(LocalPath);
        var (x, z) = ((int)_x, (int)_z);
        var next = 0;
        while (next < _points.Count && path.Count < LocalPath.Capacity)
        {
            var run = next;
            long dx = _points[next].X - x, dz = _points[next].Z - z;
            while (run + 1 < _points.Count)
            {
                long ex = _points[run + 1].X - _points[run].X, ez = _points[run + 1].Z - _points[run].Z;
                if ((dx * ez) - (dz * ex) != 0 || (dx * ex) + (dz * ez) <= 0)
                {
                    break;
                }

                run++;
            }

            for (var j = _points.Count - 1; j > run && Can(1 + observed); j--)
            {
                var (cx, cz) = _points[j];
                Clearances++;
                if (Open(in context, x, z, cx, cz, ulong.MaxValue) && context.Segment(x, z, cx, cz))
                {
                    run = j;
                    break;
                }
            }

            (x, z) = _points[run];
            path = path.With(path.Count, x, z);
            next = run + 1;
        }

        return (path, goal >= 0 && next == _points.Count);
    }
}
