namespace M069.Scratchpad;

/// <summary>
/// DETACHED movement tick over a shared snapshot: guidance and locomotion propose, structure cuts to a prefix,
/// one of several resolvers selects a consistent batch, then everything is published at once.
/// </summary>
internal sealed class Sim
{
    public const int MaxSegments = 6;
    private const double Eps = 1e-6;

    private readonly CellIndex _near = new(200);
    private readonly CellIndex _swept = new(200);
    private Segment[] _segments = [];
    private int[] _counts = [];
    private bool[] _cut = [];
    private double[] _exactX = [];
    private double[] _exactZ = [];
    private int[] _stamp = [];
    private int[] _next = [];
    private int[] _adjacency = [];
    private int[] _clips = [];
    private (int A, int B, int NextA, int NextB, bool Queued)[] _pairs = new (int, int, int, int, bool)[64];
    private int[] _queue = new int[64];
    private int _pairCount;
    private int _head;
    private int _tail;

    public Sim(IReadOnlyList<Agent> agents, IStructure structure, ResolverKind resolver)
    {
        Agents = agents.ToArray();
        Structure = structure;
        Resolver = resolver;
        var n = Agents.Length;
        _segments = new Segment[n * MaxSegments];
        _counts = new int[n];
        _cut = new bool[n];
        _exactX = new double[n];
        _exactZ = new double[n];
        _stamp = new int[n];
        _next = new int[n];
        _adjacency = new int[n];
        _clips = new int[n];
    }

    public Agent[] Agents { get; }

    public IStructure Structure { get; set; }

    public ResolverKind Resolver { get; }

    public Counters Counters { get; } = new();

    public double Time { get; private set; }

    public ReadOnlySpan<Segment> Trajectory(int agent) => _segments.AsSpan(agent * MaxSegments, _counts[agent]);

    public (long Pairs, long Queue, long Links, long Cells, long Segments) Capacities =>
        (_pairs.Length, _queue.Length, _near.LinkCapacity + _swept.LinkCapacity, _near.CellCapacity + _swept.CellCapacity, _segments.Length);

    public void Step(double dt)
    {
        _near.Clear();
        for (var i = 0; i < Agents.Length; i++)
        {
            var a = Agents[i];
            _near.Add(i, a.X, a.Z, a.X, a.Z);
        }

        for (var i = 0; i < Agents.Length; i++)
        {
            Propose(i, dt);
        }

        if (Resolver == ResolverKind.Conservative)
        {
            ResolveConservative(dt);
        }
        else
        {
            ResolveAligned(dt);
        }

        Commit(dt);
        Time += dt;
        Counters.Ticks++;
    }

    private void Stationary(int i, double dt)
    {
        var a = Agents[i];
        _segments[i * MaxSegments] = new Segment { T0 = 0, T1 = dt, X0 = a.X, Z0 = a.Z, X1 = a.X, Z1 = a.Z };
        _counts[i] = 1;
    }

    private bool Moves(int i)
    {
        var a = Agents[i];
        foreach (ref readonly var s in Trajectory(i))
        {
            if (s.X1 != a.X || s.Z1 != a.Z || s.X0 != a.X || s.Z0 != a.Z)
            {
                return true;
            }
        }

        return false;
    }

