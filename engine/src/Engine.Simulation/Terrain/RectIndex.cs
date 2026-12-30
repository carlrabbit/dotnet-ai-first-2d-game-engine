namespace Engine.Simulation;

/// <summary>A half-open X/Z rectangle in centimetres carrying a value of zero or more.</summary>
internal readonly record struct RegionRect(int MinX, int MinZ, int MaxX, int MaxZ, int Value)
{
    public bool Contains(int x, int z) => x >= MinX && x < MaxX && z >= MinZ && z < MaxZ;

    /// <summary>Positive common area.</summary>
    public bool Overlaps(in RegionRect other) =>
        MinX < other.MaxX && other.MinX < MaxX && MinZ < other.MaxZ && other.MinZ < MaxZ;
}

/// <summary>
/// An immutable bounding-box tree over rectangles, built once by median splits. It holds each
/// rectangle once, so memory is linear however large the rectangles are, and queries do not allocate.
/// </summary>
internal sealed class RectIndex
{
    private const int LeafSize = 8;
    private readonly RegionRect[] _rects;
    private readonly Node[] _nodes;

    public RectIndex(RegionRect[] rects)
    {
        _rects = rects;
        var nodes = new List<Node>();
        if (rects.Length > 0)
        {
            Build(nodes, 0, rects.Length);
        }

        _nodes = [.. nodes];
    }

    /// <summary>The value of one rectangle containing the point, or -1.</summary>
    public int Find(int x, int z) => _nodes.Length == 0 ? -1 : Find(0, x, z);

    /// <summary>Whether a rectangle of another value shares area with <paramref name="rect"/>.</summary>
    public bool OverlapsOtherValue(in RegionRect rect) => _nodes.Length != 0 && Overlaps(0, in rect);

    private int Find(int at, int x, int z)
    {
        ref readonly var node = ref _nodes[at];
        if (!node.Bounds.Contains(x, z))
        {
            return -1;
        }

        if (node.Right == 0)
        {
            for (var i = node.Start; i < node.Start + node.Count; i++)
            {
                if (_rects[i].Contains(x, z))
                {
                    return _rects[i].Value;
                }
            }

            return -1;
        }

        var found = Find(at + 1, x, z);
        return found >= 0 ? found : Find(node.Right, x, z);
    }

    private bool Overlaps(int at, in RegionRect rect)
    {
        ref readonly var node = ref _nodes[at];
        if (!node.Bounds.Overlaps(in rect))
        {
            return false;
        }

        // A subtree of one value cannot conflict with a rectangle of that value.
        if (node.Bounds.Value == rect.Value)
        {
            return false;
        }

        if (node.Right == 0)
        {
            for (var i = node.Start; i < node.Start + node.Count; i++)
            {
                if (_rects[i].Value != rect.Value && _rects[i].Overlaps(in rect))
                {
                    return true;
                }
            }

            return false;
        }

        return Overlaps(at + 1, in rect) || Overlaps(node.Right, in rect);
    }

    private void Build(List<Node> nodes, int start, int count)
    {
        var first = _rects[start];
        int minX = first.MinX, minZ = first.MinZ, maxX = first.MaxX, maxZ = first.MaxZ, value = first.Value;
        for (var i = start + 1; i < start + count; i++)
        {
            var r = _rects[i];
            minX = Math.Min(minX, r.MinX);
            minZ = Math.Min(minZ, r.MinZ);
            maxX = Math.Max(maxX, r.MaxX);
            maxZ = Math.Max(maxZ, r.MaxZ);
            value = value == r.Value ? value : -1;
        }

        var at = nodes.Count;
        var bounds = new RegionRect(minX, minZ, maxX, maxZ, value);
        nodes.Add(new Node(bounds, start, count, 0));
        if (count <= LeafSize)
        {
            return;
        }

        var alongX = (long)maxX - minX >= (long)maxZ - minZ;
        _rects.AsSpan(start, count).Sort(alongX
            ? static (a, b) => ((long)a.MinX + a.MaxX).CompareTo((long)b.MinX + b.MaxX)
            : static (a, b) => ((long)a.MinZ + a.MaxZ).CompareTo((long)b.MinZ + b.MaxZ));
        var half = count / 2;
        Build(nodes, start, half);
        nodes[at] = new Node(bounds, start, count, nodes.Count);
        Build(nodes, start + half, count - half);
    }

    private readonly record struct Node(RegionRect Bounds, int Start, int Count, int Right);
}
