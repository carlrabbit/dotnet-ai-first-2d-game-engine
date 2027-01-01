using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>
/// The authoritative content of a world as text that does not depend on the identities it has: entities by their
/// order among the live ones, requests by what they are. Two worlds with the same dump hold the same state.
/// </summary>
internal sealed class WorldDump
{
    private sealed class Sink : IBlockSink
    {
        public readonly List<byte> Bytes = [];

        public void Write(ReadOnlySpan<byte> bytes) => Bytes.AddRange(bytes);
    }

    private readonly SimulationWorld _world;
    private readonly Dictionary<int, int> _ordinals = [];
    private readonly Dictionary<(int Queue, int Slot, uint Generation), string> _requests = [];

    private WorldDump(SimulationWorld world)
    {
        _world = world;
        for (var index = 0; index < world.Entities.KeyBound; index++)
        {
            if (world.Entities.IsAlive(world.Entities.Current(index)))
            {
                _ordinals.Add(index, _ordinals.Count);
            }
        }
    }

    /// <param name="ignore">Fields that a load resets, as <c>store/field</c> or <c>store/prefix.</c>.</param>
    public static string Of(SimulationCoordinator clock, params string[] ignore)
    {
        var dump = new WorldDump(clock.World);
        var text = new StringBuilder();
        text.Append("now ").Append(clock.Now.Ticks).Append('\n');
        text.Append("entities ").Append(dump._ordinals.Count).Append('\n');
        foreach (var source in clock.Sources.OfType<PeriodicSystem>().OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            text.Append("periodic ").Append(source.Name).Append(' ').Append(source.NextDue.Ticks).Append(' ')
                .Append(source.LastSuccess.Ticks).Append('\n');
        }

        var queues = clock.World.Stores.Where(s => s.Shape.Kind == StoreKind.Request).ToArray();
        foreach (var queue in queues)
        {
            dump.Rows(queue, ignore);
        }

        foreach (var store in clock.World.Stores.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            var rows = dump.Rows(store, ignore);
            rows.Sort(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                text.Append(store.Name).Append(": ").Append(row).Append('\n');
            }
        }

        return text.ToString();
    }

    private List<string> Rows(Store store, string[] ignore)
    {
        var shape = store.Shape;
        var sink = new Sink();
        var end = store.KeyCapacity;
        store.MeasureBlock(0, end, out var count);
        store.CopyBlock(0, end, sink);
        ReadOnlySpan<byte> raw = CollectionsMarshal.AsSpan(sink.Bytes);
        List<string> rows = [];
        for (var row = 0; row < count; row++)
        {
            var head = raw[..shape.HeaderSize];
            raw = raw[shape.HeaderSize..];
            var text = new StringBuilder();
            var items = 1;
            switch (shape.Kind)
            {
                case StoreKind.Component:
                    text.Append('#').Append(_ordinals[BinaryPrimitives.ReadInt32LittleEndian(head)]).Append(' ');
                    break;
                case StoreKind.Sequence:
                    items = BinaryPrimitives.ReadInt32LittleEndian(head[5..]);
                    text.Append('#').Append(_ordinals[BinaryPrimitives.ReadInt32LittleEndian(head)])
                        .Append(" class ").Append(head[4]).Append(" count ").Append(items).Append(' ');
                    break;
                case StoreKind.Dense:
                    text.Append('[').Append(row).Append("] ");
                    break;
            }

            var free = shape.Kind == StoreKind.Request && BinaryPrimitives.ReadInt64LittleEndian(head[8..]) < 0;
            for (var item = 0; item < items; item++)
            {
                foreach (var part in shape.Parts)
                {
                    Fields(store, part, raw[..part.Size], text, ignore);
                    raw = raw[part.Size..];
                }
            }

            if (free)
            {
                continue;
            }

            if (shape.Kind == StoreKind.Request)
            {
                _requests[(store.Id, BinaryPrimitives.ReadInt32LittleEndian(head), BinaryPrimitives.ReadUInt32LittleEndian(head[4..]))] =
                    $"{store.Name}({text})";
            }

            rows.Add(text.ToString());
        }

        return rows;
    }

    private void Fields(Store store, RowPart part, ReadOnlySpan<byte> value, StringBuilder text, string[] ignore)
    {
        foreach (var field in part.Fields)
        {
            var name = part.Prefix + field.Name;
            var path = $"{store.Name}/{name}";
            // Catalogs and terrain contents are numbered per process.
            if (name.EndsWith("Catalog", StringComparison.Ordinal) || name.EndsWith("Context.Owner", StringComparison.Ordinal) ||
                ignore.Any(i => path == i || (i.EndsWith('.') && path.StartsWith(i, StringComparison.Ordinal))))
            {
                continue;
            }

            var bytes = value.Slice(field.Offset, field.Size);
            text.Append(name).Append('=');
            if (field.ValueType == typeof(EntityId))
            {
                var id = MemoryMarshal.Read<EntityId>(bytes);
                text.Append(id.IsNone ? "-" : _world.Entities.IsAlive(id) ? $"#{_ordinals[id.Index]}" : "dead");
            }
            else if (field.ValueType == typeof(RequestHandle))
            {
                var handle = MemoryMarshal.Read<RequestHandle>(bytes);
                text.Append(handle.IsNone
                    ? "-"
                    : _requests.GetValueOrDefault((handle.Queue, handle.Slot, handle.Generation), "dead"));
            }
            else
            {
                text.Append(Convert.ToHexString(bytes));
            }

            text.Append(';');
        }
    }
}