    private void Propose(int i, double dt)
    {
        var a = Agents[i];
        _cut[i] = false;
        _clips[i] = 0;
        _exactX[i] = a.X;
        _exactZ[i] = a.Z;
        _next[i] = a.Next;
        if (!a.Intends || Time + 1e-9 < a.StartDelay)
        {
            Stationary(i, dt);
            return;
        }

        Counters.Proposals++;
        double x = a.X + a.Fx, z = a.Z + a.Fz;
        var next = a.Next;
        var speed = a.Speed;
        Span<(double X, double Z)> points = stackalloc (double, double)[MaxSegments + 1];
        var count = 1;
        points[0] = (a.X, a.Z);
        if (a.Strategy == Strategy.Direct)
        {
            var left = speed * dt;
            while (next < a.Path.Length && left > 1e-9 && count < MaxSegments)
            {
                var (tx, tz) = a.Path[next];
                double dx = tx - x, dz = tz - z, d = Math.Sqrt((dx * dx) + (dz * dz));
                if (d <= left + 1e-9)
                {
                    (x, z) = (tx, tz);
                    left -= d;
                    next++;
                }
                else
                {
                    x += dx / d * left;
                    z += dz / d * left;
                    left = 0;
                }

                points[count++] = (x, z);
            }
        }
        else
        {
            var (tx, tz) = Waypoint(a, ref next);
            a.Next = next;
            double dx = tx - x, dz = tz - z, d = Math.Sqrt((dx * dx) + (dz * dz));
            var (ux, uz) = d > 1e-9 ? (dx / d, dz / d) : (0, 0);
            (ux, uz, speed) = React(i, a, ux, uz);
            // Never run past the final goal.
            var length = next == a.Path.Length - 1 ? Math.Min(speed * dt, d) : speed * dt;
            var toward = d > 1e-9 && ((ux * dx) + (uz * dz)) / d > 0.999;
            if (next == a.Path.Length - 1 && d <= length + 1e-9 && d <= speed * dt + 1e-9 && toward)
            {
                (x, z) = (tx, tz);
                next++;
            }
            else if (d <= 1e-9)
            {
                next++;
            }
            else
            {
                x += ux * length;
                z += uz * length;
            }

            points[count++] = (x, z);
        }

        _exactX[i] = x;
        _exactZ[i] = z;
        _next[i] = next;
        var arrived = next >= a.Path.Length;
        points[count - 1] = arrived ? a.Path[^1] : (Math.Round(x), Math.Round(z));
        Lay(i, points[..count], dt, speed);
    }

    /// <summary>The waypoint ahead; passed ones are those already close or behind a clear later one.</summary>
    private (double X, double Z) Waypoint(Agent a, ref int next)
    {
        while (next < a.Path.Length - 1)
        {
            var (tx, tz) = a.Path[next];
            var close = ((tx - a.X) * (tx - a.X)) + ((tz - a.Z) * (tz - a.Z)) < 40 * 40;
            var (nx, nz) = a.Path[next + 1];
            if (!close || !Structure.Clear(a.X, a.Z, nx, nz))
            {
                break;
            }

            next++;
        }

        return a.Path[Math.Min(next, a.Path.Length - 1)];
    }

    /// <summary>B: distance weighted separation on the preferred direction, speed bounded by forward gap.</summary>
    private (double X, double Z, double Speed) React(int i, Agent a, double gx, double gz)
    {
        var s = a.Steering;
        var reach = Math.Max(s.SensingGap, a.Speed * s.Headway) + a.Radius + 100;
        double sx = 0, sz = 0;
        var ahead = false;
        for (var cz = _near.Cell(a.Z - reach); cz <= _near.Cell(a.Z + reach); cz++)
        {
            for (var cx = _near.Cell(a.X - reach); cx <= _near.Cell(a.X + reach); cx++)
            {
                for (var link = _near.Head(cx, cz); link >= 0; link = _near.Link(link).Next)
                {
                    var j = _near.Link(link).Item;
                    var o = Agents[j];
                    if (j == i || o.Context != a.Context)
                    {
                        continue;
                    }

                    Counters.Neighbors++;
                    double dx = a.X - o.X, dz = a.Z - o.Z, d = Math.Sqrt((dx * dx) + (dz * dz));
                    var combined = a.Radius + o.Radius;
                    var weight = Math.Max(0, 1 - (Math.Max(0, d - combined) / s.SensingGap));
                    if (weight <= 0)
                    {
                        continue;
                    }

                    // Coincident bodies separate along an axis chosen by identifier, never by NaN.
                    var (ax, az) = d > 1e-9 ? (dx / d, dz / d) : (a.Id < o.Id ? -1.0 : 1.0, 0.0);
                    sx += ax * weight;
                    sz += az * weight;
                    ahead |= (ax * gx) + (az * gz) < -0.5;
                }
            }
        }

        double ux = gx + (s.Weight * sx), uz = gz + (s.Weight * sz);
        if (ahead && s.SideBias != 0)
        {
            ux += -gz * s.SideBias;
            uz += gx * s.SideBias;
        }

        if (s.Continuity != 0)
        {
            ux += a.HeadingX * s.Continuity;
            uz += a.HeadingZ * s.Continuity;
        }

        var norm = Math.Sqrt((ux * ux) + (uz * uz));
        if (norm < 1e-9)
        {
            return (0, 0, 0);
        }

        (ux, uz) = (ux / norm, uz / norm);
        var gap = double.PositiveInfinity;
        for (var cz = _near.Cell(a.Z - reach); cz <= _near.Cell(a.Z + reach); cz++)
        {
            for (var cx = _near.Cell(a.X - reach); cx <= _near.Cell(a.X + reach); cx++)
            {
                for (var link = _near.Head(cx, cz); link >= 0; link = _near.Link(link).Next)
                {
                    var j = _near.Link(link).Item;
                    var o = Agents[j];
                    if (j == i || o.Context != a.Context)
                    {
                        continue;
                    }

                    double qx = o.X - a.X, qz = o.Z - a.Z, along = (qx * ux) + (qz * uz);
                    var lateral = (qx * qx) + (qz * qz) - (along * along);
                    var combined = a.Radius + o.Radius;
                    if (along > 0 && lateral < (combined * combined) - Eps)
                    {
                        gap = Math.Min(gap, Math.Max(0, along - Math.Sqrt((combined * combined) - lateral)));
                    }
                }
            }
        }

        var bounded = Math.Min(a.Speed, gap / s.Headway);

        // Variant: pressure may slow or deflect, but the part of the pace that backs away from the goal is withheld.
        return (ux, uz, s.NoRetreat ? bounded * Math.Max(0, (ux * gx) + (uz * gz)) : bounded);
    }

