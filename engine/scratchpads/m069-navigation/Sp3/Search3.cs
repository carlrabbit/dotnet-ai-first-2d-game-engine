using Engine.Navigation;
using Engine.Simulation;

namespace M069.Scratchpad.Sp2;

/// <summary>SP3 L2+: a bounded search with several acceptable ends, under an optional allowance shared per update.</summary>
internal sealed partial class Locomotion
{
    private readonly Queue<EntityId> _waiting = new();
    private readonly HashSet<EntityId> _queued = [];
    private readonly HashSet<EntityId> _granted = [];
    private long _update = long.MinValue;
    private int _attempts;
    private int _spent;

    /// <summary>Searches and expansions allowed to all actors together in one update; 0 is no limit.</summary>
    public int AttemptsPerUpdate { get; set; }

    public int ExpansionsPerUpdate { get; set; }

    public int MostAttempts { get; private set; }

    public int MostExpansions { get; private set; }

    private void NewUpdate(long ticks)
    {
        if (ticks == _update)
        {
            return;
        }

        (_update, _attempts, _spent) = (ticks, 0, 0);

        // Those put off longest come first; an unused grant lapses with its update.
        _granted.Clear();
        while (_waiting.Count > 0 && (AttemptsPerUpdate == 0 || _granted.Count < AttemptsPerUpdate))
        {
            var next = _waiting.Dequeue();
            _queued.Remove(next);
            _granted.Add(next);
        }
    }

    private bool Granted(EntityId actor, ActorState s, out int budget)
    {
        budget = s.Policy.Budget;
        var mine = _granted.Remove(actor);
        var slot = AttemptsPerUpdate == 0 || mine || (_waiting.Count == 0 && _attempts + _granted.Count < AttemptsPerUpdate);
        var rest = ExpansionsPerUpdate == 0 ? budget : ExpansionsPerUpdate - _spent;
        if (slot && rest > 0)
        {
            budget = Math.Min(budget, rest);
            MostAttempts = Math.Max(MostAttempts, ++_attempts);
            return true;
        }

        s.Work.Deferred++;
        s.Note = "search deferred";
        if (_queued.Add(actor))
        {
            _waiting.Enqueue(actor);
        }

        return false;
    }

    private bool Explore(in LocomotionView view, ActorState s, int budget)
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
        var (gx, gz, _, px, pz, _) = Onward(in view);
        double ox = view.X, oz = view.Z;
        var remaining = Math.Sqrt(Square(gx - ox, gz - oz));
        var start = (half * side) + half;
        _cost[start] = 0;
        _from[start] = -1;
        _seen[start] = 1;
        _open.Enqueue(start, remaining);
        int frontier = -1, nearer = -1;
        double frontierScore = double.MaxValue, nearest = remaining - 40;
        var left = budget;
        var expanded = 0;
        while (left > 0 && _open.TryDequeue(out var node, out _))
        {
            if (_seen[node] == 2)
            {
                continue;
            }

            _seen[node] = 2;
            left--;
            expanded++;
            int column = node % side, row = node / side;
            double x = ox + ((column - half) * cell), z = oz + ((row - half) * cell);
            var away = Math.Sqrt(Square(gx - x, gz - z));
            if (node != start)
            {
                // The guidance point itself, or clearly nearer with a clear corridor on towards it.
                if (away <= 1.5 * cell && Free(in view, x, z, gx, gz))
                {
                    return Take(in view, node, side, half, cell, gx, gz, expanded, s);
                }

                if (remaining - away >= 100)
                {
                    var reach = Math.Min(150, away) / away;
                    double cx = x + ((gx - x) * reach), cz = z + ((gz - z) * reach);
                    if (Free(in view, x, z, cx, cz))
                    {
                        return Take(in view, node, side, half, cell, cx, cz, expanded, s);
                    }
                }

                if (column == 0 || row == 0 || column == side - 1 || row == side - 1)
                {
                    var score = away + (0.5 * _cost[node]);
                    if (score < frontierScore && !Tried(s, x, z))
                    {
                        (frontier, frontierScore) = (node, score);
                    }
                }

                if (away < nearest && !Tried(s, x, z))
                {
                    (nearer, nearest) = (node, away);
                }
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
                    if (!Free(in view, x, z, nx, nz))
                    {
                        continue;
                    }

                    _cost[next] = cost;
                    _from[next] = node;
                    _seen[next] = 1;
                    var rightwards = Math.Max(0, ((nx - ox) * pz) - ((nz - oz) * px));
                    _open.Enqueue(next, cost + Math.Sqrt(Square(gx - nx, gz - nz)) + (0.001 * rightwards));
                }
            }
        }

        // No acceptable end: a partial way to the window's edge, or else to somewhere nearer.
        var cut = left <= 0 && _open.Count > 0;
        s.Work.Exhausted += cut ? 1 : 0;
        var end = frontier >= 0 ? frontier : nearer;
        if (end < 0)
        {
            Spend(expanded, s);
            s.Work.Enclosed += cut ? 0 : 1;
            s.Note = cut ? "budget exhausted" : "nothing to gain in the window";
            return false;
        }

        double ex = ox + (((end % side) - half) * cell), ez = oz + (((end / side) - half) * cell);
        s.Tried[s.Tries++ % s.Tried.Length] = (ex, ez);
        s.Work.Partial++;
        return Take(in view, end, side, half, cell, ex, ez, expanded, s);
    }

    private bool Take(in LocomotionView view, int node, int side, int half, double cell, double tx, double tz, int expanded, ActorState s)
    {
        Spend(expanded, s);
        Reconnect(in view, node, side, half, cell, tx, tz);
        return true;
    }

    private void Spend(int expanded, ActorState s)
    {
        s.Work.Expansions += expanded;
        MostExpansions = Math.Max(MostExpansions, _spent += expanded);
    }

    private static bool Tried(ActorState s, double x, double z)
    {
        for (var i = 0; i < Math.Min(s.Tries, s.Tried.Length); i++)
        {
            if (Square(s.Tried[i].X - x, s.Tried[i].Z - z) < 3600)
            {
                return true;
            }
        }

        return false;
    }
}
