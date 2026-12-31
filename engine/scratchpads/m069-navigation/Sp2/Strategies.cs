using Engine.Navigation;
using Engine.Simulation;

namespace M069.Scratchpad.Sp2;

internal enum Steering
{
    Direct,
    Speed,
    Separation,
    Sampling,

    /// <summary>SP3 P: velocity candidates judged by their own time to contact.</summary>
    Predictive,

    /// <summary>SP3 D: reciprocal velocity half planes.</summary>
    Reciprocal,

    /// <summary>SP3 W.</summary>
    Boundary,

    /// <summary>SP3 F.</summary>
    Leader,
}

internal enum Detour
{
    None,
    Geometric,
    Grid,

    /// <summary>SP3 L2+: several acceptable rejoins and a qualified partial way.</summary>
    Search,
}

/// <summary>One authored locomotion policy. Immutable and shared; all mutable state is per actor.</summary>
internal sealed record Policy(string Name, Steering Steering)
{
    public Detour Detour { get; init; }

    /// <summary>Seconds without progress before a detour is searched; 0 searches as soon as the way is obstructed.</summary>
    public double Delay { get; init; }

    /// <summary>A failed search of a hybrid leaves the base steering in charge; otherwise the actor waits.</summary>
    public bool FallBack { get; init; }

    public double Headway { get; init; } = 0.5;

    /// <summary>Speed control adds the leader's accepted velocity along the heading.</summary>
    public bool LeaderAware { get; init; }

    public double SensingGap { get; init; } = 120;

    public double Weight { get; init; } = 0.8;

    public double Side { get; init; }

    public double Continuity { get; init; }

    public bool NoRetreat { get; init; }

    /// <summary>Sampling also looks half a second along others' accepted velocities.</summary>
    public bool Predict { get; init; }

    public double Window { get; init; } = 600;

    public double Cell { get; init; } = 20;

    public int Budget { get; init; } = 1500;

    /// <summary>Seconds a velocity is assumed to last by P and D.</summary>
    public double Horizon { get; init; } = 0.6;

    /// <summary>P as if everybody stood where they are: the control for prediction.</summary>
    public bool Snapshot { get; init; }

    /// <summary>Seconds a passing side is kept by the sampling strategies; 0 reconsiders every update.</summary>
    public double Hold { get; init; }

    /// <summary>D's share of the correction: 0 half for everyone, 1 whole for those not moving, 2 whole for everyone.</summary>
    public int Responsibility { get; init; }

    /// <summary>D: degrees the preferred velocity is turned, the same way for every walker, to break exact symmetry.</summary>
    public double Bias { get; init; }

    /// <summary>D: centimetres added to summed radii, against whole centimetre poses turning a graze into a refusal.</summary>
    public double Margin { get; init; }

    /// <summary>F without a chosen leader: the headings of those ahead are blended.</summary>
    public bool AlignOnly { get; init; }

    /// <summary>Soft avoidance. Independent of the hard collision the engine applies.</summary>
    public bool Soft { get; init; } = true;

    public static readonly Policy A = new("A", Steering.Direct);
    public static readonly Policy B1 = new("B1", Steering.Speed);
    public static readonly Policy B1Short = B1 with { Name = "B1-h0.25", Headway = 0.25 };
    public static readonly Policy B1Lead = B1 with { Name = "B1-lead", LeaderAware = true };
    public static readonly Policy B2 = new("B2", Steering.Separation);
    public static readonly Policy B2Side = B2 with { Name = "B2-side", Side = 0.5 };
    public static readonly Policy B2Continuity = B2 with { Name = "B2-cont", Continuity = 0.5 };
    public static readonly Policy B2NoRetreat = B2 with { Name = "B2-noretreat", NoRetreat = true };
    public static readonly Policy B2All = B2 with { Name = "B2-side-cont-noretreat", Side = 0.5, Continuity = 0.5, NoRetreat = true };
    public static readonly Policy C = new("C", Steering.Sampling) { Headway = 0.25 };
    public static readonly Policy CPredict = C with { Name = "C-predict", Predict = true };
    public static readonly Policy L1 = new("L1", Steering.Direct) { Detour = Detour.Geometric };
    public static readonly Policy L2 = new("L2", Steering.Direct) { Detour = Detour.Grid };
    public static readonly Policy HB1L1 = new("H-B1+L1", Steering.Speed) { Detour = Detour.Geometric, Delay = 0.5, FallBack = true, Headway = 0.25 };
    public static readonly Policy HCL2 = new("H-C+L2", Steering.Sampling) { Detour = Detour.Grid, Delay = 0.5, FallBack = true, Headway = 0.25 };
    public static readonly Policy HAL2 = new("H-A+L2", Steering.Direct) { Detour = Detour.Grid, Delay = 0.5, FallBack = true };