    /// <summary>Times a polyline at one speed, waits out the rest of the tick and cuts it at structure.</summary>
    private void Lay(int i, ReadOnlySpan<(double X, double Z)> points, double dt, double speed)
    {
        var total = 0.0;
        for (var p = 1; p < points.Length; p++)
        {
            total += Math.Sqrt(Square(points[p].X - points[p - 1].X) + Square(points[p].Z - points[p - 1].Z));
        }

        if (total <= 0 || speed <= 0)
        {
            Stationary(i, dt);
            return;
        }

        // Rounding can lengthen a path by under a centimetre; the pace then rises to still end inside the tick.
        var pace = Math.Max(speed, total / dt);
        var t = 0.0;
        var n = 0;
        var blocked = false;
        for (var p = 1; p < points.Length && !blocked && n < MaxSegments - 1; p++)
        {
            var (ax, az) = points[p - 1];
            var (bx, bz) = points[p];
            var length = Math.Sqrt(Square(bx - ax) + Square(bz - az));
            if (length <= 0)
            {
                continue;
            }

            if (!Structure.Clear(ax, az, bx, bz))
            {
                double low = 0, high = 1;
                for (var k = 0; k < 10; k++)
                {
                    var mid = (low + high) / 2;
                    var mx = Math.Round(ax + ((bx - ax) * mid));
                    var mz = Math.Round(az + ((bz - az) * mid));
                    (low, high) = Structure.Clear(ax, az, mx, mz) ? (mid, high) : (low, mid);
                }

                (bx, bz) = (Math.Round(ax + ((bx - ax) * low)), Math.Round(az + ((bz - az) * low)));
                if (!Structure.Clear(ax, az, bx, bz))
                {
                    (bx, bz) = (ax, az);
                }

                length = Math.Sqrt(Square(bx - ax) + Square(bz - az));
                blocked = true;
                _cut[i] = true;
                Counters.StructuralClips++;
                if (bx != Math.Round(bx) || bz != Math.Round(bz))
                {
                    (bx, bz, length) = (ax, az, 0);
                }
            }

            var end = Math.Min(dt, t + (length / pace));
            _segments[(i * MaxSegments) + n++] = new Segment { T0 = t, T1 = end, X0 = ax, Z0 = az, X1 = bx, Z1 = bz };
            t = end;
        }

        if (n == 0)
        {
            Stationary(i, dt);
            return;
        }

        var last = _segments[(i * MaxSegments) + n - 1];
        if (blocked && (last.X1 != Math.Round(last.X1) || last.Z1 != Math.Round(last.Z1)))
        {
            // The cut left a fractional corner as the end: a pose must be integer, so stand still.
            Stationary(i, dt);
            return;
        }

        if (dt - t > 1e-12)
        {
            _segments[(i * MaxSegments) + n++] = new Segment { T0 = t, T1 = dt, X0 = last.X1, Z0 = last.Z1, X1 = last.X1, Z1 = last.Z1 };
        }

        _counts[i] = n;
    }

