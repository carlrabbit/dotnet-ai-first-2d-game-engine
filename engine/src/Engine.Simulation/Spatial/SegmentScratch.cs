namespace Engine.Simulation;

/// <summary>
/// Caller-owned working storage and work counters of segment queries: what marks a body already tested. It
/// grows to the largest entity key seen and then allocates nothing. Not to be shared between concurrent
/// queries. Counters accumulate until <see cref="ResetCounters"/>.
/// </summary>
public sealed class SegmentScratch
{
    private int[] _stamps = [];
    private int _epoch;

    /// <summary>Index grid cells looked up.</summary>
    public long CellsVisited { get; internal set; }

    /// <summary>Static index nodes visited.</summary>
    public long NodesVisited { get; internal set; }

    /// <summary>Distinct bodies and static placements considered.</summary>
    public long Candidates { get; internal set; }

    /// <summary>Candidates whose bounds the segment met, so their maps were tested.</summary>
    public long ShapeTests { get; internal set; }

    /// <summary>Queries that walked every body because the segment crossed more cells than that.</summary>
    public long Scans { get; internal set; }

    /// <summary>Bytes held by the deduplication marks.</summary>
    public long ReservedBytes => _stamps.LongLength * sizeof(int);

    public void ResetCounters() => (CellsVisited, NodesVisited, Candidates, ShapeTests, Scans) = (0, 0, 0, 0, 0);

    internal void Begin()
    {
        if (++_epoch == 0)
        {
            Array.Clear(_stamps);
            _epoch = 1;
        }
    }

    /// <summary>False when the key was already marked in this query.</summary>
    internal bool Mark(int key)
    {
        if (key >= _stamps.Length)
        {
            Array.Resize(ref _stamps, Math.Max(key + 1, Math.Max(16, _stamps.Length * 2)));
        }

        if (_stamps[key] == _epoch)
        {
            return false;
        }

        _stamps[key] = _epoch;
        return true;
    }
}
