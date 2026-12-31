using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>What a strategy asks of one step. Physical authority decides what of it happens.</summary>
public readonly record struct Steering(SteeringMode Mode, double X, double Z, double SpeedScale)
{
    /// <summary>Walk the guidance as direct movement does, at a share of the speed.</summary>
    public static Steering Follow(double speedScale = 1) => new(SteeringMode.Follow, 0, 0, speedScale);

    /// <summary>Walk straight at a point, not past it.</summary>
    public static Steering To(double x, double z, double speedScale = 1) => new(SteeringMode.To, x, z, speedScale);

    public static Steering Wait => new(SteeringMode.Wait, 0, 0, 0);
}

public enum SteeringMode : byte
{
    Follow,
    To,
    Wait,
}

/// <summary>
/// Another actor as committed before this step. <see cref="VelocityX"/> is its last accepted velocity in
/// centimetres a second, zero when it did not move lately. <see cref="Hard"/> says physical resolution keeps the two
/// apart.
/// </summary>
public readonly record struct LocalObservation(
    EntityId Actor, double X, double Z, double VelocityX, double VelocityZ, int Radius, uint Categories, bool Hard);

/// <summary>Up to four points of a local detour, kept with the request's committed state.</summary>
public readonly record struct LocalPath(int Count, long A, long B, long C, long D)
{
    public const int Capacity = 4;

    public (int X, int Z) this[int index]
    {
        get
        {
            var packed = index switch { 0 => A, 1 => B, 2 => C, _ => D };
            return ((int)(packed >> 32), (int)packed);
        }
    }

    public LocalPath With(int index, int x, int z)
    {
        var packed = ((long)x << 32) | (uint)z;
        return index switch
        {
            0 => this with { A = packed, Count = Math.Max(Count, 1) },
            1 => this with { B = packed, Count = Math.Max(Count, 2) },
            2 => this with { C = packed, Count = Math.Max(Count, 3) },
            _ => this with { D = packed, Count = 4 },
        };
    }
}

/// <summary>
/// The committed memory of a request's local behaviour. It is published with the pose it led to, so a rolled back
/// step leaves none of it. A strategy switch, a new request or a new corridor starts it afresh; the request's
/// <see cref="MovementProgress"/> is kept. <see cref="Data"/> is an authored policy's own.
/// </summary>
public record struct Maneuver
{
    public byte Phase { get; set; }

    /// <summary>Which way an obstacle is passed: -1, 1 or 0 for not chosen.</summary>
    public sbyte Side { get; set; }

    public byte Cycles { get; set; }

    public double HeadingX { get; set; }

    public double HeadingZ { get; set; }

    public double AnchorX { get; set; }

    public double AnchorZ { get; set; }

    /// <summary>The guidance point the maneuver was begun toward.</summary>
    public double AimX { get; set; }

    public double AimZ { get; set; }

    /// <summary>Distance to the guidance target when the maneuver began.</summary>
    public double AnchorDistance { get; set; }

    /// <summary>Distance covered since the anchor.</summary>
    public double Travel { get; set; }

    public SimulationInstant NextThought { get; set; }

    public int Thoughts { get; set; }

    public LocalPath Path { get; set; }

    public int PathAt { get; set; }

    public LocalSearchOutcome Search { get; set; }

    /// <summary>The path ends where the guidance is taken up anew: a search's goal.</summary>
    internal bool Reconnect { get; set; }

    /// <summary>The actor has left the straight guidance, which is then checked before it is followed again.</summary>
    internal bool Deviated { get; set; }

    /// <summary>Since when a search has been waiting for allowance; default when none is.</summary>
    public SimulationInstant DeferredSince { get; set; }

    public long Data { get; set; }
}

public enum LocalSearchOutcome : byte
{
    None,

    /// <summary>The whole way to a place where the guidance can be taken up again is kept.</summary>
    Complete,

    /// <summary>
    /// A way whose kept end is nearer than where it began, but is no such place: cut off by the window, the kept
    /// corners or the work limit.
    /// </summary>
    Partial,

    /// <summary>No allowance was left in this step; asked again later.</summary>
    Deferred,

    /// <summary>The search's own work limit ran out first.</summary>
    Exhausted,