    public static readonly Policy[] Main = [A, B1, B2, B2All, C, L1, L2, HB1L1, HCL2];

    public static readonly Policy[] Variants = [B1Short, B1Lead, B2Side, B2Continuity, B2NoRetreat, CPredict, HAL2];
}

internal sealed class Work
{
    public long Decisions;
    public long Neighbours;
    public long Candidates;
    public long Waits;
    public long Detours;
    public long Completed;
    public long Invalidated;
    public long Searches;
    public long Failures;
    public long Expansions;
    public long Refused;
    public double DetourSeconds;

    // SP3.
    public long Checks;
    public long Constraints;
    public long Infeasible;
    public long Reconsidered;
    public long Expired;
    public long Invalid;
    public long SideFlips;
    public long LeaderChanges;
    public long Maneuvers;
    public long Abandoned;
    public long Cycles;
    public long Partial;
    public long Exhausted;
    public long Enclosed;
    public long Deferred;

    public void Add(Work o)
    {
        Checks += o.Checks;
        Constraints += o.Constraints;
        Infeasible += o.Infeasible;
        Reconsidered += o.Reconsidered;
        Expired += o.Expired;
        Invalid += o.Invalid;
        SideFlips += o.SideFlips;
        LeaderChanges += o.LeaderChanges;
        Maneuvers += o.Maneuvers;
        Abandoned += o.Abandoned;
        Cycles += o.Cycles;
        Partial += o.Partial;
        Exhausted += o.Exhausted;
        Enclosed += o.Enclosed;
        Deferred += o.Deferred;
        Decisions += o.Decisions;
        Neighbours += o.Neighbours;
        Candidates += o.Candidates;
        Waits += o.Waits;
        Detours += o.Detours;
        Completed += o.Completed;
        Invalidated += o.Invalidated;
        Searches += o.Searches;
        Failures += o.Failures;
        Expansions += o.Expansions;
        Refused += o.Refused;
        DetourSeconds += o.DetourSeconds;
    }
}

internal sealed partial class ActorState
{
    public int Index;
    public Policy Policy = Policy.A;
    public readonly Work Work = new();

    // The request and pose the rest was derived for.
    public long Token = -1;
    public long Request = -1;
    public int X;
    public int Z;

    // Of the last accepted step.
    public double HeadX;
    public double HeadZ;
    public double Stuck;

    // Of the last decision, accepted or not.
    public double WantX;
    public double WantZ;
    public double Speed;
    public double Seconds;
    public string Note = "";

    public readonly List<(double X, double Z)> Path = [];
    public int Next;
    public double RetryAt;

    public void Forget()
    {
        Path.Clear();
        (Next, Stuck, RetryAt, HeadX, HeadZ) = (0, 0, 0, 0, 0);
        ForgetManeuvers();
    }
}

/// <summary>Game side selection of a policy per actor, and the strategies themselves.</summary>
internal sealed partial class Locomotion : ILocomotion
{
    private readonly Dictionary<EntityId, ActorState> _states = [];
    private readonly List<Neighbour> _near = new(64);

    /// <summary>Which actor indices another softly ignores; null avoids everyone.</summary>
    public Func<int, int, bool>? Ignores { get; set; }

    public bool Tracing { get; set; }

