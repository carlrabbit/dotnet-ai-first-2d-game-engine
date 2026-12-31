using Engine.Simulation;

namespace Engine.Navigation;

// M069-SP2 RESEARCH ONLY. An experimental, reversible seam between route guidance and F1's integration and
// physical resolution. Not a proposed production API; it exists on the research branch alone.

/// <summary>What one actor's locomotion wants of this step.</summary>
/// <param name="Steers">False: follow the guidance as F1 does. True: head for the local point.</param>
/// <param name="X">Local point, centimetres.</param>
/// <param name="Z">Local point, centimetres.</param>
/// <param name="Scale">Share of the preferred speed, 0 to 1; 0 waits.</param>
public readonly record struct LocomotionDecision(bool Steers, double X, double Z, double Scale)
{
    public static LocomotionDecision Follow(double scale = 1) => new(false, 0, 0, scale);

    public static LocomotionDecision Toward(double x, double z, double scale = 1) => new(true, x, z, scale);

    public static LocomotionDecision Wait => new(false, 0, 0, 0);
}

/// <summary>Chooses local movement. Physical acceptance stays with movement.</summary>
public interface ILocomotion
{
    LocomotionDecision Decide(in LocomotionView view);

    /// <summary>A step was committed by the movement batch itself. Not called for staged or rejected batches.</summary>
    void Published(EntityId actor, long request, int x, int z, bool refused);
}

/// <summary>Another actor as committed, seen by one that decides.</summary>
/// <param name="Radius">Body radius; for a passive body the radius that encloses its map.</param>
/// <param name="Hard">Whether movement itself keeps the two apart.</param>
/// <param name="Vx">Velocity of its last accepted step, cm/s; zero if it did not move.</param>
/// <param name="Vz">Velocity of its last accepted step, cm/s; zero if it did not move.</param>
public readonly record struct Neighbour(
    EntityId Actor, double X, double Z, double Radius, bool Participates, bool Hard, uint Categories, double Vx, double Vz);

/// <summary>One timed accepted path, for an observer outside the measured loop.</summary>
public readonly record struct TimedPoint(double X, double Z, double T);

/// <summary>The narrow read only observation of one deciding actor. It cannot be kept past the call.</summary>
public readonly ref struct LocomotionView
{
    private readonly MovementService _service;
    private readonly SimContext _context;
    private readonly int _profile;
    private readonly int _passiveRole;
    private readonly uint _collides;

    internal LocomotionView(
        MovementService service, SimContext context, EntityId actor, in Mover mover, int profile, in SpatialBody body,
        in ActorInteraction own, uint categories, TerrainContextId terrain, double seconds, double speed, double tx, double tz,
        ReadOnlySpan<(double X, double Z)> ahead)
    {
        _service = service;
        _context = context;
        (_profile, _passiveRole, _collides) = (profile, own.PassiveRole, own.Collides);
        (Actor, Token, Request, Now, Seconds) = (actor, mover.Token, mover.Request, context.Now, seconds);
        (X, Z, Radius, Categories, Context, Speed) = (body.Position.X, body.Position.Z, own.Radius, categories, terrain, speed);
        (TargetX, TargetZ) = (tx, tz);
        Ahead = ahead;
        double dx = tx - X, dz = tz - Z;
        Distance = Math.Sqrt((dx * dx) + (dz * dz));
        (PreferredX, PreferredZ) = Distance > 1e-6 ? (dx / Distance, dz / Distance) : (0, 0);
    }

    public EntityId Actor { get; }

    public long Token { get; }

    public long Request { get; }

    public SimulationInstant Now { get; }

    public double Seconds { get; }

    /// <summary>The committed pose.</summary>
    public int X { get; }

    public int Z { get; }

    public int Radius { get; }

    public uint Categories { get; }

    public TerrainContextId Context { get; }

    /// <summary>Preferred speed here, cm/s.</summary>
    public double Speed { get; }

    /// <summary>The guidance point: the current route waypoint, or a point ahead along a direction.</summary>
    public double TargetX { get; }

    public double TargetZ { get; }

    /// <summary>A few route waypoints after the guidance point, ending at a connection.</summary>
    public ReadOnlySpan<(double X, double Z)> Ahead { get; }

    /// <summary>Unit vector to the guidance point.</summary>
    public double PreferredX { get; }

    public double PreferredZ { get; }

    public double Distance { get; }

    /// <summary>Whether the actor's profile can walk a straight segment as far as structure goes.</summary>
    public bool Clear(double x0, double z0, double x1, double z1) =>
        _service.Navigation.IsClear(_context, _profile, Context, x0, z0, x1, z1);

    /// <summary>Fills <paramref name="into"/> with the actors whose edge may be within <paramref name="range"/>.</summary>
    public void Neighbours(double range, List<Neighbour> into) =>
        _service.Observe(_context, Actor, X, Z, Radius, Categories, Context, _collides, range, into);

    /// <summary>
    /// Room left between this actor's circle swept along a segment and another actor; negative overlaps. A passive
    /// body is measured against its real map.
    /// </summary>
    public double Gap(in Neighbour other, double ax, double az, double bx, double bz) => other.Participates
        ? Geometry2.PointSegment(other.X, other.Z, ax, az, bx, bz) - Radius - other.Radius
        : _service.PassiveDistance(_context, other.Actor, _passiveRole, ax, az, bx, bz) - Radius;
}

