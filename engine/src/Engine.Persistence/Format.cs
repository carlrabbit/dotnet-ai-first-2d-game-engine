using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>Constants of the file, its checksum and the text that describes a stored type.</summary>
internal static class Format
{
    public const long Version = 1;

    /// <summary>The name the entity table is stored under.</summary>
    public const string Entities = "@entities";

    public const string Periodic = "periodic";

    private const int LargestShift = 12;
    private const int BlockBytes = 16 * 1024;
    private const int SequenceShift = 5;

    public static long Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        while (data.Length >= 8)
        {
            crc = BitOperations.Crc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        foreach (var value in data)
        {
            crc = BitOperations.Crc32C(crc, value);
        }

        return ~crc;
    }

    /// <summary>The bytes of one field in the file: ids leave out the number of their world.</summary>
    public static int EncodedSize(FieldLayout field) =>
        field.ValueType == typeof(EntityId) ? 8 : field.ValueType == typeof(RequestHandle) ? 12 : field.Size;

    public static int EncodedSize(RowPart part)
    {
        var size = 0;
        foreach (var field in part.Fields)
        {
            size += EncodedSize(field);
        }

        return size;
    }

    public static int EncodedRowSize(StoreShape shape)
    {
        var size = shape.HeaderSize;
        foreach (var part in shape.Parts)
        {
            size += EncodedSize(part);
        }

        return size;
    }

    /// <summary>The largest shift, up to 12, at which a full block is at most 16 KB; sequences vary in length.</summary>
    public static int BlockShift(StoreShape shape)
    {
        if (shape.Kind == StoreKind.Sequence)
        {
            return SequenceShift;
        }

        var row = Math.Max(1, EncodedRowSize(shape));
        var shift = LargestShift;
        while (shift > 0 && ((long)row << shift) > BlockBytes)
        {
            shift--;
        }

        return shift;
    }

    /// <summary>
    /// The block size and one line for each field, so that a rejected load can name the difference. A value whose
    /// numbers are translated has a line of its type as well.
    /// </summary>
    public static string Layout(StoreShape shape, int shift)
    {
        // The size of a row lets a load skip the rows of a store it no longer has.
        var text = new StringBuilder().Append("shift ").Append(shift).Append(" row ").Append(EncodedRowSize(shape));
        foreach (var part in shape.Parts)
        {
            foreach (var field in part.Fields)
            {
                text.Append('\n').Append(part.Prefix).Append(field.Name).Append('\t').Append(SaveNames.Of(field.ValueType));
                if (field.ValueType.IsEnum)
                {
                    text.Append('\t').AppendJoin(',', Enum.GetNames(field.ValueType).Select(name =>
                        $"{name}={Convert.ChangeType(Enum.Parse(field.ValueType, name), Enum.GetUnderlyingType(field.ValueType), null)}"));
                }
            }

            foreach (var nested in part.Nested)
            {
                if (nested.Type.IsAssignableTo(typeof(ISaveTranslated)))
                {
                    // Named by its first field; offsets may move with padding.
                    var first = Array.FindIndex(part.Fields, f => f.Offset >= nested.Offset);
                    text.Append("\n@").Append(part.Prefix).Append(first).Append('\t').Append(SaveNames.Of(nested.Type));
                }
            }
        }

        return text.ToString();
    }