    private static double Square(double v) => v * v;

    private static bool Collides(Agent a, Agent b) => a.Context == b.Context && (a.Filter & b.Category) != 0;

    private static bool Either(Agent a, Agent b) => Collides(a, b) || Collides(b, a);

    /// <summary>MovementStep's order dependent rule, for circle bodies which all have movement requests.</summary>
    private void ResolveConservative(double dt)
    {
        _swept.Clear();
        for (var i = 0; i < Agents.Length; i++)
        {
            var a = Agents[i];
            if (!a.Mover || !Moves(i))
            {
                continue;
            }

            Counters.Moving++;

            // The engine takes a step whole or not at all: a structural cut refuses it.
            var free = !_cut[i];
            foreach (ref readonly var s in Trajectory(i))
            {
                if (s.X0 == s.X1 && s.Z0 == s.Z1)
                {
                    continue;
                }

                for (var j = 0; j < 1 && free; j++)
                {
                    var reach = a.Radius + 100;
                    for (var cz = _near.Cell(Math.Min(s.Z0, s.Z1) - reach); cz <= _near.Cell(Math.Max(s.Z0, s.Z1) + reach) && free; cz++)
                    {
                        for (var cx = _near.Cell(Math.Min(s.X0, s.X1) - reach); cx <= _near.Cell(Math.Max(s.X0, s.X1) + reach) && free; cx++)
                        {
                            for (var link = _near.Head(cx, cz); link >= 0; link = _near.Link(link).Next)
                            {
                                var k = _near.Link(link).Item;
                                var o = Agents[k];
                                if (k == i || !Collides(a, o))
                                {
                                    continue;
                                }

                                Counters.PairChecks++;
                                var separation = a.Radius + o.Radius;
                                var distance = Geo.PointSegment(o.X, o.Z, s.X0, s.Z0, s.X1, s.Z1);
                                var initial = Geo.PointSegment(o.X, o.Z, a.X, a.Z, a.X, a.Z);
                                if (distance < separation - Eps && (initial >= separation || distance < initial - Eps))
                                {
                                    free = false;
                                    break;
                                }
                            }
                        }
                    }

                    var r = a.Radius + 100;
                    for (var cz = _swept.Cell(Math.Min(s.Z0, s.Z1) - r); cz <= _swept.Cell(Math.Max(s.Z0, s.Z1) + r) && free; cz++)
                    {
                        for (var cx = _swept.Cell(Math.Min(s.X0, s.X1) - r); cx <= _swept.Cell(Math.Max(s.X0, s.X1) + r) && free; cx++)
                        {
                            for (var link = _swept.Head(cx, cz); link >= 0; link = _swept.Link(link).Next)
                            {
                                var k = _swept.Link(link).Item;
                                var o = Agents[k];
                                if (!Either(a, o))
                                {
                                    continue;
                                }

                                foreach (ref readonly var w in Trajectory(k))
                                {
                                    Counters.SweepChecks++;
                                    if ((w.X0 != w.X1 || w.Z0 != w.Z1) &&
                                        Geo.SegmentSegment(s.X0, s.Z0, s.X1, s.Z1, w.X0, w.Z0, w.X1, w.Z1) < a.Radius + o.Radius - Eps)
                                    {
                                        free = false;
                                    }
                                }
                            }
                        }
                    }
                }

                if (!free)
                {
                    break;
                }
            }

            if (!free)
            {
                Stationary(i, dt);
                _cut[i] = true;
                Counters.Refused++;
                continue;
            }

            foreach (ref readonly var s in Trajectory(i))
            {
                _swept.Add(i, Math.Min(s.X0, s.X1), Math.Min(s.Z0, s.Z1), Math.Max(s.X0, s.X1), Math.Max(s.Z0, s.Z1));
            }
        }
    }