public sealed partial class MovementService
{
    private const double DirectionLookahead = 300;

    private readonly Dictionary<EntityId, (double Vx, double Vz, SimulationInstant At, bool Steered)> _accepted = [];
    private readonly SpatialResults _seenNearby = new(64);
    private SimulationInstant _publishedAt;

    /// <summary>Research: null is F1's direct movement exactly.</summary>
    public ILocomotion? Locomotion { get; set; }

    /// <summary>Research: receives each published path, actor, points, batch seconds and whether it was refused.</summary>
    public Action<EntityId, IReadOnlyList<TimedPoint>, double, bool>? PathObserver { get; set; }

    /// <summary>Research: routes planned since composition, first plans and replans alike.</summary>
    public long RoutePlans => _routeSerial;

    internal NavigationService Navigation => _navigation;

    internal double PassiveDistance(SimContext context, EntityId actor, int role, double ax, double az, double bx, double bz)
    {
        var body = context.Read(_bodies).Get(actor);
        return MaskDistance(in body, role, ax, az, bx, bz);
    }

    internal void Observe(
        SimContext context, EntityId self, int px, int pz, int own, uint ownCategories, TerrainContextId terrain, uint collides,
        double range, List<Neighbour> into)
    {
        into.Clear();
        var found = _seenNearby;
        var reach = own + range + _largestRadius + _boundsGap + 1;
        var area = new SpatialArea(
            Saturate(Math.Floor(px - reach)), Saturate(Math.Floor(pz - reach)),
            Saturate(Math.Ceiling(px + reach)), Saturate(Math.Ceiling(pz + reach)));
        context.Spatial(_bodies).Query(in area, found);
        var members = context.Read(_navigation.Members);
        var bodies = context.Read(_bodies);
        var interactions = context.Read(Interactions);
        var bit = 1UL << (terrain.Value - 1);
        foreach (var other in found.Items)
        {
            if (other == self || !members.TryGet(other, out var member) || member.Role != NavigationRole.Actor ||
                member.Contexts != bit)
            {
                continue;
            }

            var body = bodies.Get(other);
            var categories = CategoriesOf(in body);
            var participates = interactions.TryGet(other, out var interaction);
            var hard = Matches(collides, categories) || (participates && Matches(interaction.Collides, ownCategories));
            var radius = participates ? interaction.Radius : Enclosing(in body);
            var (vx, vz) = _accepted.TryGetValue(other, out var last) && last.At == _publishedAt ? (last.Vx, last.Vz) : (0, 0);
            into.Add(new Neighbour(other, body.Position.X, body.Position.Z, radius, participates, hard, categories, vx, vz));
        }
    }

    private double Enclosing(in SpatialBody body)
    {
        var state = _navigation.Catalog.Find(body.Definition, body.State)!;
        var radius = 0.0;
        foreach (var role in state.Geometry)
        {
            if (role.Mask is { Count: > 0 } mask)
            {
                double cell = mask.CellCentimeters;
                var x = Math.Max(Math.Abs((mask.OffsetX + mask.MinColumn) * cell), Math.Abs((mask.OffsetX + mask.MaxColumn + 1) * cell));
                var z = Math.Max(Math.Abs((mask.OffsetZ + mask.MinRow) * cell), Math.Abs((mask.OffsetZ + mask.MaxRow + 1) * cell));
                radius = Math.Max(radius, Math.Sqrt((x * x) + (z * z)));
            }
        }

        return radius;
    }

    /// <summary>Asks the strategy about one actor whose guidance is the given point.</summary>
    private LocomotionDecision Ask(
        SimContext context, EntityId actor, in Mover mover, Compiled policy, TerrainContextId terrain, in SpatialBody body,
        double seconds, double tx, double tz, List<(double X, double Z)>? ahead = null)
    {
        var own = context.Read(Interactions).Get(actor);
        double dx = tx - body.Position.X, dz = tz - body.Position.Z;
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        var speed = length > 1e-6
            ? SpeedAt(policy, terrain, body.Position.X, body.Position.Z, dx / length, dz / length, Math.Min(length, IntegrationStep))
            : policy.Source.Speed;
        var view = new LocomotionView(
            this, context, actor, in mover, policy.Profile, in body, in own, CategoriesOf(in body), terrain, seconds, speed, tx, tz,
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ahead));
        var decision = Locomotion!.Decide(in view);

        // Heading for the guidance point itself is following it: waypoints and arrival stay F1's.
        if (decision.Steers && Math.Abs(decision.X - tx) < 1e-6 && Math.Abs(decision.Z - tz) < 1e-6)
        {
            decision = LocomotionDecision.Follow(decision.Scale);
        }

