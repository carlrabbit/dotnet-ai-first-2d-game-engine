using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>One way out of a component: the component beyond, and the whole stretch they share.</summary>
/// <param name="Component">-1 marks a neighbour that could not be summarized at all.</param>
/// <param name="Gate">Right end then left, leaving, in world coordinates.</param>
internal readonly record struct Exit(Summary Next, int Component, Segment Gate, int Own, int Other);

/// <summary>A component's exits, and every neighbouring leaf they were derived from, connected or not.</summary>
internal sealed record Adjacency(Exit[] Exits, Summary[] Around)
{
    public long Bytes => 96 + (Exits.Length * 64L) + (Around.Length * 16L);
}

/// <summary>
/// The connectivity between components, derived once per component and kept while every leaf it was read from
/// stands. A leaf knows who read it, so discarding it drops exactly those lists; nothing refers to a replaced
/// leaf afterwards.
/// </summary>
public sealed partial class NavigationService
{
    private readonly List<Summary> _around = [];
    private readonly List<Exit> _exits = [];
    private long _adjacenciesBuilt;

    private Adjacency AdjacencyOf(SimContext context, Geometry2D geometry, Summary leaf, int component)
    {
        if (leaf.Adjacency[component] is { } known)
        {
            return known;
        }

        var tree = geometry.Trees[leaf.Context]!;
        var box = leaf.Box;
        var neighbours = new List<Summary>();
        _exits.Clear();
        for (var side = 0; side < 4; side++)
        {
            var own = leaf.Sides[side];
            var alongZ = side < 2;
            var line = side switch { 0 => box.MinX, 1 => box.MaxX, 2 => box.MinZ, _ => box.MaxZ };
            var outward = side is 0 or 2 ? -1 : 1;
            var origin = alongZ ? box.MinZ : box.MinX;
            for (var i = 0; i < own.Length; i++)
            {
                if (own[i].Component != component)
                {
                    continue;
                }

                double lo = origin + own[i].Lo, hi = origin + own[i].Hi;
                double first = Math.Min(line, line + outward), last = Math.Max(line, line + outward);
                _around.Clear();
                Gather(
                    context, geometry, tree, leaf.Context, tree.Root,
                    alongZ ? first : lo, alongZ ? lo : first, alongZ ? last : hi, alongZ ? hi : last, touching: false, _around);
                foreach (var next in _around)
                {
                    if (!neighbours.Contains(next))
                    {
                        neighbours.Add(next);
                        if (next.Failure is not null)
                        {
                            _exits.Add(new Exit(next, -1, default, 0, 0));
                        }
                    }

                    var theirs = next.Sides[side ^ 1];
                    var start = alongZ ? next.Box.MinZ : next.Box.MinX;
                    var k = 0;
                    var count = theirs.Length;
                    while (count > 0)
                    {
                        var half = count / 2;
                        if (start + theirs[k + half].Hi <= lo)
                        {
                            k += half + 1;
                            count -= half + 1;
                        }
                        else
                        {
                            count = half;
                        }
                    }

                    for (; k < theirs.Length && start + theirs[k].Lo < hi; k++)
                    {
                        var a = Math.Max(lo, start + theirs[k].Lo);
                        var b = Math.Min(hi, start + theirs[k].Hi);
                        if (b - a <= 0.01)
                        {
                            continue;
                        }

                        // Right is the low end when leaving east or south, the high end when leaving west or north.
                        var (r, l) = side is 1 or 2 ? (a, b) : (b, a);
                        var gate = alongZ ? new Segment(line, r, line, l) : new Segment(r, line, l, line);
                        _exits.Add(new Exit(next, theirs[k].Component, gate, (side << 24) | i, k));
                    }
                }
            }
        }

        var built = new Adjacency([.. _exits], [.. neighbours]);
        _exits.Clear();
        _around.Clear();
        foreach (var next in built.Around)
        {
            next.Readers.Add(leaf);
        }

        leaf.Adjacency[component] = built;
        _adjacenciesBuilt++;
        _strategicBytes += built.Bytes;
        return built;
    }

    /// <summary>Forgets what a leaf read from its neighbours. Allocates nothing.</summary>
    private void Unlink(Summary leaf)
    {
        var lists = leaf.Adjacency;
        for (var c = 0; c < lists.Length; c++)
        {
            if (lists[c] is not { } adjacency)
            {
                continue;
            }

            foreach (var next in adjacency.Around)
            {
                var at = next.Readers.LastIndexOf(leaf);
                if (at >= 0)
                {
                    next.Readers[at] = next.Readers[^1];
                    next.Readers.RemoveAt(next.Readers.Count - 1);
                }
            }

            _strategicBytes -= adjacency.Bytes;
            lists[c] = null;
        }
    }
}
