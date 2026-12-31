using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>
/// Physical resolution of one batch. Every proposed path is a run of timed points over the same semantic time,
/// ending now; an actor that does not move stands where it was committed. A path that would bring two colliding
/// actors closer than they may be is refused whole, which makes its actor stand for the whole step, and whoever
/// it was tested against is tested again. Refusals only accumulate, so this ends.
/// </summary>
public sealed partial class MovementService
{
    // A path crossing more cells than this is tested against every path instead.
    private const int OversizeCells = 256;

    /// <summary>Longest span of a proposal in the batch: the time all paths are laid out in.</summary>
    private double _window;

    private void Resolve(SimContext context)
    {
        _window = 0;
        _restricted.Clear();
        _sweepCells.Clear();
        _sweepLinks.Clear();
        _oversize.Clear();
        _seen.Clear();
        var proposals = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_proposals);
        for (var i = 0; i < proposals.Length; i++)
        {
            _seen.Add(0);
            if (Leaves(in proposals[i]))
            {
                proposals[i].Sweeps = true;
                _sweeping.Add(proposals[i].Actor, i);
                _window = Math.Max(_window, proposals[i].Seconds);
            }
        }

        // Against everything that stands whatever this batch decides.
        for (var i = 0; i < proposals.Length; i++)
        {
            ref var p = ref proposals[i];
            if (!p.Sweeps)
            {
                continue;
            }

            var mover = new Body(p.Actor, p.Radius, p.Collides, p.PassiveRole, p.Categories, p.Context);
            for (var k = p.First + 1; k < p.First + p.Count; k++)
            {
                var (a, b) = (_path[k - 1], _path[k]);
                if (Collides(context, in mover, a.X, a.Z, b.X, b.Z))
                {
                    p.Refused = true;
                    break;
                }
            }

            // One that already stands occupies only where it is.
            Index(i, in p, p.Refused ? p.First + 2 : p.First + p.Count);
        }

        // Against each other, in entity order. Pairs of which both already stand need no look.
        for (var i = 0; i < proposals.Length; i++)
        {
            if (!proposals[i].Sweeps || proposals[i].Refused)
            {
                continue;
            }

            Neighbours(i, proposals);
            foreach (var j in _found)
            {
                if ((j > i || proposals[j].Refused) && Conflicts(in proposals[i], proposals[i].Refused, in proposals[j], proposals[j].Refused))
                {
                    Restrict(i, j, proposals);
                }
            }
        }

        // Whoever now stands is an obstacle where paths were judged as if it went on.
        for (var next = 0; next < _restricted.Count; next++)
        {
            var i = _restricted[next];
            Neighbours(i, proposals);
            foreach (var j in _found)
            {
                if (!proposals[j].Refused && Conflicts(in proposals[i], true, in proposals[j], false))
                {
                    proposals[j].Refused = true;
                    _restricted.Add(j);
                }
            }
        }