    private void Bounds(int i, out double x0, out double z0, out double x1, out double z1)
    {
        var a = Agents[i];
        (x0, z0, x1, z1) = (a.X, a.Z, a.X, a.Z);
        foreach (ref readonly var s in Trajectory(i))
        {
            x0 = Math.Min(x0, s.X1);
            z0 = Math.Min(z0, s.Z1);
            x1 = Math.Max(x1, s.X1);
            z1 = Math.Max(z1, s.Z1);
        }

        if (Resolver == ResolverKind.AlignedSlide)
        {
            // A substitute motion is not a prefix of the proposal: candidates must cover every direction it may take.
            // (Without this the oracle finds overlaps between pairs the broad phase never formed.)
            var reach = Math.Max(Math.Max(x1 - a.X, a.X - x0), Math.Max(z1 - a.Z, a.Z - z0)) * Math.Sqrt(2);
            reach = reach > 0 ? reach + 1.5 : 0;
            (x0, z0, x1, z1) = (a.X - reach, a.Z - reach, a.X + reach, a.Z + reach);
        }

        x0 -= a.Radius;
        z0 -= a.Radius;
        x1 += a.Radius;
        z1 += a.Radius;
    }

    private void ResolveAligned(double dt)
    {
        _swept.Clear();
        _pairCount = 0;
        _head = _tail = 0;
        Array.Fill(_adjacency, -1);
        Array.Fill(_stamp, -1);
        for (var i = 0; i < Agents.Length; i++)
        {
            if (Moves(i))
            {
                Counters.Moving++;
            }

            // Every body, moving or not, is entered: a stationary one still takes its place.
            Bounds(i, out var x0, out var z0, out var x1, out var z1);
            for (var cz = _swept.Cell(z0); cz <= _swept.Cell(z1); cz++)
            {
                for (var cx = _swept.Cell(x0); cx <= _swept.Cell(x1); cx++)
                {
                    for (var link = _swept.Head(cx, cz); link >= 0; link = _swept.Link(link).Next)
                    {
                        var j = _swept.Link(link).Item;
                        if (_stamp[j] == i || !Either(Agents[i], Agents[j]))
                        {
                            continue;
                        }

                        _stamp[j] = i;
                        Bounds(j, out var u0, out var v0, out var u1, out var v1);
                        if (u0 <= x1 && u1 >= x0 && v0 <= z1 && v1 >= z0)
                        {
                            Pair(j, i);
                        }
                    }
                }
            }

            _swept.Add(i, x0, z0, x1, z1);
        }

        Counters.CandidatePairs += _pairCount;
        for (var p = 0; p < _pairCount; p++)
        {
            Enqueue(p);
        }

        var checks = 0;
        var changes = 0;
        while (_head != _tail)
        {
            var p = _queue[_head];
            _head = (_head + 1) % _queue.Length;
            _pairs[p].Queued = false;
            var (i, j) = (_pairs[p].A, _pairs[p].B);
            checks++;
            Counters.PairChecks++;
            if (!Violation(i, j, out var when))
            {
                continue;
            }

            Counters.Conflicts++;
            var victim = Victim(i, j, when);
            if (victim < 0)
            {
                continue;
            }

            Restrict(victim, victim == i ? j : i, when, dt);
            changes++;
            for (var q = _adjacency[victim]; q >= 0; q = _pairs[q].A == victim ? _pairs[q].NextA : _pairs[q].NextB)
            {
                Enqueue(q);
            }

            Enqueue(p);
        }

        Counters.MaxChecksPerTick = Math.Max(Counters.MaxChecksPerTick, checks);
        Counters.MaxChainPerTick = Math.Max(Counters.MaxChainPerTick, changes);
    }

    private void Pair(int a, int b)
    {
        if (_pairCount == _pairs.Length)
        {
            Array.Resize(ref _pairs, _pairCount * 2);
        }

        _pairs[_pairCount] = (a, b, _adjacency[a], _adjacency[b], false);
        _adjacency[a] = _adjacency[b] = _pairCount++;
    }

