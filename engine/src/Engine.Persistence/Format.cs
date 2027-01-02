using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>Constants of the file, its checksum and the text that describes a stored type.</summary>
internal static class Format
{
    public const long Version = 2;

    /// <summary>The name the entity table is stored under.</summary>
    public const string Entities = "@entities";

    public const string Periodic = "periodic";

    public static long Crc(ReadOnlySpan<byte> data) => ~Add(uint.MaxValue, data);

    /// <summary>The checksum of a record covers where it belongs, so that a moved record is damage too.</summary>
    public static long Crc(int store, int key, ReadOnlySpan<byte> data) =>
        ~Add(BitOperations.Crc32C(BitOperations.Crc32C(uint.MaxValue, (uint)store), (uint)key), data);

    private static uint Add(uint crc, ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            crc = BitOperations.Crc32C(crc, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        foreach (var value in data)
        {
            crc = BitOperations.Crc32C(crc, value);
        }

        return crc;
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

    /// <summary>
    /// The kind and one line for each field, so that a rejected load can name the difference. A value whose
    /// numbers are translated has a line of its type as well.
    /// </summary>
    public static string Layout(StoreShape shape)
    {
        var text = new StringBuilder().Append(shape.Kind);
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

/// <summary>Turns the raw records of one store into those of the file: field by field, without padding.</summary>
internal sealed class RecordEncoder
{
    private readonly StoreShape _shape;
    private readonly string _store;
    private readonly int _world;
    private readonly int[] _queues;

    /// <param name="queues">The file number of each request queue, by its number in the world.</param>
    public RecordEncoder(StoreShape shape, string store, int world, int[] queues)
    {
        _shape = shape;
        _store = store;
        _world = world;
        _queues = queues;
    }

    /// <summary>No encoded record is longer than its raw one: fields do not overlap, and ids get shorter.</summary>
    public int Encode(ReadOnlySpan<byte> raw, Span<byte> into) => _shape.Kind switch
    {
        StoreKind.Component => Values(raw, into, header: 4, repeat: 1),
        StoreKind.Dense or StoreKind.Relationship => Values(raw, into, header: 0, repeat: 1),
        StoreKind.Sequence => Values(raw, into, header: 9, repeat: BinaryPrimitives.ReadInt32LittleEndian(raw[5..])),
        StoreKind.Request => raw[4] == 0 ? Copy(raw, into, 5) : Values(raw, into, header: 13, repeat: 1),
        _ => Copy(raw, into, raw.Length),
    };

    private static int Copy(ReadOnlySpan<byte> raw, Span<byte> into, int length)
    {
        raw[..length].CopyTo(into);
        return length;
    }

    private int Values(ReadOnlySpan<byte> raw, Span<byte> into, int header, int repeat)
    {
        var at = Copy(raw, into, header);
        raw = raw[header..];
        for (var i = 0; i < repeat; i++)
        {
            foreach (var part in _shape.Parts)
            {
                at = Value(part, raw[..part.Size], into, at);
                raw = raw[part.Size..];
            }
        }

        return at;
    }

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