    /// <summary>The block shift and the encoded row size of a saved layout.</summary>
    public static (int Shift, int Row) Head(string layout)
    {
        var words = layout.Split('\n')[0].Split(' ');
        return (int.Parse(words[1], CultureInfo.InvariantCulture), int.Parse(words[3], CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Whether rows written with the saved layout can be read with the current one: the same fields, and every
    /// saved enum member still has its number.
    /// </summary>
    public static bool Compatible(string saved, string current)
    {
        var a = saved.Split('\n');
        var b = current.Split('\n');
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 1; i < a.Length; i++)
        {
            var was = a[i].Split('\t');
            var now = b[i].Split('\t');
            if (was.Length != now.Length || was[0] != now[0] || was[1] != now[1])
            {
                return false;
            }

            if (was.Length == 3 && was[2].Split(',').Except(now[2].Split(','), StringComparer.Ordinal).Any())
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>A stored id belongs to another world, which nothing can translate.</summary>
internal sealed class ForeignIdentityException(string store, string field)
    : Exception($"'{store}.{field}' holds an id of another world.")
{
    public string Store { get; } = store;
}

/// <summary>Turns the raw rows of one store into the rows of the file: field by field, without padding.</summary>
internal sealed class RowEncoder
{
    private readonly StoreShape _shape;
    private readonly string _store;
    private readonly int _world;
    private readonly int[] _queues;

    /// <param name="queues">The file number of each request queue, by its number in the world.</param>
    public RowEncoder(StoreShape shape, string store, int world, int[] queues)
    {
        _shape = shape;
        _store = store;
        _world = world;
        _queues = queues;
    }

    /// <summary>An upper bound of the encoded block of a raw one.</summary>
    public static int Bound(int rawBytes) => checked(4 + rawBytes);

    /// <summary>The count of rows and the rows; returns the number of bytes.</summary>
    public int Encode(ReadOnlySpan<byte> raw, int rows, Span<byte> into)
    {
        BinaryPrimitives.WriteInt32LittleEndian(into, rows);
        var at = 4;
        var header = _shape.HeaderSize;
        for (var row = 0; row < rows; row++)
        {
            var head = raw[..header];
            head.CopyTo(into[at..]);
            raw = raw[header..];
            at += header;
            if (_shape.Kind == StoreKind.Sequence)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(head[5..]);
                var part = _shape.Parts[0];
                for (var i = 0; i < count; i++)
                {
                    at = Value(part, raw[..part.Size], into, at);
                    raw = raw[part.Size..];
                }
            }
            else
            {
                foreach (var part in _shape.Parts)
                {
                    at = Value(part, raw[..part.Size], into, at);
                    raw = raw[part.Size..];
                }
            }
        }

        return at;
    }

    // No encoded row is longer than its raw one: fields do not overlap, and ids get shorter.
    private int Value(RowPart part, ReadOnlySpan<byte> value, Span<byte> into, int at)
    {
        foreach (var field in part.Fields)
        {
            var bytes = value.Slice(field.Offset, field.Size);
            if (field.ValueType == typeof(EntityId))
            {
                var id = MemoryMarshal.Read<EntityId>(bytes);
                if (!id.IsNone && id.World != _world)
                {
                    throw new ForeignIdentityException(_store, part.Prefix + field.Name);
                }

                BinaryPrimitives.WriteInt32LittleEndian(into[at..], id.IsNone ? 0 : id.Index);
                BinaryPrimitives.WriteUInt32LittleEndian(into[(at + 4)..], id.Generation);
                at += 8;
            }
            else if (field.ValueType == typeof(RequestHandle))
            {
                var handle = MemoryMarshal.Read<RequestHandle>(bytes);
                var queue = 0;
                if (!handle.IsNone)
                {
                    queue = handle.World == _world && (uint)handle.Queue < (uint)_queues.Length ? _queues[handle.Queue] : 0;
                    if (queue == 0)
                    {
                        throw new ForeignIdentityException(_store, part.Prefix + field.Name);
                    }
                }

                BinaryPrimitives.WriteInt32LittleEndian(into[at..], handle.IsNone ? 0 : handle.Slot);
                BinaryPrimitives.WriteUInt32LittleEndian(into[(at + 4)..], handle.Generation);
                BinaryPrimitives.WriteInt32LittleEndian(into[(at + 8)..], queue);
                at += 12;
            }
            else
            {
                bytes.CopyTo(into[at..]);
                at += field.Size;
            }
        }

        return at;
    }
}
