using Engine.Navigation;

namespace M069.Scratchpad.Sp2;

/// <summary>Temporary local paths: geometric (L1) and a bounded grid A* (L2). Buffers are shared and reused.</summary>
internal sealed partial class Locomotion
{
    private const double Margin = 8;
    private const double RetrySeconds = 0.5;

    private readonly List<(double X, double Z)> _trial = new(8);
    private readonly List<(double X, double Z)> _best = new(64);
    private readonly PriorityQueue<int, double> _open = new();
    private double[] _cost = [];
    private int[] _from = [];
    private byte[] _seen = [];

    public int GridCapacity => _cost.Length;

    private bool Around(in LocomotionView view, ActorState s, out LocomotionDecision decision)
    {
        decision = default;
        if (s.Path.Count > 0)
        {
            while (s.Next < s.Path.Count && Square(s.Path[s.Next].X - view.X, s.Path[s.Next].Z - view.Z) <= 4)
            {
                s.Next++;
            }

            var reach = Math.Min(view.Distance, s.Policy.Window / 2);
            if (s.Next >= s.Path.Count)
            {
                s.Work.Completed++;
                Drop(s);
            }
            else if (!Free(in view, view.X, view.Z, s.Path[s.Next].X, s.Path[s.Next].Z))
            {
                s.Work.Invalidated++;
                Drop(s);
            }
            else if (s.Next > 0 && Free(in view, view.X, view.Z, view.X + (view.PreferredX * reach), view.Z + (view.PreferredZ * reach)))
            {
                // The ordinary way is open again: the rest of the detour is obsolete.
                s.Work.Completed++;
                Drop(s);
            }
        }

        if (s.Path.Count == 0)
        {
            var obstructed = Onward(in view).Obstructed;
            if (!obstructed || (s.Policy.Delay > 0 && s.Stuck < s.Policy.Delay))
            {
                return false;
            }

            var budget = 0;
            if (view.Now.Ticks / 1e6 >= s.RetryAt && (s.Policy.Detour != Detour.Search || Granted(view.Actor, s, out budget)))
            {
                s.Work.Searches++;
                var found = s.Policy.Detour switch
                {
                    Detour.Geometric => Tangents(in view, s),
                    Detour.Search => Explore(in view, s, budget),
                    _ => Grid(in view, s),
                };
                if (found)
                {
                    s.Work.Detours++;
                    s.Path.AddRange(_best);
                    s.Next = 0;
                    s.Stuck = 0;
                }
                else
                {
                    s.Work.Failures++;
                    s.RetryAt = (view.Now.Ticks / 1e6) + RetrySeconds;
                    s.Note = "search failed";
                }
            }

            if (s.Path.Count == 0)
            {
                if (s.Policy.FallBack)
                {
                    return false;
                }

                s.Note = "waiting after failed search";
                decision = LocomotionDecision.Wait;
                return true;
            }
        }

        var (x, z) = s.Path[s.Next];
        s.Work.DetourSeconds += view.Seconds;
        s.Note = "detour";
        decision = LocomotionDecision.Toward(x, z);
        return true;

        static void Drop(ActorState s)
        {
            s.Path.Clear();
            s.Next = 0;
        }
    }

    /// <summary>
    /// Walks the route from the actor. Where somebody stands on it within the look ahead, the rejoining point is the
    /// first free point of the route past them; otherwise it is the guidance point.
    /// </summary>
    private (double X, double Z, double Distance, double Px, double Pz, bool Obstructed) Onward(in LocomotionView view)
    {
        double x = view.X, z = view.Z, walked = 0;
        var stood = false;
        for (var leg = -1; leg < view.Ahead.Length; leg++)
        {
            var (nx, nz) = leg < 0 ? (view.TargetX, view.TargetZ) : view.Ahead[leg];
            var length = Math.Sqrt(Square(nx - x, nz - z));
            for (var along = 0.0; along < length;)
            {
                var next = Math.Min(length, along + 20);
                double ax = x + ((nx - x) * along / length), az = z + ((nz - z) * along / length);
                double bx = x + ((nx - x) * next / length), bz = z + ((nz - z) * next / length);
                walked += next - along;
                along = next;
                if (!stood)
                {
                    if (walked - 20 > 150)
                    {
                        return Plain(in view, false);
                    }

                    stood = !Free(in view, ax, az, bx, bz);
                }

                if (stood && Stands(in view, bx, bz))
                {
                    double dx = bx - view.X, dz = bz - view.Z;
                    var distance = Math.Max(1e-9, Math.Sqrt(Square(dx, dz)));

                    // Past them on the straight way is the guidance point's own case.
                    return leg < 0 ? Plain(in view, true) : (bx, bz, distance, dx / distance, dz / distance, true);
                }
            }

            (x, z) = (nx, nz);
        }

        return Plain(in view, stood);

        static (double, double, double, double, double, bool) Plain(in LocomotionView view, bool obstructed) =>
            (view.TargetX, view.TargetZ, view.Distance, view.PreferredX, view.PreferredZ, obstructed);
    }

