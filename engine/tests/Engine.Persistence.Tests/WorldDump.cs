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

    // Every existing record of a store, read through the capture of persistence with flags of its own.
    private static List<(int Key, byte[] Record)> Records(Store store)
    {
        var buffer = new SegmentBuffer(new SegmentPool(4096));
        var kept = store.Dirty;
        store.Track();
        var count = store.CaptureDirty(buffer);
        store.Dirty = kept;
        buffer.Rewind();
        List<(int, byte[])> records = [];
        for (var i = 0; i < count; i++)
        {
            var key = buffer.TakeInt32();
            var length = buffer.TakeInt32();
            records.Add((key, buffer.Take(length, new byte[length]).ToArray()));
        }

        return records;
    }

    private List<string> Rows(Store store, string[] ignore)
    {
        var shape = store.Shape;
        List<string> rows = [];
        foreach (var (key, record) in Records(store))
        {
            ReadOnlySpan<byte> raw = record;
            var text = new StringBuilder();
            var items = 1;
            var free = false;
            switch (shape.Kind)
            {
                case StoreKind.Component:
                    text.Append('#').Append(_ordinals[key]).Append(' ');
                    raw = raw[4..];
                    break;
                case StoreKind.Sequence:
                    items = BinaryPrimitives.ReadInt32LittleEndian(raw[5..]);
                    text.Append('#').Append(_ordinals[key])
                        .Append(" class ").Append(raw[4]).Append(" count ").Append(items).Append(' ');
                    raw = raw[9..];
                    break;
                case StoreKind.Dense:
                    text.Append('[').Append(key).Append("] ");
                    break;
                case StoreKind.Request:
                    free = raw[4] == 0;
                    break;
            }

            var generation = shape.Kind == StoreKind.Request ? BinaryPrimitives.ReadUInt32LittleEndian(raw) : 0;
            if (free)
            {
                continue;
            }

            if (shape.Kind == StoreKind.Request)
            {
                raw = raw[13..];
            }

            for (var item = 0; item < items; item++)
            {
                foreach (var part in shape.Parts)
                {
                    Fields(store, part, raw[..part.Size], text, ignore);
                    raw = raw[part.Size..];
                }
            }

            if (shape.Kind == StoreKind.Request)
            {
                _requests[(store.Id, key, generation)] = $"{store.Name}({text})";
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