        return decision with { Scale = Math.Clamp(decision.Scale, 0, 1) };
    }

    /// <summary>A straight local step, never past its point.</summary>
    private void Head(
        Compiled policy, TerrainContextId terrain, in LocomotionDecision decision, ref double x, ref double z, double seconds, int first)
    {
        double dx = decision.X - x, dz = decision.Z - z;
        var limit = Math.Sqrt((dx * dx) + (dz * dz));
        if (limit <= 1e-6 || decision.Scale <= 0)
        {
            return;
        }

        (dx, dz) = (dx / limit, dz / limit);
        var remaining = seconds;
        var pace = 0.0;
        for (var i = 0; remaining > 1e-9 && limit > 1e-9 && i < 100_000; i++)
        {
            var speed = SpeedAt(policy, terrain, x, z, dx, dz, Math.Min(limit, IntegrationStep)) * decision.Scale;
            if (i > 0 && speed != pace)
            {
                Mark(first, x, z, seconds - remaining);
            }

            pace = speed;
            var step = Math.Min(Math.Min(IntegrationStep, limit), speed * remaining);
            x += dx * step;
            z += dz * step;
            limit -= step;
            remaining -= step / speed;
        }

        // Reaching the point early leaves the rest of the step standing there.
        if (remaining > 1e-9)
        {
            Mark(first, x, z, seconds - remaining);
        }
    }

    /// <summary>
    /// Lets a local step count as passing route waypoints: only those without a connection, from whose far side
    /// the next one is in clear view. Guidance stays structural.
    /// </summary>
    private void Pass(SimContext context, Compiled policy, TerrainContextId terrain, RouteBuffer route, ref int leg, ref int waypoint, double x, double z)
    {
        var legs = route.Corridor.Legs.Length;
        while (leg < legs && Load(context, policy, route, leg))
        {
            var points = route.Leg(leg);
            if (waypoint >= points.Length)
            {
                (leg, waypoint) = (leg + 1, 0);
                continue;
            }

            var current = points[waypoint];
            if (Following(context, policy, route, leg, waypoint) is not { } next)
            {
                return;
            }

            var near = Square(current.X - x, current.Z - z) <= Square(2 * NavigationRadius(policy), 0);
            var beyond = Square(next.X - x, next.Z - z) <= Square(next.X - current.X, next.Z - current.Z);
            if (!(near || beyond) || !_navigation.IsClear(context, policy.Profile, terrain, x, z, next.X, next.Z))
            {
                return;
            }

            waypoint++;
        }

        static double Square(double a, double b) => (a * a) + (b * b);
    }

    /// <summary>The waypoint after one that has no connection, if the route has one.</summary>
    private (double X, double Z)? Following(SimContext context, Compiled policy, RouteBuffer route, int leg, int waypoint)
    {
        var points = route.Leg(leg);
        if (points[waypoint].Connection >= 0)
        {
            return null;
        }

        if (waypoint + 1 < points.Length)
        {
            return (points[waypoint + 1].X, points[waypoint + 1].Z);
        }

        if (leg + 1 < route.Corridor.Legs.Length && Load(context, policy, route, leg + 1) && route.Leg(leg + 1) is { Length: > 0 } following)
        {
            return (following[0].X, following[0].Z);
        }

        return null;
    }

    private const int Looked = 16;

    private readonly List<(double X, double Z)> _ahead = new(Looked);

    private void Ahead(SimContext context, Compiled policy, RouteBuffer route, int leg, int waypoint)
    {
        _ahead.Clear();
        while (_ahead.Count < Looked && Following(context, policy, route, leg, waypoint) is { } next)
        {
            _ahead.Add(next);
            if (++waypoint >= route.Leg(leg).Length)
            {
                (leg, waypoint) = (leg + 1, 0);
            }
        }
    }

    private double NavigationRadius(Compiled policy) => _navigation.Definition(policy.Profile).Radius;

    private void Publish(SimContext context)
    {
        if (Locomotion is null && PathObserver is null)
        {
            return;
        }

        foreach (ref readonly var p in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_proposals))
        {
            var refused = p.Mover.Status == MovementStatus.Blocked;
            if (Locomotion is { } locomotion)
            {
                var (vx, vz) = (0.0, 0.0);
                if (p.Body is { } body && p.Seconds > 0)
                {
                    (vx, vz) = ((body.Position.X - p.FromX) / p.Seconds, (body.Position.Z - p.FromZ) / p.Seconds);
                }

                _accepted[p.Actor] = (vx, vz, context.Now, p.Steered);
                var at = p.Body?.Position;
                locomotion.Published(p.Actor, p.Mover.Request, at?.X ?? p.FromX, at?.Z ?? p.FromZ, refused);
            }

            if (PathObserver is { } observer && p.Count > 0)
            {
                _observed.Clear();
                for (var i = p.First; i < p.First + (p.Refused ? 1 : p.Count); i++)
                {
                    _observed.Add(new TimedPoint(_path[i].X, _path[i].Z, _path[i].T));
                }

                observer(p.Actor, _observed, p.Seconds, p.Refused);
            }
        }

        _publishedAt = context.Now;
    }

    private readonly List<TimedPoint> _observed = [];
}