    private static double Square(double x, double z) => (x * x) + (z * z);

    /// <summary>Clear of structure, and of every neighbour unless the segment only leaves an existing overlap.</summary>
    private bool Free(in LocomotionView view, double ax, double az, double bx, double bz)
    {
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            var gap = view.Gap(in n, ax, az, bx, bz);
            if (gap < -0.5 && gap < view.Gap(in n, ax, az, ax, az) - 0.5)
            {
                return false;
            }
        }

        return view.Clear(ax, az, bx, bz);
    }

    /// <summary>Whether the actor could stand at a point: an overlap there is not excused as one it already has.</summary>
    private bool Stands(in LocomotionView view, double x, double z)
    {
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            if (view.Gap(in n, x, z, x, z) < -0.5)
            {
                return false;
            }
        }

        return view.Clear(x, z, x, z);
    }

    /// <summary>L1: ways round the first body in the way, on either side and at three widths.</summary>
    private bool Tangents(in LocomotionView view, ActorState s)
    {
        var (gx, gz, gd, px, pz, _) = Onward(in view);
        var first = double.MaxValue;
        Neighbour blocker = default;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double dx = n.X - view.X, dz = n.Z - view.Z;
            var along = (dx * px) + (dz * pz);
            var lateral = Math.Abs((dx * pz) - (dz * px));
            if (along > 0 && lateral < view.Radius + n.Radius && along < first)
            {
                (first, blocker) = (along, n);
            }
        }

        if (first == double.MaxValue)
        {
            return false;
        }

        var around = view.Radius + blocker.Radius + Margin;
        var best = double.MaxValue;
        foreach (var width in (ReadOnlySpan<double>)[1.1, 2, 3.5])
        {
            foreach (var side in (ReadOnlySpan<double>)[1, -1])
            {
                double ox = -pz * side * around * width, oz = px * side * around * width;
                var past = Math.Min(gd, first + around + Margin);
                for (var approach = 0; approach < 2; approach++)
                {
                    s.Work.Candidates++;
                    _trial.Clear();
                    if (approach == 1)
                    {
                        _trial.Add((blocker.X + ox - (px * around), blocker.Z + oz - (pz * around)));
                    }

                    _trial.Add((blocker.X + ox, blocker.Z + oz));
                    _trial.Add((blocker.X + ox + (px * around), blocker.Z + oz + (pz * around)));
                    _trial.Add((view.X + (px * (past + around)), view.Z + (pz * (past + around))));
                    if (past + around >= gd || gx != view.TargetX || gz != view.TargetZ)
                    {
                        _trial[^1] = (gx, gz);
                    }

                    double x = view.X, z = view.Z, length = 0;
                    var free = true;
                    foreach (var (nx, nz) in _trial)
                    {
                        if (!Free(in view, x, z, nx, nz))
                        {
                            free = false;
                            break;
                        }

                        length += Math.Sqrt(Square(nx - x, nz - z));
                        (x, z) = (nx, nz);
                    }

                    // The side the actor already leans to wins a near tie.
                    var lean = ((s.HeadX * ox) + (s.HeadZ * oz)) > 0 ? -1 : 0;
                    if (free && length + lean < best - 1e-6)
                    {
                        best = length + lean;
                        _best.Clear();
                        _best.AddRange(_trial);
                    }
                }
            }
        }

        return best < double.MaxValue;
    }

    /// <summary>L2: eight neighbour A* over a window centred on the actor, to a point ahead on the ordinary way.</summary>
    private bool Grid(in LocomotionView view, ActorState s)
    {
        var cell = s.Policy.Cell;
        var half = (int)(s.Policy.Window / 2 / cell);
        var side = (2 * half) + 1;
        var cells = side * side;
        if (_cost.Length < cells)
        {
            (_cost, _from, _seen) = (new double[cells], new int[cells], new byte[cells]);
        }

        Array.Clear(_seen, 0, cells);
        _open.Clear();

        // The first free point past whatever stands on the way, inside the window and never past the onward point.
        var (gx, gz, gd, px, pz, _) = Onward(in view);
        var beyond = 0.0;
        foreach (ref readonly var n in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_near))
        {
            double dx = n.X - view.X, dz = n.Z - view.Z;
            var along = (dx * px) + (dz * pz);
            if (along > 0 && Math.Abs((dx * pz) - (dz * px)) < view.Radius + n.Radius && along < (half * cell))
            {
                beyond = Math.Max(beyond, along + view.Radius + n.Radius);
            }
        }

        double tx = 0, tz = 0;
        var found = false;
        var furthest = Math.Min(gd, (half * cell) - cell);
        // A route stood on is rejoined where it is free again, when the window holds that point.
        if ((gx != view.TargetX || gz != view.TargetZ) && Math.Max(Math.Abs(gx - view.X), Math.Abs(gz - view.Z)) <= half * cell)
        {
            (tx, tz, found) = (gx, gz, true);
        }

        for (var ahead = Math.Min(Math.Max(beyond, view.Radius), furthest); !found && ahead <= furthest + 1e-9; ahead += cell)
        {
            (tx, tz) = (view.X + (px * ahead), view.Z + (pz * ahead));
            if (Stands(in view, tx, tz))
            {
                found = true;
                break;
            }
        }

        if (!found)
        {
            return false;
        }

        double ox = view.X, oz = view.Z;
        var start = (half * side) + half;
        _cost[start] = 0;
        _from[start] = -1;
        _seen[start] = 1;
        _open.Enqueue(start, 0);
        var budget = s.Policy.Budget;
        while (budget-- > 0 && _open.TryDequeue(out var node, out _))
        {
            if (_seen[node] == 2)
            {
                continue;
            }

            _seen[node] = 2;
            s.Work.Expansions++;
            int column = node % side, row = node / side;
            double x = ox + ((column - half) * cell), z = oz + ((row - half) * cell);
            if (Square(tx - x, tz - z) <= 2.25 * cell * cell && Free(in view, x, z, tx, tz))
            {
                Reconnect(in view, node, side, half, cell, tx, tz);
                return true;
            }

            for (var dr = -1; dr <= 1; dr++)
            {
                for (var dc = -1; dc <= 1; dc++)
                {
                    int c = column + dc, r = row + dr;
                    if ((dc == 0 && dr == 0) || c < 0 || r < 0 || c >= side || r >= side)
                    {
                        continue;
                    }

                    var next = (r * side) + c;
                    var cost = _cost[node] + (dc != 0 && dr != 0 ? cell * Math.Sqrt(2) : cell);
                    if (_seen[next] == 2 || (_seen[next] == 1 && _cost[next] <= cost))
                    {
                        continue;
                    }

                    double nx = ox + ((c - half) * cell), nz = oz + ((r - half) * cell);

                    // The edge itself is walked, so no corner is cut between two free nodes.
                    if (!Free(in view, x, z, nx, nz))
                    {
                        continue;
                    }

                    _cost[next] = cost;
                    _from[next] = node;
                    _seen[next] = 1;
                    // Equal ways go to the walker's own left, so that two facing each other do not choose the same ground.
                    var right = Math.Max(0, ((nx - ox) * pz) - ((nz - oz) * px));
                    _open.Enqueue(next, cost + Math.Sqrt(Square(tx - nx, tz - nz)) + (0.001 * right));
                }
            }
        }

        return false;
    }

    /// <summary>Keeps only the points from which the next kept one cannot be seen.</summary>
    private void Reconnect(in LocomotionView view, int node, int side, int half, double cell, double tx, double tz)
    {
        _best.Clear();
        _best.Add((tx, tz));
        for (var n = node; _from[n] >= 0; n = _from[n])
        {
            _best.Add((view.X + (((n % side) - half) * cell), view.Z + (((n / side) - half) * cell)));
        }

        _best.Reverse();
        double x = view.X, z = view.Z;
        var kept = 0;
        for (var i = 0; i < _best.Count;)
        {
            var reach = i;
            while (reach + 1 < _best.Count && Free(in view, x, z, _best[reach + 1].X, _best[reach + 1].Z))
            {
                reach++;
            }

            (x, z) = _best[reach];
            _best[kept++] = (x, z);
            i = reach + 1;
        }

        _best.RemoveRange(kept, _best.Count - kept);
    }
}
