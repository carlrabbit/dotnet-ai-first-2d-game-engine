using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>The records of one store in a capture.</summary>
internal readonly record struct StoreRun(Part Part, int Records);

internal readonly record struct NameRow(string List, int Number, string Name, string Fact);

/// <summary>
/// Everything one point holds that changed since the last: detached copies only. There is one per session; the
/// host fills it, hands it to the writer and takes it back with the outcome.
/// </summary>
internal sealed class CaptureBatch(SegmentPool pool)
{
    public SegmentBuffer Records { get; } = new(pool);

    public List<StoreRun> Runs { get; } = [];

    public List<NameRow> Names { get; } = [];

    public byte[] Periodic { get; set; } = [];

    public int PeriodicLength { get; set; }

    public long Point { get; set; }

    public long Now { get; set; }

    /// <summary>False for a save of a point that is already committed and still is the whole state.</summary>
    public bool Writes { get; set; }

    public SaveTicket? Save { get; set; }

    public int RecordCount
    {
        get
        {
            var count = 0;
            foreach (var run in Runs)
            {
                count += run.Records;
            }

            return count;
        }
    }

    public void Reset()
    {
        Records.Clear();
        Runs.Clear();
        Names.Clear();
        (PeriodicLength, Point, Now, Writes, Save) = (0, 0, 0, false, null);
    }
}