    private void Enqueue(int pair)
    {
        if (_pairs[pair].Queued)
        {
            return;
        }

        var size = (_tail - _head + _queue.Length) % _queue.Length;
        if (size + 1 >= _queue.Length)
        {
            var bigger = new int[_queue.Length * 2];
            for (var k = 0; k < size; k++)
            {
                bigger[k] = _queue[(_head + k) % _queue.Length];
            }

            (_queue, _head, _tail) = (bigger, 0, size);
        }

        _pairs[pair].Queued = true;
        _queue[_tail] = pair;
        _tail = (_tail + 1) % _queue.Length;
    }

    /// <summary>The first instant at which the two come closer than they may, if they do.</summary>
    private bool Violation(int i, int j, out double when)
    {
        var (a, b) = (Agents[i], Agents[j]);
        double r = a.Radius + b.Radius;
        double ix = a.X - b.X, iz = a.Z - b.Z;

        // Bodies that already overlap may keep or grow their separation, never shrink it.
        var limit = Math.Min(r, Math.Sqrt((ix * ix) + (iz * iz))) - Eps;
        var sa = Trajectory(i);
        var sb = Trajectory(j);
        int p = 0, q = 0;
        var t = 0.0;
        while (p < sa.Length && q < sb.Length)
        {
            var end = Math.Min(sa[p].T1, sb[q].T1);
            var (ax, az) = sa[p].At(t);
            var (bx, bz) = sb[q].At(t);
            var (ax1, az1) = sa[p].At(end);
            var (bx1, bz1) = sb[q].At(end);
            double rx = ax - bx, rz = az - bz, vx = ax1 - bx1 - rx, vz = az1 - bz1 - rz;
            var vv = (vx * vx) + (vz * vz);
            var u = vv <= 0 ? 0 : Math.Clamp(-((rx * vx) + (rz * vz)) / vv, 0, 1);
            double mx = rx + (vx * u), mz = rz + (vz * u);
            if (Math.Sqrt((mx * mx) + (mz * mz)) < limit)
            {
                // Earliest crossing of the limit on this interval.
                double half = (rx * vx) + (rz * vz), c = (rx * rx) + (rz * rz) - (limit * limit);
                var first = c <= 0 || vv <= 0 ? 0 : (-half - Math.Sqrt(Math.Max(0, (half * half) - (vv * c)))) / vv;
                when = t + (Math.Clamp(first, 0, 1) * (end - t));
                return true;
            }

            if (sa[p].T1 <= end)
            {
                p++;
            }

            if (sb[q].T1 <= end)
            {
                q++;
            }

            t = end;
        }

        when = 0;
        return false;
    }

    private int Victim(int i, int j, double when)
    {
        var (mi, mj) = (Moves(i), Moves(j));
        if (!mi || !mj)
        {
            return mi ? i : mj ? j : -1;
        }

        var higher = Agents[i].Id > Agents[j].Id ? i : j;
        if (Resolver == ResolverKind.AlignedStopById)
        {
            return higher;
        }

        // Who is closing: its own motion just after the violation points towards the other.
        var (pix, piz) = Position(i, when);
        var (pjx, pjz) = Position(j, when);
        var (vix, viz) = Velocity(i, when);
        var (vjx, vjz) = Velocity(j, when);
        var ci = (vix * (pjx - pix)) + (viz * (pjz - piz)) > Eps;
        var cj = (vjx * (pix - pjx)) + (vjz * (piz - pjz)) > Eps;
        return ci == cj ? higher : ci ? i : j;
    }

    private (double X, double Z) Position(int i, double t)
    {
        foreach (ref readonly var s in Trajectory(i))
        {
            if (t <= s.T1)
            {
                return s.At(t);
            }
        }

        var last = Trajectory(i)[^1];
        return (last.X1, last.Z1);
    }

    private (double X, double Z) Velocity(int i, double t)
    {
        foreach (ref readonly var s in Trajectory(i))
        {
            if (t < s.T1 - 1e-12 && s.T1 > s.T0)
            {
                return ((s.X1 - s.X0) / (s.T1 - s.T0), (s.Z1 - s.Z0) / (s.T1 - s.T0));
            }
        }

        return (0, 0);
    }

