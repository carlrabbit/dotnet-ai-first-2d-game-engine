using Engine.Navigation;
using Engine.Simulation;
using M069.Scratchpad.Sp3;

namespace M069.Scratchpad.Sp2;

/// <summary>SP3 per actor memory: bounded, and dropped with the rest on any new token, request or unexpected pose.</summary>
internal sealed partial class ActorState
{
    // Accepted velocity of the last published step.
    public double Vx;
    public double Vz;

    // I: the held passing side.
    public int Side;
    public double HeldUntil;
    public double HeldX;
    public double HeldZ;
    public int LastSide;

    // W.
    public bool Tracing;
    public int Turn;
    public int NextTurn;
    public double TraceX;
    public double TraceZ;

    // The heading a decision chose; it becomes the trace heading only once that step is published.
    public double NextTraceX;
    public double NextTraceZ;
    public double EntryX;
    public double EntryZ;
    public double EntryRemaining;
    public double EntrySeconds;
    public double Travelled;
    public double RestUntil;
    public EntityId Anchor;
    public bool Anchored;
    public double AnchorX;
    public double AnchorZ;

    // F.
    public EntityId Leader;
    public bool Leading;
    public double LeaderStopped;
    public EntityId Banned;
    public double BannedUntil;
    public int LeaderShown = -1;

    /// <summary>The structural target and the first look ahead, for the trace.</summary>
    public int[] Guide = [];

    // L2+: ends of partial ways already tried.
    public readonly (double X, double Z)[] Tried = new (double, double)[8];
    public int Tries;

    public string Intent => Tracing ? $"trace {(Turn > 0 ? "left" : "right")}" : Side != 0 ? $"side {Side}" : Leading ? "following" : "";

    private void ForgetManeuvers()
    {
        (Vx, Vz, Side, LastSide, Tracing, NextTurn, Travelled, RestUntil) = (0, 0, 0, 0, false, 0, 0, 0);
        (Leading, LeaderStopped, BannedUntil, Tries) = (false, 0, 0, 0);
    }
}

internal sealed partial class Locomotion
{
    private const double Penalty = 2;
    private const double Continuity = 0.2;

    private readonly List<Plane> _lines = new(16);
    private readonly List<Plane> _spare = new(16);
    private readonly List<(double Distance, int Index)> _closest = new(64);

    private static int Index(in LocomotionView view) => view.Actor.Index;

    /// <summary>The side a held intention restricts candidates to, or 0.</summary>
    private static int Held(in LocomotionView view, ActorState s)
    {
        if (s.Side == 0)
        {
            return 0;
        }

        if (view.Now.Ticks / 1e6 >= s.HeldUntil - 1e-9)
        {
            s.Work.Expired++;
            s.Side = 0;
        }
        else if (Math.Abs(view.TargetX - s.HeldX) > 1 || Math.Abs(view.TargetZ - s.HeldZ) > 1 || s.Stuck >= 0.5)
        {
            // Another waypoint, or no progress on this side.
            Release(s);
        }

        return s.Side;
    }

    private static void Release(ActorState s)
    {
        s.Work.Invalid++;
        s.Side = 0;
        s.Stuck = 0;
    }

    /// <summary>Records the side chosen and, when it was free to choose and the policy holds, starts holding it.</summary>
    private static void Keep(in LocomotionView view, ActorState s, int side, int held)
    {
        if (held == 0)
        {
            s.Work.Reconsidered++;
        }

        if (side != 0)
        {
            if (s.LastSide == -side)
            {
                s.Work.SideFlips++;
            }

            s.LastSide = side;
            if (s.Policy.Hold > 0 && held == 0)
            {
                (s.Side, s.HeldUntil) = (side, (view.Now.Ticks / 1e6) + s.Policy.Hold);
                (s.HeldX, s.HeldZ) = (view.TargetX, view.TargetZ);
            }
        }
    }

    private static LocomotionDecision Head(in LocomotionView view, double qx, double qz, double speed)
    {
        var scale = Math.Min(1, speed / view.Speed);
        if (speed * view.Seconds < 1)
        {
            return LocomotionDecision.Wait;
        }

        if ((qx * view.PreferredX) + (qz * view.PreferredZ) > 0.99999)
        {
            return LocomotionDecision.Follow(scale);
        }

        var reach = Math.Max(view.Distance, view.Speed * view.Seconds);
        return LocomotionDecision.Toward(view.X + (qx * reach), view.Z + (qz * reach), scale);
    }