    /// <summary>Nothing nearer can be reached inside the window. Not a statement about the world.</summary>
    NoLocalSolution,
}

/// <summary>
/// One actor's view while it decides a step: committed state only, no plan, claim or activity. Valid only during
/// the call.
/// </summary>
public ref struct LocomotionContext
{
    private readonly SimContext _sim;
    private readonly ILocalGeometry _geometry;
    private readonly ref Maneuver _memory;

    internal LocomotionContext(SimContext sim, ILocalGeometry geometry, ref Maneuver memory)
    {
        _sim = sim;
        _geometry = geometry;
        _memory = ref memory;
    }

    public EntityId Actor { get; internal init; }

    public double X { get; internal init; }

    public double Z { get; internal init; }

    public int Radius { get; internal init; }

    /// <summary>The next point of the guidance, or far along the requested direction.</summary>
    public double TargetX { get; internal init; }

    public double TargetZ { get; internal init; }

    /// <summary>Centimetres a second on the ground the actor stands on.</summary>
    public double Speed { get; internal init; }

    public double Seconds { get; internal init; }

    public SimulationInstant Now { get; internal init; }

    /// <summary>The previous step was refused.</summary>
    public bool Obstructed { get; internal init; }

    public double VelocityX { get; internal init; }

    public double VelocityZ { get; internal init; }

    public MovementProgress Progress { get; internal init; }

    /// <summary>Nearby actors, nearest first, within the strategy's observation radius.</summary>
    public ReadOnlySpan<LocalObservation> Observations { get; internal init; }

    public readonly ref Maneuver Memory => ref _memory;

    public readonly double Distance => Math.Sqrt(((TargetX - X) * (TargetX - X)) + ((TargetZ - Z) * (TargetZ - Z)));

    /// <summary>The unit direction of the guidance.</summary>
    public readonly (double X, double Z) Preferred
    {
        get
        {
            var d = Distance;
            return d > 1e-9 ? ((TargetX - X) / d, (TargetZ - Z) / d) : (0, 0);
        }
    }

    /// <summary>Whether it is time to reconsider: the interval passed or the last step was refused.</summary>
    public readonly bool Due => Obstructed || Now >= _memory.NextThought;

    /// <summary>Records a reconsideration and puts the next one an interval of semantic time away.</summary>
    public readonly void Thought(SimulationDuration interval)
    {
        _memory.NextThought = Now + interval;
        _memory.Thoughts++;
        _geometry.Count();
    }

    /// <summary>Whether the straight way keeps the profile's clearance from structure.</summary>
    public readonly bool Clear(double toX, double toZ) => _geometry.Clear(_sim, X, Z, toX, toZ);

    internal readonly bool Segment(double x0, double z0, double x1, double z1) => _geometry.Clear(_sim, x0, z0, x1, z1);

    /// <summary>
    /// How far one can go along a unit direction, up to <paramref name="length"/>, before touching structure or an
    /// observed actor whose categories are in <paramref name="avoid"/> or that is hard to pass.
    /// </summary>
    public readonly double Free(double dirX, double dirZ, double length, uint avoid = SpatialReader.AllCategories)
    {
        var free = length;
        foreach (ref readonly var o in Observations)
        {
            if (o.Hard || (o.Categories & avoid) != 0 || avoid == SpatialReader.AllCategories)
            {
                free = Math.Min(free, Reach(dirX, dirZ, o.X - X, o.Z - Z, Radius + o.Radius));
            }
        }

        // Structure only shortens: halve toward the last clear length.
        while (free > 1 && !Clear(X + (dirX * free), Z + (dirZ * free)))
        {
            free /= 2;
        }

        return free > 1 ? free : 0;
    }

    /// <summary>Distance along a direction until two circles touch; already overlapping only blocks closing in.</summary>
    private static double Reach(double dirX, double dirZ, double ox, double oz, double separation)
    {
        var along = (ox * dirX) + (oz * dirZ);
        if (along <= 0)
        {
            return double.MaxValue;
        }

        var across = (ox * ox) + (oz * oz) - (along * along);
        var within = (separation * separation) - across;
        return within <= 0 ? double.MaxValue : Math.Max(0, along - Math.Sqrt(within));
    }

    /// <summary>
    /// Searches the neighbourhood for a way round observed actors and structure toward the guidance, writing the
    /// path to <see cref="Maneuver.Path"/>. Work is drawn from the step's shared allowance.
    /// </summary>
    public readonly LocalSearchOutcome Search()
    {
        var outcome = _geometry.Search(in this);
        _memory.Search = outcome;
        return outcome;
    }
}