    /// <summary>One try per actor and tick, so that restriction still only ever ends at standing still.</summary>
    private bool Slide(int i, int other, double dt)
    {
        var a = Agents[i];
        var b = Agents[other];
        double nx = a.X - b.X, nz = a.Z - b.Z, d = Math.Sqrt((nx * nx) + (nz * nz));
        var end = Trajectory(i)[^1];
        double mx = end.X1 - a.X, mz = end.Z1 - a.Z;
        var closing = d > 1e-9 ? ((mx * nx) + (mz * nz)) / d : 0;
        if (closing >= 0)
        {
            return false;
        }

        // Round away from the other body, so that the integer pose does not creep back inwards.
        double x = a.X + mx - (closing * nx / d), z = a.Z + mz - (closing * nz / d);
        x = nx >= 0 ? Math.Ceiling(x - 1e-9) : Math.Floor(x + 1e-9);
        z = nz >= 0 ? Math.Ceiling(z - 1e-9) : Math.Floor(z + 1e-9);
        if ((x == a.X && z == a.Z) || !Structure.Clear(a.X, a.Z, x, z))
        {
            return false;
        }

        _segments[i * MaxSegments] = new Segment { T0 = 0, T1 = dt, X0 = a.X, Z0 = a.Z, X1 = x, Z1 = z };
        _counts[i] = 1;
        return true;
    }

    private void Restrict(int i, int other, double when, double dt)
    {
        _cut[i] = true;
        if (Resolver == ResolverKind.AlignedSlide && ++_clips[i] == 1 && Slide(i, other, dt))
        {
            Counters.Clipped++;
            return;
        }

        if (Resolver == ResolverKind.AlignedClip && ++_clips[i] <= 3 && when > 1e-4 && Clip(i, when - 1e-4, dt))
        {
            Counters.Clipped++;
            return;
        }

        Counters.Refused++;
        Stationary(i, dt);
    }

    /// <summary>Keeps the motion up to <paramref name="until"/>, ending on an integer pose that structure allows.</summary>
    private bool Clip(int i, double until, double dt)
    {
        var at = i * MaxSegments;
        for (var n = 0; n < _counts[i]; n++)
        {
            var s = _segments[at + n];
            if (until > s.T1)
            {
                continue;
            }

            var (x, z) = s.At(until);

            // Round towards the segment's start, so that the cut never ends further along than asked.
            x = s.X1 >= s.X0 ? Math.Floor(x) : Math.Ceiling(x);
            z = s.Z1 >= s.Z0 ? Math.Floor(z) : Math.Ceiling(z);
            if (!Structure.Clear(s.X0, s.Z0, x, z) || n + 2 > MaxSegments)
            {
                return false;
            }

            var shorter = x != s.X1 || z != s.Z1 || until < s.T1;
            _segments[at + n] = s with { T1 = until, X1 = x, Z1 = z };
            _segments[at + n + 1] = new Segment { T0 = until, T1 = dt, X0 = x, Z0 = z, X1 = x, Z1 = z };
            _counts[i] = n + 2;
            return shorter && Moves(i);
        }

        return false;
    }

