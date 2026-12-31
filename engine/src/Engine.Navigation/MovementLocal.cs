using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>Composition of local movement beyond the policies themselves.</summary>
public sealed record MovementOptions
{
    /// <summary>Strategies policies name and requests switch between; <see cref="Locomotion.Direct"/> is always one.</summary>
    public IReadOnlyList<Locomotion> Locomotions { get; init; } = [];

    /// <summary>Work units all local searches of one step share.</summary>
    public int SearchAllowance { get; init; } = 16_000;

    /// <summary>Work units one search may use; a step starts one only with this much left.</summary>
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
    int PeakStepWork)
{
    public long Work => Cells + Bodies + Clearances + Expansions;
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
                    _peakStepWork);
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
            if (movers.Get(actor).Maneuver.DeferredSince is var since && since != default)
            {
                _waiting.Add((since, actor));
            }
        }

        _waiting.Sort(static (a, b) => a.Since != b.Since ? a.Since.CompareTo(b.Since) : a.Actor.Index.CompareTo(b.Actor.Index));
        foreach (var (_, actor) in _waiting)
        {
            if (_reserved + _options.SearchWork > _allowance)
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
        private int _profile;
        private TerrainContextId _terrain;

        public void Set(int profile, TerrainContextId terrain) => (_profile, _terrain) = (profile, terrain);

        public bool Clear(SimContext context, double x0, double z0, double x1, double z1) =>
            service._navigation.IsClear(context, _profile, _terrain, x0, z0, x1, z1);

        public void Count() => service._reconsiderations++;

        public LocalSearchOutcome Search(in LocomotionContext context)
        {
            ref var memory = ref context.Memory;
            var granted = service._granted.Remove(context.Actor);
            var free = service._allowance - (granted ? service._reserved - service._options.SearchWork : service._reserved);
            if (granted)
            {
                service._reserved -= service._options.SearchWork;
            }

            if (free < service._options.SearchWork)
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
            var before = service._grid.Work;
            var outcome = service._grid.Run(in context, service._options.SearchCells, service._options.SearchWork);
            var used = (int)(service._grid.Work - before);
            service._allowance -= used;
            return outcome;
        }
    }
}

/// <summary>
/// A bounded A* over a temporary grid round one actor, avoiding structure and the observed bodies where they are
/// now. Every cell prepared, body inspected, clearance asked and node expanded is one unit of work.
/// </summary>
internal sealed class LocalGrid
{
    private static readonly (int X, int Z)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

    private readonly PriorityQueue<int, (double, int)> _open = new();
    private readonly List<int> _path = [];
    private byte[] _state = [];
    private double[] _cost = [];
    private int[] _parent = [];

    public long Cells { get; private set; }

    public long Bodies { get; private set; }

    public long Clearances { get; private set; }

    public long Expansions { get; private set; }

    public long Work => Cells + Bodies + Clearances + Expansions;

    public void Trim()
    {
        _open.Clear();
        _open.TrimExcess();
        _path.Clear();
        _path.TrimExcess();
        (_state, _cost, _parent) = ([], [], []);
    }