        var now = context.Now;
        foreach (ref var p in proposals)
        {
            if (p.Refused)
            {
                p.Body = null;
                // What was decided stands though the way did not: the next step knows it was refused.
                p.Mover = Stopped(p.Prior with { Maneuver = p.Mover.Maneuver }, p.Tolerance, MovementReason.Obstructed, p.Seconds, now);
            }
        }
    }

    /// <summary>One of a conflicting pair stands: the one that closes on where the other started, else the later.</summary>
    private void Restrict(int i, int j, Span<Proposal> proposals)
    {
        int victim;
        if (proposals[i].Refused)
        {
            victim = j;
        }
        else if (proposals[j].Refused)
        {
            victim = i;
        }
        else
        {
            var first = Conflicts(in proposals[i], false, in proposals[j], true);
            var second = Conflicts(in proposals[i], true, in proposals[j], false);
            victim = first && !second ? i : j;
        }

        proposals[victim].Refused = true;
        _restricted.Add(victim);
    }

    /// <summary>
    /// Whether two actors come closer, at any one instant, than the lesser of their separation and what they had
    /// at the start of that stretch: overlap that is already there may only be undone.
    /// </summary>
    private bool Conflicts(in Proposal a, bool aStands, in Proposal b, bool bStands)
    {
        if ((aStands && bStands) || a.Context != b.Context ||
            !(Matches(a.Collides, b.Categories) || Matches(b.Collides, a.Categories)))
        {
            return false;
        }

        double separation = a.Radius + b.Radius;
        double aShift = _window - a.Seconds, bShift = _window - b.Seconds;
        int ai = a.First, bi = b.First;
        int aLast = aStands ? ai : ai + a.Count - 1, bLast = bStands ? bi : bi + b.Count - 1;
        var (ax, az) = (_path[ai].X, _path[ai].Z);
        var (bx, bz) = (_path[bi].X, _path[bi].Z);
        var t = 0.0;
        while (ai < aLast || bi < bLast)
        {
            // A span that starts within the window stands until it does: that instant is a breakpoint too.
            bool aWaits = t < aShift, bWaits = t < bShift;
            var aNext = ai < aLast ? aWaits ? aShift : _path[ai + 1].T + aShift : double.PositiveInfinity;
            var bNext = bi < bLast ? bWaits ? bShift : _path[bi + 1].T + bShift : double.PositiveInfinity;
            t = Math.Min(aNext, bNext);
            double rx = ax - bx, rz = az - bz;
            if (ai < aLast && !aWaits)
            {
                (ax, az) = At(ai, aShift, t);
                ai += aNext <= t ? 1 : 0;
            }

            if (bi < bLast && !bWaits)
            {
                (bx, bz) = At(bi, bShift, t);
                bi += bNext <= t ? 1 : 0;
            }

            var limit = Math.Min(separation, Math.Sqrt((rx * rx) + (rz * rz))) - 1e-6;
            if (Geometry2.PointSegment(0, 0, rx, rz, ax - bx, az - bz) < limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Where the stretch from point <paramref name="i"/> to the next is at an instant of the window.</summary>
    private (double X, double Z) At(int i, double shift, double t)
    {
        var (a, b) = (_path[i], _path[i + 1]);
        double from = a.T + shift, to = b.T + shift;
        if (t >= to)
        {
            return (b.X, b.Z);
        }

        var part = Math.Clamp((t - from) / (to - from), 0, 1);
        return (a.X + ((b.X - a.X) * part), a.Z + ((b.Z - a.Z) * part));
    }

    private bool Leaves(in Proposal proposal)
    {
        for (var k = proposal.First + 1; k < proposal.First + proposal.Count; k++)
        {
            if (_path[k].X != _path[proposal.First].X || _path[k].Z != _path[proposal.First].Z)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The cells a stretch of path reaches with its actor's radius.</summary>
    private (int X0, int Z0, int X1, int Z1) Cells(int k, double radius)
    {
        var (a, b) = (_path[k - 1], _path[k]);
        return (Cell(Math.Min(a.X, b.X) - radius), Cell(Math.Min(a.Z, b.Z) - radius),
            Cell(Math.Max(a.X, b.X) + radius), Cell(Math.Max(a.Z, b.Z) + radius));
    }

    private bool Oversize(in Proposal proposal, int end)
    {
        var cells = 0L;
        for (var k = proposal.First + 1; k < end; k++)
        {
            var (x0, z0, x1, z1) = Cells(k, proposal.Radius);
            cells += (x1 - x0 + 1L) * (z1 - z0 + 1L);
        }

        return cells > OversizeCells;
    }

    private void Index(int index, in Proposal proposal, int end)
    {
        if (end < proposal.First + proposal.Count)
        {
            // Its start, which is where it stands.
            var (x, z) = (_path[proposal.First].X, _path[proposal.First].Z);
            for (var cz = Cell(z - proposal.Radius); cz <= Cell(z + proposal.Radius); cz++)
            {
                for (var cx = Cell(x - proposal.Radius); cx <= Cell(x + proposal.Radius); cx++)
                {
                    Link(index, cx, cz);
                }
            }

            return;
        }

        if (Oversize(in proposal, end))
        {
            _oversize.Add(index);
            return;
        }

        for (var k = proposal.First + 1; k < end; k++)
        {
            var (x0, z0, x1, z1) = Cells(k, proposal.Radius);
            for (var cz = z0; cz <= z1; cz++)
            {
                for (var cx = x0; cx <= x1; cx++)
                {
                    Link(index, cx, cz);
                }
            }
        }
    }

    private void Link(int index, int cx, int cz)
    {
        var key = NavigationService.Key(cx, cz);
        var head = _sweepCells.TryGetValue(key, out var first) ? first : -1;
        _sweepCells[key] = _sweepLinks.Count;
        _sweepLinks.Add((index, head));
    }

    /// <summary>Every other path that could touch this one, moving or standing, once each.</summary>
    private void Neighbours(int index, Span<Proposal> proposals)
    {
        _found.Clear();
        var stamp = ++_search;
        _seen[index] = stamp;
        ref readonly var proposal = ref proposals[index];
        if (Oversize(in proposal, proposal.First + proposal.Count))
        {
            for (var j = 0; j < proposals.Length; j++)
            {
                if (j != index && proposals[j].Sweeps)
                {
                    _found.Add(j);
                }
            }

            return;
        }

        for (var k = proposal.First + 1; k < proposal.First + proposal.Count; k++)
        {
            var (x0, z0, x1, z1) = Cells(k, proposal.Radius);
            for (var cz = z0; cz <= z1; cz++)
            {
                for (var cx = x0; cx <= x1; cx++)
                {
                    if (!_sweepCells.TryGetValue(NavigationService.Key(cx, cz), out var link))
                    {
                        continue;
                    }

                    for (; link >= 0; link = _sweepLinks[link].Next)
                    {
                        var other = _sweepLinks[link].Proposal;
                        if (_seen[other] != stamp)
                        {
                            _seen[other] = stamp;
                            _found.Add(other);
                        }
                    }
                }
            }
        }

        foreach (var other in _oversize)
        {
            if (_seen[other] != stamp)
            {
                _seen[other] = stamp;
                _found.Add(other);
            }
        }
    }

    private double LargestRadius(SimContext context)
    {
        var interactions = context.Read(Interactions);
        var largest = 0;
        foreach (var actor in interactions)
        {
            largest = Math.Max(largest, interactions.Get(actor).Radius);
        }

        return largest;
    }

    /// <summary>Whether an actor could not stand at a point among those committed where they are.</summary>
    private bool Occupied(
        SimContext context, EntityId actor, in SpatialBody body, ActorInteraction own, TerrainContextId terrain, int x, int z)
    {
        lock (_gate)
        {
            _sweeping.Clear();
            _largestRadius = LargestRadius(context);
            var mover = new Body(actor, own.Radius, own.Collides, own.PassiveRole, CategoriesOf(in body), terrain);
            return Collides(context, in mover, x, z, x, z, arriving: true);
        }
    }

    /// <summary>
    /// Whether a stretch of path runs into an actor that stays where it is this batch. Two actors with an
    /// interaction are kept apart when either names the other; one without stands as its map, in the way of
    /// those that name it. Paths of this batch that leave their place are judged against each other instead.
    /// </summary>
    private bool Collides(
        SimContext context, in Body mover, double ax, double az, double bx, double bz, bool arriving = false)
    {
        // Positions, not filters, decide who is looked at: the other side's policy may be the one that matters.
        var reach = mover.Radius + _largestRadius + _boundsGap + 1;
        var area = new SpatialArea(
            Saturate(Math.Floor(Math.Min(ax, bx) - reach)), Saturate(Math.Floor(Math.Min(az, bz) - reach)),
            Saturate(Math.Ceiling(Math.Max(ax, bx) + reach)), Saturate(Math.Ceiling(Math.Max(az, bz) + reach)));
        context.Spatial(_bodies).Query(in area, _others);
        var members = context.Read(_navigation.Members);
        var bodies = context.Read(_bodies);
        var interactions = context.Read(Interactions);
        var bit = 1UL << (mover.Context.Value - 1);
        foreach (var other in _others.Items)
        {
            if (other == mover.Actor || _sweeping.ContainsKey(other) || !members.TryGet(other, out var member) ||
                member.Role != NavigationRole.Actor || member.Contexts != bit)
            {
                continue;
            }

            var body = bodies.Get(other);
            double distance, separation, initial;
            var participates = interactions.TryGet(other, out var interaction);
            if (participates)
            {
                if (!(Matches(mover.Collides, CategoriesOf(in body)) || Matches(interaction.Collides, mover.Categories)))
                {
                    continue;
                }

                double cx = body.Position.X, cz = body.Position.Z;
                separation = mover.Radius + interaction.Radius;
                distance = Geometry2.PointSegment(cx, cz, ax, az, bx, bz);
                initial = arriving ? double.MaxValue : Geometry2.PointSegment(cx, cz, ax, az, ax, az);
            }
            else
            {
                if (!Matches(mover.Collides, CategoriesOf(in body)))
                {
                    continue;
                }

                separation = mover.Radius;
                distance = MaskDistance(in body, mover.PassiveRole, ax, az, bx, bz);
                initial = arriving ? double.MaxValue : MaskDistance(in body, mover.PassiveRole, ax, az, ax, az);
            }

            // Actors that already overlap may only move apart.
            if (distance < separation - 1e-6 && (initial >= separation || distance < initial - 1e-6))
            {
                return true;
            }

            // Inside a mask every distance is zero, so there the depth below its surface must not grow.
            if (!participates && initial <= 0 && distance <= 0 && Deepens(in body, mover.PassiveRole, ax, az, bx, bz))
            {
                return true;
            }
        }

        return false;
    }

    private readonly record struct Body(
        EntityId Actor, int Radius, uint Collides, int PassiveRole, uint Categories, TerrainContextId Context);

    private readonly record struct PathPoint(double X, double Z, double T);
}