    private void Commit(double dt)
    {
        for (var i = 0; i < Agents.Length; i++)
        {
            var a = Agents[i];
            var travelled = 0.0;
            foreach (ref readonly var s in Trajectory(i))
            {
                travelled += Math.Sqrt(Square(s.X1 - s.X0) + Square(s.Z1 - s.Z0));
            }

            var last = Trajectory(i)[^1];
            int x = (int)Math.Round(last.X1), z = (int)Math.Round(last.Z1);
            double dx = x - a.X, dz = z - a.Z;
            var moved = dx != 0 || dz != 0;
            var intended = a.Intends && Time + 1e-9 >= a.StartDelay;
            (a.X, a.Z) = (x, z);
            (a.Vx, a.Vz) = (dx / dt, dz / dt);

            // Residue only for motion taken as proposed; blocked distance is never banked.
            var exactX = _exactX[i] - x;
            var exactZ = _exactZ[i] - z;
            var keep = intended && !_cut[i] && Math.Abs(exactX) <= 0.5 && Math.Abs(exactZ) <= 0.5;
            (a.Fx, a.Fz) = keep ? (exactX, exactZ) : (0, 0);
            a.Distance += travelled;
            if (moved)
            {
                var norm = Math.Sqrt((dx * dx) + (dz * dz));
                var (hx, hz) = (dx / norm, dz / norm);
                if ((hx * a.HeadingX) + (hz * a.HeadingZ) < 0)
                {
                    a.Reversals++;
                }

                (a.HeadingX, a.HeadingZ) = (hx, hz);
            }
            else if (intended && !(Math.Abs(a.Fx) > 0 || Math.Abs(a.Fz) > 0))
            {
                a.Waiting += dt;
            }

            if (intended)
            {
                // As in the engine, guidance progresses with the accepted motion only: all of the proposal's progress
                // when it was taken whole, otherwise only the waypoints a kept piece ends on exactly.
                if (!_cut[i])
                {
                    a.Next = Math.Min(_next[i], a.Path.Length - 1);
                }
                else
                {
                    foreach (ref readonly var s in Trajectory(i))
                    {
                        while (a.Next < a.Path.Length - 1 && a.Path[a.Next] == (s.X1, s.Z1))
                        {
                            a.Next++;
                        }
                    }
                }

                var goal = a.Path[^1];
                if (x == (int)Math.Round(goal.X) && z == (int)Math.Round(goal.Z) && !_cut[i])
                {
                    a.Arrived = true;
                    a.Arrivals++;
                    a.ArrivedAt = Time + dt;
                    (a.Fx, a.Fz) = (0, 0);
                }
            }
        }
    }
}

/// <summary>
/// Independent check of a selected batch over every pair: roots of the squared distance quadratic, sharing no
/// code with the resolver.
/// </summary>
internal sealed class Oracle
{
    public long Violations;
    public double Deepest;
    public long Ticks;

    public void Check(Sim sim, ReadOnlySpan<(int X, int Z)> before)
    {
        Ticks++;
        var agents = sim.Agents;
        for (var i = 0; i < agents.Length; i++)
        {
            for (var j = i + 1; j < agents.Length; j++)
            {
                var (a, b) = (agents[i], agents[j]);
                if (a.Context != b.Context || ((a.Filter & b.Category) == 0 && (b.Filter & a.Category) == 0))
                {
                    continue;
                }

                double ix = before[i].X - before[j].X, iz = before[i].Z - before[j].Z;
                var limit = Math.Min(a.Radius + b.Radius, Math.Sqrt((ix * ix) + (iz * iz))) - 1e-5;
                if (limit > 0 && Below(sim.Trajectory(i), sim.Trajectory(j), limit, out var depth))
                {
                    Violations++;
                    Deepest = Math.Max(Deepest, depth);
                }
            }
        }
    }

    private static bool Below(ReadOnlySpan<Segment> a, ReadOnlySpan<Segment> b, double limit, out double depth)
    {
        depth = 0;
        foreach (ref readonly var s in a)
        {
            foreach (ref readonly var w in b)
            {
                double from = Math.Max(s.T0, w.T0), to = Math.Min(s.T1, w.T1);
                if (to - from <= 1e-12)
                {
                    continue;
                }

                var (px, pz) = s.At(from);
                var (qx, qz) = w.At(from);
                var (px1, pz1) = s.At(to);
                var (qx1, qz1) = w.At(to);
                double cx = px - qx, cz = pz - qz, bx = px1 - qx1 - cx, bz = pz1 - qz1 - cz;
                double qa = (bx * bx) + (bz * bz), qb = 2 * ((cx * bx) + (cz * bz)), qc = (cx * cx) + (cz * cz) - (limit * limit);
                bool below;
                if (qa <= 1e-18)
                {
                    below = qc < 0;
                }
                else
                {
                    var disc = (qb * qb) - (4 * qa * qc);
                    below = disc > 0 && Math.Min(1, (-qb + Math.Sqrt(disc)) / (2 * qa)) - Math.Max(0, (-qb - Math.Sqrt(disc)) / (2 * qa)) > 1e-9;
                }

                if (below)
                {
                    var u = qa <= 1e-18 ? 0 : Math.Clamp(-qb / (2 * qa), 0, 1);
                    depth = Math.Max(depth, limit - Math.Sqrt(Math.Pow(cx + (bx * u), 2) + Math.Pow(cz + (bz * u), 2)));
                }
            }
        }

        return depth > 0;
    }
}