    public ActorState Assign(EntityId actor, int index, Policy policy)
    {
        if (!_states.TryGetValue(actor, out var state))
        {
            _states.Add(actor, state = new ActorState { Index = index });
        }

        if (!ReferenceEquals(state.Policy, policy))
        {
            // A switch keeps the request and drops what the old policy remembered.
            state.Forget();
            state.Policy = policy;
        }

        return state;
    }

    public ActorState this[EntityId actor] => _states[actor];

    public IEnumerable<ActorState> States => _states.Values;

    public void Published(EntityId actor, long request, int x, int z, bool refused)
    {
        if (!_states.TryGetValue(actor, out var s) || s.Request != request)
        {
            return;
        }

        if (s.Tracing)
        {
            (s.TraceX, s.TraceZ) = (s.NextTraceX, s.NextTraceZ);
        }

        if (refused)
        {
            (s.Vx, s.Vz) = (0, 0);
            s.Work.Refused++;
            s.Stuck += s.Seconds;
            return;
        }

        double dx = x - s.X, dz = z - s.Z;
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        if (length > 0)
        {
            (s.HeadX, s.HeadZ) = (dx / length, dz / length);
        }

        // Only movement that was accepted is remembered as velocity or travel.
        (s.Vx, s.Vz) = s.Seconds > 0 ? (dx / s.Seconds, dz / s.Seconds) : (0, 0);
        if (s.Tracing)
        {
            s.Travelled += length;
        }

        // Progress is measured against the way the actor was headed, a detour's way while it has one.
        s.Stuck = length < 0.2 * s.Speed * s.Seconds ? s.Stuck + s.Seconds : 0;
        (s.X, s.Z) = (x, z);
    }

    public LocomotionDecision Decide(in LocomotionView view)
    {
        if (!_states.TryGetValue(view.Actor, out var s))
        {
            return LocomotionDecision.Follow();
        }

        if (s.Token != view.Token || s.Request != view.Request || s.X != view.X || s.Z != view.Z)
        {
            // A new intent, a transition, a rolled back step: nothing derived earlier still holds.
            s.Forget();
            (s.Token, s.Request, s.X, s.Z) = (view.Token, view.Request, view.X, view.Z);
        }

        s.Seconds = view.Seconds;
        s.Speed = view.Speed;
        s.Work.Decisions++;
        var policy = s.Policy;
        s.Note = "";
        s.LeaderShown = -1;
        NewUpdate(view.Now.Ticks);
        if (Tracing)
        {
            var shown = view.Ahead.Length < 3 ? view.Ahead.Length : 3;
            s.Guide = new int[2 + (2 * shown)];
            (s.Guide[0], s.Guide[1]) = ((int)view.TargetX, (int)view.TargetZ);
            for (var k = 0; k < shown; k++)
            {
                (s.Guide[2 + (2 * k)], s.Guide[3 + (2 * k)]) = ((int)view.Ahead[k].X, (int)view.Ahead[k].Z);
            }
        }
        _near.Clear();
        if (policy.Steering != Steering.Direct || policy.Detour != Detour.None)
        {
            var range = Math.Max(policy.SensingGap, Math.Max(150, view.Speed * policy.Headway));
            if (policy.Detour != Detour.None && (s.Path.Count > 0 || policy.Delay == 0 || s.Stuck >= policy.Delay))
            {
                range = Math.Max(range, policy.Window * 0.71);
            }

            if (policy.Steering is Steering.Predictive or Steering.Reciprocal)
            {
                range = Math.Max(range, (2 * view.Speed * policy.Horizon) + 100);
            }
            else if (policy.Steering == Steering.Leader)
            {
                range = Math.Max(range, 350);
            }

            view.Neighbours(range, _near);
            s.Work.Neighbours += _near.Count;
            for (var i = _near.Count - 1; i >= 0; i--)
            {
                if (!policy.Soft || (Ignores is { } ignores && _states.TryGetValue(_near[i].Actor, out var other) && ignores(s.Index, other.Index)))
                {
                    _near.RemoveAt(i);
                }
            }
        }

        LocomotionDecision decision;
        if (policy.Detour == Detour.None || !Around(in view, s, out decision))
        {
            decision = policy.Steering switch
            {
                Steering.Speed => Slow(in view, s),
                Steering.Separation => Separate(in view, s),
                Steering.Sampling => Sample(in view, s),
                Steering.Predictive => Predict(in view, s),
                Steering.Reciprocal => Reciprocate(in view, s),
                Steering.Boundary => Trace(in view, s),
                Steering.Leader => Accompany(in view, s),
                _ => LocomotionDecision.Follow(),
            };
        }

        double wx = view.PreferredX, wz = view.PreferredZ;
        if (decision.Steers)
        {
            double dx = decision.X - view.X, dz = decision.Z - view.Z;
            var length = Math.Sqrt((dx * dx) + (dz * dz));
            (wx, wz) = length > 1e-6 ? (dx / length, dz / length) : (0, 0);
        }

        (s.WantX, s.WantZ) = (wx * decision.Scale * view.Speed, wz * decision.Scale * view.Speed);
        if (decision.Scale <= 0)
        {
            s.Work.Waits++;
        }

        return decision;
    }