    public LocalSearchOutcome Run(in LocomotionContext context, int half, int limit)
    {
        var side = (2 * half) + 1;
        var count = side * side;
        if (_state.Length < count)
        {
            (_state, _cost, _parent) = (new byte[count], new double[count], new int[count]);
        }

        Array.Clear(_state, 0, count);
        _open.Clear();
        double cell = Math.Max(context.Radius, 20), ox = context.X, oz = context.Z;
        double goalX = context.TargetX, goalZ = context.TargetZ;
        var began = Work;

        // A goal beyond the window is replaced by where the way to it leaves the window.
        double reach = (half - 1) * cell, distance = context.Distance;
        if (distance > reach)
        {
            (goalX, goalZ) = (ox + ((goalX - ox) * reach / distance), oz + ((goalZ - oz) * reach / distance));
        }

        var start = (half * side) + half;
        _state[start] = 1;
        _cost[start] = 0;
        _parent[start] = -1;
        Cells++;
        _open.Enqueue(start, (Away(ox, oz), start));
        var (best, bestAway) = (start, Away(ox, oz));
        var found = -1;
        var exhausted = false;
        while (_open.TryDequeue(out var at, out _))
        {
            if (_state[at] == 4)
            {
                continue;
            }

            // One expansion's neighbours are paid for in advance, so the limit is never passed.
            if (Work - began + (8 * (context.Observations.Length + 2)) + 1 > limit)
            {
                exhausted = true;
                break;
            }

            _state[at] = 4;
            Expansions++;
            var (column, row) = (at % side, at / side);
            double x = ox + ((column - half) * cell), z = oz + ((row - half) * cell);
            var away = Away(x, z);
            if (away < bestAway)
            {
                (best, bestAway) = (at, away);
            }

            if (away <= cell)
            {
                found = at;
                break;
            }

            foreach (var (stepX, stepZ) in Steps)
            {
                int nc = column + stepX, nr = row + stepZ;
                if ((uint)nc >= (uint)side || (uint)nr >= (uint)side)
                {
                    continue;
                }

                var next = (nr * side) + nc;
                if (_state[next] is 3 or 4)
                {
                    continue;
                }

                double nx = ox + ((nc - half) * cell), nz = oz + ((nr - half) * cell);
                if (_state[next] == 0)
                {
                    Cells++;
                    _state[next] = Taken(in context, nx, nz) ? (byte)3 : (byte)1;
                    _cost[next] = double.MaxValue;
                    if (_state[next] == 3)
                    {
                        continue;
                    }
                }

                var cost = _cost[at] + (stepX != 0 && stepZ != 0 ? 1.41421356 : 1);
                if (cost >= _cost[next])
                {
                    continue;
                }

                Clearances++;
                if (!context.Segment(x, z, nx, nz))
                {
                    continue;
                }

                _cost[next] = cost;
                _parent[next] = at;
                _state[next] = 2;
                _open.Enqueue(next, (cost + (Away(nx, nz) / cell), next));
            }
        }

        var end = found >= 0 ? found : best;
        if (end == start || (found < 0 && Away(ox, oz) - bestAway < cell))
        {
            return exhausted ? LocalSearchOutcome.Exhausted : LocalSearchOutcome.NoLocalSolution;
        }

        Keep(in context, end, side, half, cell, began + limit);
        return found >= 0 ? LocalSearchOutcome.Complete : LocalSearchOutcome.Partial;

        double Away(double x, double z) => Math.Sqrt(((goalX - x) * (goalX - x)) + ((goalZ - z) * (goalZ - z)));
    }

    /// <summary>Whether an actor could not stand at a cell for the observed bodies.</summary>
    private bool Taken(in LocomotionContext context, double x, double z)
    {
        foreach (ref readonly var o in context.Observations)
        {
            Bodies++;
            double separation = context.Radius + o.Radius + 1;
            if (((o.X - x) * (o.X - x)) + ((o.Z - z) * (o.Z - z)) < separation * separation)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The path's corners, pulled straight where nothing is in the way, as many as are kept.</summary>
    private void Keep(in LocomotionContext context, int end, int side, int half, double cell, long until)
    {
        _path.Clear();
        for (var at = end; at >= 0; at = _parent[at])
        {
            _path.Add(at);
        }

        double x = context.X, z = context.Z;
        var (ox, oz) = (x, z);
        var path = default(LocalPath);
        var i = _path.Count - 2;
        while (i >= 0 && path.Count < LocalPath.Capacity)
        {
            var chosen = i;
            // Pulling straight stops at the work limit; the path then follows its cells.
            for (var j = 0; j < i && Work + context.Observations.Length + 1 <= until; j++)
            {
                var (cx, cz) = Point(_path[j]);
                Clearances++;
                if (Open(in context, x, z, cx, cz) && context.Segment(x, z, cx, cz))
                {
                    chosen = j;
                    break;
                }
            }

            (x, z) = Point(_path[chosen]);
            path = path.With(path.Count, (int)Math.Round(x), (int)Math.Round(z));
            i = chosen - 1;
        }

        context.Memory.Path = path;
        context.Memory.PathAt = 0;

        (double X, double Z) Point(int at) =>
            (ox + (((at % side) - half) * cell), oz + (((at / side) - half) * cell));
    }

    private bool Open(in LocomotionContext context, double ax, double az, double bx, double bz)
    {
        foreach (ref readonly var o in context.Observations)
        {
            Bodies++;
            if (Geometry2.PointSegment(o.X, o.Z, ax, az, bx, bz) < context.Radius + o.Radius)
            {
                return false;
            }
        }

        return true;
    }
}