internal interface ILocalGeometry
{
    bool Clear(SimContext context, double x0, double z0, double x1, double z1);

    LocalSearchOutcome Search(in LocomotionContext context);

    void Count();
}

/// <summary>
/// How an actor gets along its guidance. Register instances at composition with <see cref="MovementOptions"/>; they
/// are shared by every actor that selects them and must hold no per actor state: that is <see cref="Maneuver"/>.
/// Compose behaviour by calling or wrapping other strategies.
/// </summary>
public abstract class Locomotion
{
    protected Locomotion(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>How far around the actor others are observed; 0 observes nobody.</summary>
    public virtual int ObservationRadius => 0;

    public abstract Steering Steer(ref LocomotionContext context);

    /// <summary>Walks the guidance exactly and looks at nobody: the default.</summary>
    public static Locomotion Direct { get; } = new DirectLocomotion();

    private sealed class DirectLocomotion() : Locomotion("direct")
    {
        public override Steering Steer(ref LocomotionContext context) => Steering.Follow();
    }
}

public static class Mechanisms
{
    /// <summary>
    /// The share of speed that keeps the gap to what lies ahead: 1 when more than <paramref name="headway"/>
    /// seconds of travel are free, 0 at contact.
    /// </summary>
    public static double GapSpeed(in LocomotionContext context, double dirX, double dirZ, double headway, uint avoid)
    {
        var lookahead = Math.Min(context.Speed * headway, context.Distance);
        if (lookahead <= 1)
        {
            return 1;
        }

        var free = context.Free(dirX, dirZ, lookahead, avoid);
        return free >= lookahead - 1e-6 ? 1 : Math.Clamp((free - 2) / lookahead, 0, 1);
    }

    /// <summary>
    /// Walks the current detour on; false when none is left or its next stretch is no longer free. A refused step also
    /// drops it, unless it was <paramref name="found"/> just now, in answer to that refusal. Every observed body is
    /// looked for on the stretch about to be walked, as the search that found the path looked for them.
    /// </summary>
    public static bool ContinuePath(in LocomotionContext context, out Steering steering, bool found = false)
    {
        ref var memory = ref context.Memory;
        steering = Steering.Wait;
        while (memory.PathAt < memory.Path.Count)
        {
            var (x, z) = memory.Path[memory.PathAt];
            double dx = x - context.X, dz = z - context.Z;
            var distance = Math.Sqrt((dx * dx) + (dz * dz));
            if (distance <= 2)
            {
                memory.PathAt++;
                continue;
            }

            var probe = Math.Min(distance, Math.Max(2 * context.Radius, context.Speed * context.Seconds));
            if ((context.Obstructed && !found) || context.Free(dx / distance, dz / distance, probe, 0) < probe - 1 ||
                Crowded(in context, context.X + (dx * probe / distance), context.Z + (dz * probe / distance)))
            {
                memory.Reconnect = false;
                break;
            }

            steering = Steering.To(x, z);
            return true;
        }

        memory.Path = default;
        memory.PathAt = 0;
        return false;
    }