    /// <summary>Seconds to the first contact of a velocity with anybody kept moving as accepted.</summary>
    private double Contact(in LocomotionView view, ActorState s, double vx, double vz)
    {
        var first = double.PositiveInfinity;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            var (ox, oz) = s.Policy.Snapshot ? (0, 0) : (n.Vx, n.Vz);
            s.Work.Checks++;
            first = Math.Min(first, Motion.TimeToContact(n.X - view.X, n.Z - view.Z, vx - ox, vz - oz, view.Radius + n.Radius));
        }

        return first;
    }

    private static readonly double[] Fractions = [1, 0.5];

    /// <summary>P: the cheapest of a few velocities by deviation, continuity and its own time to contact.</summary>
    private LocomotionDecision Predict(in LocomotionView view, ActorState s)
    {
        var held = Held(in view, s);
        var speed = view.Speed;
        var horizon = s.Policy.Horizon;
        double wantX = view.PreferredX * speed, wantZ = view.PreferredZ * speed;
        var best = double.MaxValue;
        double bx = 0, bz = 0, contact = double.PositiveInfinity;
        var side = 0;

        // Every heading at full and half speed, then carrying on as accepted, then standing.
        for (var k = 0; k <= (Angles.Length * Fractions.Length) + 1; k++)
        {
            double vx, vz;
            var turned = 0;
            if (k < Angles.Length * Fractions.Length)
            {
                var degrees = Angles[k / Fractions.Length];
                var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
                var pace = speed * Fractions[k % Fractions.Length];
                vx = ((view.PreferredX * cos) - (view.PreferredZ * sin)) * pace;
                vz = ((view.PreferredX * sin) + (view.PreferredZ * cos)) * pace;
                turned = Math.Sign(degrees);
            }
            else if (k == Angles.Length * Fractions.Length)
            {
                (vx, vz) = (s.Vx, s.Vz);
                if ((vx * vx) + (vz * vz) < 1 || (vx * vx) + (vz * vz) > speed * speed * 1.02)
                {
                    continue;
                }

                var cross = (view.PreferredX * vz) - (view.PreferredZ * vx);
                turned = Math.Abs(cross) < 0.05 * speed ? 0 : Math.Sign(cross);
            }
            else
            {
                (vx, vz) = (0, 0);
            }

            if (held != 0 && turned == -held)
            {
                continue;
            }

            s.Work.Candidates++;
            var moving = (vx * vx) + (vz * vz) > 0;
            var time = Contact(in view, s, vx, vz);

            // A step that meets somebody within itself would be refused whole.
            if (moving && time < view.Seconds)
            {
                continue;
            }

            if (moving)
            {
                var pace = Math.Sqrt((vx * vx) + (vz * vz));
                var walk = Math.Min(pace * view.Seconds, view.Distance);
                if (!view.Clear(view.X, view.Z, view.X + (vx / pace * walk), view.Z + (vz / pace * walk)))
                {
                    continue;
                }
            }

            var cost = (Math.Sqrt(Square(vx - wantX, vz - wantZ)) / speed) +
                       (Continuity * Math.Sqrt(Square(vx - s.Vx, vz - s.Vz)) / speed) +
                       (time < horizon ? Penalty * (1 - (time / horizon)) : 0);
            if (cost < best - 1e-9)
            {
                (best, bx, bz, side, contact) = (cost, vx, vz, turned, time);
            }

            // The cheap case: straight on at full speed with nothing within the horizon.
            if (k == 0 && time >= horizon && cost < double.MaxValue)
            {
                break;
            }
        }

        var length = Math.Sqrt((bx * bx) + (bz * bz));
        if (length <= 0 && held != 0)
        {
            Release(s);
            return Predict(in view, s);
        }

        Keep(in view, s, side, held);
        if (length <= 0)
        {
            s.Note = "stands";
            return LocomotionDecision.Wait;
        }

        if (Tracing && (side != 0 || contact < horizon))
        {
            s.Note = contact < horizon ? $"contact in {contact:0.00}s side {side}" : $"side {side}";
        }

        return Head(in view, bx / length, bz / length, length);
    }

    /// <summary>D: half planes of the nearest peers, the closest velocity inside them.</summary>
    private LocomotionDecision Reciprocate(in LocomotionView view, ActorState s)
    {
        _closest.Clear();
        for (var i = 0; i < _near.Count; i++)
        {
            _closest.Add((Square(_near[i].X - view.X, _near[i].Z - view.Z), i));
        }

        _closest.Sort();
        _lines.Clear();
        var speed = view.Speed;
        foreach (var (_, i) in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_closest)[..Math.Min(10, _closest.Count)])
        {
            var n = _near[i];
            var still = !n.Participates || (n.Vx == 0 && n.Vz == 0);
            var share = s.Policy.Responsibility == 2 || (s.Policy.Responsibility == 1 && still) ? 1 : 0.5;
            _lines.Add(Motion.Reciprocal(
                n.X - view.X, n.Z - view.Z, s.Vx, s.Vz, n.Vx, n.Vz, view.Radius + n.Radius + s.Policy.Margin, s.Policy.Horizon, view.Seconds, share,
                view.Actor.Index < n.Actor.Index ? -1 : 1));
        }

        s.Work.Constraints += _lines.Count;
        var want = Math.Min(speed, view.Distance / view.Seconds);
        // The tie break applies only when something stands against the straight velocity; otherwise D walks straight
        // at its goal and arrives.
        var straight = true;
        foreach (ref readonly var line in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_lines))
        {
            straight &= line.Excess(view.PreferredX * want, view.PreferredZ * want) <= 1e-9;
        }

        // Nothing against it is plain following: movement's own structural check applies, not one made here.
        if (straight)
        {
            Keep(in view, s, 0, 0);
            return LocomotionDecision.Follow();
        }

        var (hx, hz) = Turned(view.PreferredX, view.PreferredZ, s.Policy.Bias);
        if (!Motion.Solve(_lines, speed, hx * want, hz * want, out var vx, out var vz, _spare))
        {
            s.Work.Infeasible++;
            s.Note = "constraints infeasible, least excess";
        }

        var length = Math.Sqrt((vx * vx) + (vz * vz));
        if (length * view.Seconds < 1)
        {
            s.Note = s.Note == "" ? "stands" : s.Note;
            return LocomotionDecision.Wait;
        }

        // Walls are no half planes here: a velocity that structure refuses is given up.
        var walk = Math.Min(length * view.Seconds, view.Distance);
        if (!view.Clear(view.X, view.Z, view.X + (vx / length * walk), view.Z + (vz / length * walk)))
        {
            s.Note = "walled";
            return LocomotionDecision.Wait;
        }

        var cross = ((view.PreferredX * vz) - (view.PreferredZ * vx)) / length;
        Keep(in view, s, Math.Abs(cross) < 0.1 ? 0 : Math.Sign(cross), 0);
        return Head(in view, vx / length, vz / length, length);
    }

    /// <summary>A straight probe clear of structure and of everybody by a margin, unless it only leaves them.</summary>
    private bool Open(in LocomotionView view, double qx, double qz, double length, double margin)
    {
        double bx = view.X + (qx * length), bz = view.Z + (qz * length);
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            var gap = view.Gap(in n, view.X, view.Z, bx, bz);
            if (gap < margin && gap < view.Gap(in n, view.X, view.Z, view.X, view.Z) - 0.5)
            {
                return false;
            }
        }

        return view.Clear(view.X, view.Z, bx, bz);
    }

    private static (double X, double Z) Turned(double x, double z, double degrees)
    {
        var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
        return ((x * cos) - (z * sin), (x * sin) + (z * cos));
    }

    /// <summary>Steps of 15 degrees from the preferred heading to an open one with the obstacle on the given side.</summary>
    private int Opening(in LocomotionView view, double px, double pz, int turn, double probe, out double x, out double z)
    {
        for (var k = 1; k < 24; k++)
        {
            (x, z) = Turned(px, pz, -turn * 15 * k);
            if (Open(in view, x, z, probe, 2))
            {
                return k;
            }
        }

        (x, z) = (0, 0);
        return int.MaxValue;
    }

    /// <summary>W: direct until blocked, then along the obstacle on a kept side until clearly past it.</summary>
    private LocomotionDecision Trace(in LocomotionView view, ActorState s)
    {
        var (gx, gz, remaining, px, pz, _) = Onward(in view);
        var now = view.Now.Ticks / 1e6;
        var probe = Math.Max(40, view.Speed * view.Seconds * 1.5);
        if (s.Tracing)
        {
            var moved = false;
            if (s.Anchored)
            {
                var found = false;
                foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
                {
                    if (n.Actor == s.Anchor)
                    {
                        found = true;
                        moved = Square(n.X - s.AnchorX, n.Z - s.AnchorZ) > 2500;
                    }
                }

                // Out of sensing is only a change if the trace has not itself walked away from it.
                moved |= !found && Square(view.X - s.AnchorX, view.Z - s.AnchorZ) < 10000;
            }

            var back = s.Travelled > 200 && Square(view.X - s.EntryX, view.Z - s.EntryZ) < 2500;
            if (remaining < s.EntryRemaining - 30 && Open(in view, px, pz, Math.Min(remaining, 120), -0.5))
            {
                s.Tracing = false;
                s.Work.Completed++;
                return LocomotionDecision.Follow();
            }

            if (moved || back || s.Travelled > 2000 || now - s.EntrySeconds > 12)
            {
                s.Tracing = false;
                s.Work.Abandoned++;
                s.Work.Cycles += back ? 1 : 0;
                s.NextTurn = moved ? 0 : -s.Turn;
                s.RestUntil = moved ? now : now + 0.3;
                s.Note = back ? "trace cycled" : moved ? "anchor moved" : "trace expired";
            }
        }

        if (!s.Tracing)
        {
            if (now < s.RestUntil || Open(in view, px, pz, Math.Min(remaining, 80), -0.5))
            {
                return LocomotionDecision.Follow();
            }

            var left = Opening(in view, px, pz, 1, probe, out var lx, out var lz);
            var right = Opening(in view, px, pz, -1, probe, out var rx, out var rz);
            if (left == int.MaxValue && right == int.MaxValue)
            {
                s.Note = "boxed in";
                return LocomotionDecision.Wait;
            }

            s.Turn = s.NextTurn != 0 ? s.NextTurn : left <= right ? 1 : -1;
            (s.TraceX, s.TraceZ) = s.Turn == 1 ? (lx, lz) : (rx, rz);
            (s.NextTraceX, s.NextTraceZ) = (s.TraceX, s.TraceZ);
            (s.Tracing, s.Travelled, s.EntrySeconds, s.EntryRemaining) = (true, 0, now, remaining);
            (s.EntryX, s.EntryZ) = (view.X, view.Z);
            s.Anchored = false;
            var first = double.MaxValue;
            foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
            {
                double dx = n.X - view.X, dz = n.Z - view.Z;
                var along = (dx * px) + (dz * pz);
                if (along > 0 && along < first && Math.Abs((dx * pz) - (dz * px)) < view.Radius + n.Radius)
                {
                    (first, s.Anchor, s.AnchorX, s.AnchorZ, s.Anchored) = (along, n.Actor, n.X, n.Z, true);
                }
            }

            s.Work.Maneuvers++;
        }
        else
        {
            // Keep the obstacle at hand: look from towards it round to the first open heading.
            var (sx, sz) = Turned(s.TraceX, s.TraceZ, s.Turn * 90);
            var found = false;
            for (var k = 0; k < 24 && !found; k++)
            {
                var (x, z) = Turned(sx, sz, -s.Turn * 15 * k);
                s.Work.Candidates++;
                if (Open(in view, x, z, probe, 2))
                {
                    (s.NextTraceX, s.NextTraceZ, found) = (x, z, true);
                }
            }

            if (!found)
            {
                s.Note = "boxed in";
                return LocomotionDecision.Wait;
            }
        }

        s.Note = "tracing";
        var reach = Math.Max(probe, view.Speed * view.Seconds);
        return LocomotionDecision.Toward(view.X + (s.NextTraceX * reach), view.Z + (s.NextTraceZ * reach));
    }

    /// <summary>F: a compatible actor strictly ahead is trailed for a while, at a speed the room allows.</summary>
    private LocomotionDecision Accompany(in LocomotionView view, ActorState s)
    {
        double px = view.PreferredX, pz = view.PreferredZ;
        var now = view.Now.Ticks / 1e6;
        var best = double.MinValue;
        var kept = false;
        Neighbour leader = default, chosen = default;
        double ax = 0, az = 0;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double dx = n.X - view.X, dz = n.Z - view.Z;
            var ahead = (dx * px) + (dz * pz);
            var lateral = Math.Abs((dx * pz) - (dz * px));
            var pace = Math.Sqrt(Square(n.Vx, n.Vz));
            var heading = pace > 0 ? ((n.Vx * px) + (n.Vz * pz)) / pace : 0;
            var current = s.Leading && n.Actor == s.Leader;
            if (current)
            {
                s.LeaderStopped = pace < 20 ? s.LeaderStopped + view.Seconds : 0;
                if (s.LeaderStopped <= 0.5 && (pace < 20 || heading > 0.5) && ahead > 0 && ahead < 400 && lateral < 150)
                {
                    (kept, leader) = (true, n);
                }
            }

            if (ahead <= 0 || ahead > 300 || lateral > 120 || pace < 20 || heading <= 0.7 || !n.Participates ||
                (n.Actor == s.Banned && now < s.BannedUntil) || !view.Clear(view.X, view.Z, n.X, n.Z))
            {
                continue;
            }

            (ax, az) = (ax + (n.Vx / pace), az + (n.Vz / pace));
            var score = heading - (0.002 * ahead) - (0.004 * lateral);
            if (score > best)
            {
                (best, chosen) = (score, n);
            }
        }

        if (s.Policy.AlignOnly)
        {
            var sum = Math.Sqrt(Square(ax, az));
            if (sum <= 0)
            {
                return LocomotionDecision.Follow();
            }

            var (mx, mz) = Unit(px + (ax / sum), pz + (az / sum));
            return Advance(in view, s, mx, mz);
        }

        // Persistent lack of progress breaks the attachment, and with it any ring of followers.
        if (kept && s.Stuck >= 1)
        {
            (s.Banned, s.BannedUntil, kept, s.Stuck) = (leader.Actor, now + 2, false, 0);
            s.Leading = false;
        }

        if (!kept)
        {
            var had = s.Leading;
            s.Leading = best > double.MinValue && chosen.Actor != s.Banned;
            if (s.Leading)
            {
                (leader, s.Leader, s.LeaderStopped) = (chosen, chosen.Actor, 0);
            }

            s.Work.LeaderChanges += s.Leading || had ? 1 : 0;
        }

        if (!s.Leading)
        {
            return LocomotionDecision.Follow();
        }

        s.LeaderShown = Shown(leader.Actor);
        var (vx, vz) = leader.Vx != 0 || leader.Vz != 0 ? Unit(leader.Vx, leader.Vz) : (px, pz);
        var trail = view.Radius + leader.Radius + 30;
        double tx = leader.X - (vx * trail) - view.X, tz = leader.Z - (vz * trail) - view.Z;
        var (qx, qz) = (tx * px) + (tz * pz) > 0 ? Unit((px * 0.5) + (Unit(tx, tz).X * 0.5), (pz * 0.5) + (Unit(tx, tz).Z * 0.5)) : Unit(px + vx, pz + vz);
        s.Note = "following";
        return Advance(in view, s, qx, qz);
    }

    /// <summary>A heading at the speed the gap ahead allows, plus what the one ahead is making.</summary>
    private LocomotionDecision Advance(in LocomotionView view, ActorState s, double qx, double qz)
    {
        const double headway = 0.25;
        var speed = view.Speed;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double dx = n.X - view.X, dz = n.Z - view.Z;
            var along = (dx * qx) + (dz * qz);
            var lateral = Math.Max(0, Square(dx, dz) - (along * along));
            var combined = view.Radius + n.Radius;
            s.Work.Checks++;
            if (along <= 1e-9 || lateral >= (combined * combined) - 1e-6)
            {
                continue;
            }

            var gap = Math.Max(0, along - Math.Sqrt((combined * combined) - lateral));
            speed = Math.Min(speed, (gap / headway) + Math.Max(0, (n.Vx * qx) + (n.Vz * qz)));
        }

        var walk = Math.Min(speed * view.Seconds, view.Distance);
        if (!view.Clear(view.X, view.Z, view.X + (qx * walk), view.Z + (qz * walk)))
        {
            (qx, qz) = (view.PreferredX, view.PreferredZ);
        }

        return Head(in view, qx, qz, speed);
    }

    private static (double X, double Z) Unit(double x, double z)
    {
        var length = Math.Sqrt((x * x) + (z * z));
        return length > 1e-9 ? (x / length, z / length) : (0, 0);
    }

    private int Shown(EntityId actor) => _states.TryGetValue(actor, out var state) ? state.Index : -1;
}
