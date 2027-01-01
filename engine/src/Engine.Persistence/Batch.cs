using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>One block in a batch: its raw rows lie one after another in the buffers.</summary>
internal readonly record struct BlockRecord(Part Part, int Block, int Rows, int Length);

internal readonly record struct NameRow(string List, int Number, string Name, string Fact);

/// <summary>What one transaction of the writer holds. Pooled, so that warmed passes allocate nothing.</summary>
internal sealed class Batch : IBlockSink
{
    public const int BufferSize = 64 * 1024;

    public List<byte[]> Buffers { get; } = [];

    public List<BlockRecord> Records { get; } = [];

    public List<NameRow> Names { get; } = [];

    /// <summary>Bytes written into the buffers.</summary>
    public int Used { get; private set; }

    public long Point { get; set; }

    /// <summary>Whether this batch makes the pending blocks current; then the clock and the schedules are set.</summary>
    public bool Closes { get; set; }

    public long Now { get; set; }

    public byte[] Periodic { get; set; } = [];

    public int PeriodicLength { get; set; }

    public SaveTicket? Save { get; set; }

    public long Room => ((long)Buffers.Count * BufferSize) - Used;

    public void Write(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var space = Buffers[Used / BufferSize].AsSpan(Used % BufferSize);
            var count = Math.Min(space.Length, bytes.Length);
            bytes[..count].CopyTo(space);
            bytes = bytes[count..];
            Used += count;
        }
    }

    public void Read(int offset, Span<byte> into)
    {
        while (!into.IsEmpty)
        {
            var source = Buffers[offset / BufferSize].AsSpan(offset % BufferSize);
            var count = Math.Min(source.Length, into.Length);
            source[..count].CopyTo(into);
            into = into[count..];
            offset += count;
        }
    }

    public void Reset()
    {
        Records.Clear();
        Names.Clear();
        Used = 0;
        Closes = false;
        PeriodicLength = 0;
        Save = null;
    }
}