    // A centimetre of slack: poses are whole, and a kept path may touch.
    private static bool Crowded(in LocomotionContext context, double toX, double toZ)
    {
        foreach (ref readonly var o in context.Observations)
        {
            double separation = context.Radius + o.Radius - 1;
            var closest = Geometry2.PointSegment(o.X, o.Z, context.X, context.Z, toX, toZ);
            if (closest < separation &&
                closest < Math.Sqrt(((o.X - context.X) * (o.X - context.X)) + ((o.Z - context.Z) * (o.Z - context.Z))) - 1)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Any strategy, slowed to keep the gap ahead: composition that changes neither.</summary>
public sealed class GapKeeping(string name, Locomotion inner, double headway = 1, uint avoid = SpatialReader.AllCategories)
    : Locomotion(name)
{
    public override int ObservationRadius => Math.Max(300, inner.ObservationRadius);

    public override Steering Steer(ref LocomotionContext context)
    {
        var steering = inner.Steer(ref context);
        if (steering.Mode == SteeringMode.Wait)
        {
            return steering;
        }

        var (dx, dz) = context.Preferred;
        if (steering.Mode == SteeringMode.To)
        {
            (dx, dz) = (steering.X - context.X, steering.Z - context.Z);
            var length = Math.Sqrt((dx * dx) + (dz * dz));
            (dx, dz) = length > 1e-9 ? (dx / length, dz / length) : (0, 0);
        }

        return steering with { SpeedScale = steering.SpeedScale * Mechanisms.GapSpeed(in context, dx, dz, headway, avoid) };
    }
}

/// <summary>
/// Reactive steering: when the way ahead is taken, scores a few headings by progress, free length, continuity and,
/// when predictive, time to contact with the observed velocities. A chosen heading is kept until the next
/// reconsideration or a refused step. No heading is promised collision free.
/// </summary>
public sealed class SamplingLocomotion : Locomotion
{
    private static readonly double[] Angles = [0, -25, 25, -50, 50, -75, 75, -100, 100, -135, 135];

    public SamplingLocomotion(string name = "sampling")
        : base(name)
    {
    }

    public bool Predictive { get; init; } = true;

    public uint Avoid { get; init; } = SpatialReader.AllCategories;

    public double Horizon { get; init; } = 1.5;

    public SimulationDuration Reconsideration { get; init; } = SimulationDuration.FromMilliseconds(300);

    public override int ObservationRadius => 400;

    public override Steering Steer(ref LocomotionContext context)
    {
        ref var memory = ref context.Memory;
        var (px, pz) = context.Preferred;
        var lookahead = Math.Min(context.Distance, Math.Max(3 * context.Radius, context.Speed * Horizon));
        if (context.Distance <= 1)
        {
            return Steering.Follow();
        }

        if (!context.Due)
        {
            // Continuation: the committed choice stands, nothing is scored again.
            return memory.Phase switch
            {
                1 => Toward(in context, memory.HeadingX, memory.HeadingZ),
                2 => Steering.Wait,
                _ => Steering.Follow(),
            };
        }

        context.Thought(Reconsideration);
        if (context.Free(px, pz, lookahead, Avoid) >= lookahead - 1 && !Closing(in context, px, pz))
        {
            memory.Phase = 0;
            (memory.HeadingX, memory.HeadingZ) = (px, pz);
            return Steering.Follow();
        }

        var (best, bx, bz) = (double.MinValue, 0.0, 0.0);
        foreach (var angle in Angles)
        {
            var (sin, cos) = Math.SinCos(angle * Math.PI / 180);
            double dx = (px * cos) - (pz * sin), dz = (px * sin) + (pz * cos);
            var free = context.Free(dx, dz, lookahead, Avoid);
            if (free < Math.Min(context.Radius / 2.0, lookahead))
            {
                continue;
            }

            var score = (2 * cos) + (2 * free / lookahead) + (0.5 * ((dx * memory.HeadingX) + (dz * memory.HeadingZ)));
            if (Predictive)
            {
                score -= 3 * Contact(in context, dx, dz);
            }

            if (score > best + 1e-9)
            {
                (best, bx, bz) = (score, dx, dz);
            }
        }

        if (best == double.MinValue)
        {
            memory.Phase = 2;
            return Steering.Wait;
        }

        memory.Phase = 1;
        (memory.HeadingX, memory.HeadingZ) = (bx, bz);
        return Toward(in context, bx, bz);
    }

    private static Steering Toward(in LocomotionContext context, double dx, double dz)
    {
        var length = Math.Max(context.Speed * context.Seconds, context.Radius);
        return Steering.To(context.X + (dx * length), context.Z + (dz * length));
    }

    private bool Closing(in LocomotionContext context, double dx, double dz) => Predictive && Contact(in context, dx, dz) > 0.5;

    /// <summary>How soon the heading would touch somebody, from 0 for never within the horizon to 1 for now.</summary>
    private double Contact(in LocomotionContext context, double dx, double dz)
    {
        var worst = 0.0;
        foreach (ref readonly var o in context.Observations)
        {
            if (!o.Hard && (o.Categories & Avoid) == 0)
            {
                continue;
            }

            double rx = o.X - context.X, rz = o.Z - context.Z;
            double vx = o.VelocityX - (dx * context.Speed), vz = o.VelocityZ - (dz * context.Speed);
            double separation = context.Radius + o.Radius, a = (vx * vx) + (vz * vz), b = 2 * ((rx * vx) + (rz * vz));
            var c = (rx * rx) + (rz * rz) - (separation * separation);
            double t;
            if (c <= 0)
            {
                // Already overlapping: only closing further counts.
                t = b < 0 ? 0 : double.MaxValue;
            }
            else
            {
                var root = (b * b) - (4 * a * c);
                t = a > 1e-9 && root >= 0 && b < 0 ? (-b - Math.Sqrt(root)) / (2 * a) : double.MaxValue;
            }

            if (t < Horizon)
            {
                worst = Math.Max(worst, 1 - (t / Horizon));
            }
        }

        return worst;
    }
}

/// <summary>
/// Walks round what blocks the way, keeping one side, and leaves the obstacle when the guidance is free again and
/// nearer than where it began. A walk that returns to its anchor tries the other side once, then reports that it
/// found no local way and waits.
/// </summary>
public sealed class BoundaryLocomotion : Locomotion
{
    private const byte Trace = 1;
    private const byte Lost = 2;
    private const double Turn = 22.5 * Math.PI / 180;

    public BoundaryLocomotion(string name = "boundary")
        : base(name)
    {
    }

    public uint Avoid { get; init; } = SpatialReader.AllCategories;

    /// <summary>How often a lost walk is tried again.</summary>
    public SimulationDuration Retry { get; init; } = SimulationDuration.FromSeconds(2);

    public override int ObservationRadius => 300;

    public override Steering Steer(ref LocomotionContext context)
    {
        ref var memory = ref context.Memory;
        if (context.Distance <= 1)
        {
            return Steering.Follow();
        }

        var (px, pz) = context.Preferred;
        var step = Math.Max(context.Speed * context.Seconds, 4);
        var probe = Math.Min(context.Distance, Math.Max(step, 2 * context.Radius));
        var open = context.Free(px, pz, probe, Avoid) >= probe - 1;

        if (memory.Phase == Lost)
        {
            if (!open && context.Now < memory.NextThought)
            {
                return Steering.Wait;
            }

            memory.Phase = 0;
            memory.Cycles = 0;
        }

        // Making for another point now: the distance at the anchor no longer compares.
        if (memory.Phase == Trace && (memory.AimX != context.TargetX || memory.AimZ != context.TargetZ))
        {
            memory.AnchorDistance += context.Distance - Math.Sqrt(
                ((memory.AimX - context.X) * (memory.AimX - context.X)) + ((memory.AimZ - context.Z) * (memory.AimZ - context.Z)));
            (memory.AimX, memory.AimZ) = (context.TargetX, context.TargetZ);
        }

        var entering = memory.Phase != Trace;
        if (!entering)
        {
            memory.Travel += Math.Sqrt((context.VelocityX * context.VelocityX) + (context.VelocityZ * context.VelocityZ)) * context.Seconds;
            if (open && context.Distance < memory.AnchorDistance - context.Radius)
            {
                memory.Phase = 0;
                return Steering.Follow();
            }

            double ax = context.X - memory.AnchorX, az = context.Z - memory.AnchorZ;
            if (memory.Travel > 8 * context.Radius && (ax * ax) + (az * az) < 4 * context.Radius * context.Radius)
            {
                memory.Cycles++;
                memory.Travel = 0;
                memory.Side = (sbyte)-memory.Side;
                (memory.HeadingX, memory.HeadingZ) = (px, pz);
                if (memory.Cycles >= 2)
                {
                    memory.Phase = Lost;
                    context.Thought(Retry);
                    return Steering.Wait;
                }
            }
        }
        else
        {
            if (open)
            {
                return Steering.Follow();
            }

            context.Thought(Retry);
            memory.Phase = Trace;
            memory.Travel = 0;
            (memory.AnchorX, memory.AnchorZ, memory.AnchorDistance) = (context.X, context.Z, context.Distance);
            (memory.AimX, memory.AimZ) = (context.TargetX, context.TargetZ);
            (memory.HeadingX, memory.HeadingZ) = (px, pz);
            // Somebody coming is always passed on the same hand, so that two walkers meeting choose alike; a
            // standing obstacle is passed where it opens sooner.
            if (Moving(in context, px, pz, probe))
            {
                memory.Side = 1;
            }
            else if (memory.Side == 0)
            {
                memory.Side = (sbyte)(Opening(in context, px, pz, 1, probe) <= Opening(in context, px, pz, -1, probe) ? 1 : -1);
            }
        }

        // On meeting the obstacle turn toward the chosen side; afterwards start turned back toward the obstacle and
        // sweep away from it. The first heading free as far as the obstacle was sensed keeps the walk in touch with it.
        var start = entering ? 0 : -memory.Side * 2;
        for (var i = 0; i < 16; i++)
        {
            var (sin, cos) = Math.SinCos((start + (memory.Side * i)) * Turn);
            double dx = (memory.HeadingX * cos) - (memory.HeadingZ * sin), dz = (memory.HeadingX * sin) + (memory.HeadingZ * cos);
            if (context.Free(dx, dz, probe, Avoid) >= probe - 1)
            {
                (memory.HeadingX, memory.HeadingZ) = (dx, dz);
                return Steering.To(context.X + (dx * step), context.Z + (dz * step));
            }
        }

        return Steering.Wait;
    }

    /// <summary>Whether what lies ahead within the probe is on the move.</summary>
    private static bool Moving(in LocomotionContext context, double px, double pz, double probe)
    {
        foreach (ref readonly var o in context.Observations)
        {
            double rx = o.X - context.X, rz = o.Z - context.Z, reach = probe + context.Radius + o.Radius;
            if ((o.VelocityX != 0 || o.VelocityZ != 0) && (rx * px) + (rz * pz) > 0 && (rx * rx) + (rz * rz) <= reach * reach)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>How many turns to one side until a free heading.</summary>
    private int Opening(in LocomotionContext context, double px, double pz, int side, double probe)
    {
        for (var i = 1; i < 8; i++)
        {
            var (sin, cos) = Math.SinCos(side * i * Turn);
            if (context.Free((px * cos) - (pz * sin), (px * sin) + (pz * cos), probe, Avoid) >= probe - 1)
            {
                return i;
            }
        }

        return 8;
    }
}

/// <summary>
/// An authored escalation: a cheap strategy while it gets somewhere, and a local search once progress has stalled
/// or a step was refused for long enough; the found path is walked while it stays free.
/// </summary>
public sealed class SearchingLocomotion : Locomotion
{
    private const byte Following = 3;
    private readonly Locomotion _cheap;

    public SearchingLocomotion(string name, Locomotion cheap)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(cheap);
        _cheap = cheap;
    }

    /// <summary>How long without meaningful progress before a search.</summary>
    public SimulationDuration Patience { get; init; } = SimulationDuration.FromMilliseconds(500);

    public SimulationDuration Reconsideration { get; init; } = SimulationDuration.FromMilliseconds(500);

    public override int ObservationRadius => Math.Max(400, _cheap.ObservationRadius);

    public override Steering Steer(ref LocomotionContext context)
    {
        ref var memory = ref context.Memory;
        if (memory.Phase == Following)
        {
            if (Mechanisms.ContinuePath(in context, out var steering))
            {
                return steering;
            }

            memory.Phase = 0;
        }

        var stalled = context.Progress.Stalled(context.Now, Patience);
        var waiting = memory.DeferredSince != default;
        if ((waiting || stalled) && (waiting || context.Now >= memory.NextThought))
        {
            context.Thought(Reconsideration);
            var outcome = context.Search();
            if (outcome is LocalSearchOutcome.Complete or LocalSearchOutcome.Partial)
            {
                memory.Phase = Following;
                if (Mechanisms.ContinuePath(in context, out var steering, found: true))
                {
                    return steering;
                }

                memory.Phase = 0;
            }
        }

        return _cheap.Steer(ref context);
    }
}