    /// <summary>Centre distance free along a unit ray before touching anyone ahead.</summary>
    private double Forward(in LocomotionView view, double qx, double qz, double limit, bool predict = false)
    {
        var free = limit;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            var combined = view.Radius + n.Radius;
            for (var k = 0; k < (predict ? 2 : 1); k++)
            {
                double dx = n.X + (k * 0.5 * n.Vx) - view.X, dz = n.Z + (k * 0.5 * n.Vz) - view.Z;
                var along = (dx * qx) + (dz * qz);
                var lateral = Math.Max(0, (dx * dx) + (dz * dz) - (along * along));

                // Bodies behind or beside are not in the way of going forward.
                if (along <= 1e-9 || lateral >= (combined * combined) - 1e-6)
                {
                    continue;
                }

                free = Math.Min(free, Math.Max(0, along - Math.Sqrt((combined * combined) - lateral)));
            }
        }

        return free;
    }

    /// <summary>B1: the guidance heading, slowed to the free room ahead.</summary>
    private LocomotionDecision Slow(in LocomotionView view, ActorState s)
    {
        var preferred = view.Speed;
        var speed = preferred;
        var limit = Math.Max(preferred * s.Policy.Headway, 1);
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double dx = n.X - view.X, dz = n.Z - view.Z;
            var along = (dx * view.PreferredX) + (dz * view.PreferredZ);
            var lateral = Math.Max(0, (dx * dx) + (dz * dz) - (along * along));
            var combined = view.Radius + n.Radius;
            if (along <= 1e-9 || lateral >= (combined * combined) - 1e-6)
            {
                continue;
            }

            var gap = Math.Max(0, along - Math.Sqrt((combined * combined) - lateral));
            if (gap >= Math.Min(limit, view.Distance))
            {
                continue;
            }

            var allowed = gap / s.Policy.Headway;
            if (s.Policy.LeaderAware)
            {
                allowed += Math.Max(0, (n.Vx * view.PreferredX) + (n.Vz * view.PreferredZ));
            }

            speed = Math.Min(speed, allowed);
        }

        // Below a centimetre a step, wait rather than creep on rounding.
        var scale = speed * view.Seconds < 1 ? 0 : speed / preferred;
        s.Note = scale < 1 ? "slowed" : "";
        return LocomotionDecision.Follow(scale);
    }

    /// <summary>B2: guidance plus weighted outward vectors, at a speed the gap ahead allows.</summary>
    private LocomotionDecision Separate(in LocomotionView view, ActorState s)
    {
        var p = s.Policy;
        double gx = view.PreferredX, gz = view.PreferredZ;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double ox = view.X - n.X, oz = view.Z - n.Z;
            var distance = Math.Sqrt((ox * ox) + (oz * oz));
            var gap = distance - view.Radius - n.Radius;
            if (gap >= p.SensingGap)
            {
                continue;
            }

            // Coincident centres part along an axis chosen by identity.
            (ox, oz) = distance > 1e-6 ? (ox / distance, oz / distance) : (view.Actor.Index < n.Actor.Index ? -1 : 1, 0);
            var weight = p.Weight * Math.Clamp(1 - (gap / p.SensingGap), 0, 1);
            gx += weight * (ox - (p.Side * oz));
            gz += weight * (oz + (p.Side * ox));
        }

        gx += p.Continuity * s.HeadX;
        gz += p.Continuity * s.HeadZ;
        if (p.NoRetreat)
        {
            var back = Math.Min(0, (gx * view.PreferredX) + (gz * view.PreferredZ));
            gx -= back * view.PreferredX;
            gz -= back * view.PreferredZ;
        }

        var length = Math.Sqrt((gx * gx) + (gz * gz));
        if (length < 1e-6)
        {
            s.Note = "no direction";
            return LocomotionDecision.Wait;
        }

        (gx, gz) = (gx / length, gz / length);
        var free = Forward(in view, gx, gz, view.Speed * p.Headway);
        var scale = free / p.Headway * view.Seconds < 1 ? 0 : Math.Min(1, free / (view.Speed * p.Headway));
        if ((gx * view.PreferredX) + (gz * view.PreferredZ) > 0.9999)
        {
            return LocomotionDecision.Follow(scale);
        }

        var reach = Math.Max(view.Distance, view.Speed * view.Seconds);
        s.Note = "deflected";
        return LocomotionDecision.Toward(view.X + (gx * reach), view.Z + (gz * reach), scale);
    }

    private static readonly double[] Angles = [0, 15, -15, 30, -30, 60, -60, 90, -90];

    /// <summary>C: a few headings around the preferred one, scored by progress and room.</summary>
    private LocomotionDecision Sample(in LocomotionView view, ActorState s)
    {
        var p = s.Policy;
        var step = view.Speed * view.Seconds;
        var look = Math.Max(100, view.Speed * 0.5);
        var best = double.MinValue;
        double bx = 0, bz = 0, scale = 0, chosen = 0;
        int blocked = 0, walled = 0;
        var held = Held(in view, s);
        foreach (var degrees in Angles)
        {
            if (held != 0 && degrees * held < 0)
            {
                continue;
            }

            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            double qx = (view.PreferredX * cos) - (view.PreferredZ * sin), qz = (view.PreferredX * sin) + (view.PreferredZ * cos);
            s.Work.Candidates++;
            var free = Forward(in view, qx, qz, look, p.Predict);
            var speed = Math.Min(view.Speed, free / p.Headway);
            if (speed * view.Seconds < 1)
            {
                blocked++;
                continue;
            }

            var walk = Math.Min(Math.Min(speed * view.Seconds, step), view.Distance);
            if (!view.Clear(view.X, view.Z, view.X + (qx * walk), view.Z + (qz * walk)))
            {
                walled++;
                continue;
            }

            var score = (cos * (speed / view.Speed)) + (0.5 * Math.Min(free, look) / look) + (0.1 * ((qx * s.HeadX) + (qz * s.HeadZ)));
            if (score > best + 1e-9)
            {
                (best, bx, bz, scale, chosen) = (score, qx, qz, speed / view.Speed, degrees);
            }

            // The cheap case: the preferred heading, free all the way.
            if (degrees == 0 && free >= Math.Min(look, view.Distance) - 1e-9)
            {
                break;
            }
        }

        if (best == double.MinValue && held != 0)
        {
            // Nothing left on the held side: the intention is given up now, not at its expiry.
            Release(s);
            return Sample(in view, s);
        }

        if (best != double.MinValue)
        {
            Keep(in view, s, Math.Sign(chosen), held);
        }

        if (best == double.MinValue)
        {
            s.Note = Tracing ? $"none of {Angles.Length}: {blocked} blocked, {walled} walled" : "";
            return LocomotionDecision.Wait;
        }

        if (chosen == 0)
        {
            return LocomotionDecision.Follow(scale);
        }

        s.Note = Tracing ? $"turn {chosen}: {blocked} blocked, {walled} walled" : "";
        var reach = Math.Max(view.Distance, step);
        return LocomotionDecision.Toward(view.X + (bx * reach), view.Z + (bz * reach), scale);
    }
}
