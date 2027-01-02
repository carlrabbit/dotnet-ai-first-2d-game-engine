using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Engine.Simulation;

// What persistence needs of the stores: which keys changed, the latest record of a key as it is in memory, and
// the entry points that put records back into a world that has not run. Nothing here touches a file.

internal enum StoreKind
{
    Component,
    Dense,
    Sequence,
    Relationship,
    Request,
    Entities,
}

/// <summary>One value inside a record: its fields, and the composite types it is made of.</summary>
/// <param name="Prefix">Put before the field names, to tell the values of one record apart.</param>
internal sealed record RowPart(string Prefix, FieldLayout[] Fields, NestedType[] Nested, int Size)
{
    public static RowPart Of<T>(string prefix = "")
        where T : unmanaged => new(prefix, ValueSchema<T>.Fields, ValueSchema<T>.Nested, Unsafe.SizeOf<T>());
}

/// <summary>
/// The records of one store. A raw record is a header that depends on the kind, followed by the values of the
/// parts as they are in memory:
/// component: owner generation (4) and the value; dense: the value;
/// sequence: owner generation (4), capacity class (1), count (4) and the elements;
/// relationship: source, target and value;
/// request: issued generation (4), pending (1) and, when pending, the insertion number (8) and the request;
/// entity table: current generation (4), highest issued generation (4), alive (1).
/// </summary>
internal sealed record StoreShape(StoreKind Kind, RowPart[] Parts);

/// <summary>Buffers of one size that captures share, so that a large capture never copies itself to grow.</summary>
internal sealed class SegmentPool(int segmentSize)
{
    private readonly Stack<byte[]> _free = new();

    public int SegmentSize => segmentSize;

    /// <summary>Segments made and not dropped, whether free or in use.</summary>
    public int Made { get; private set; }

    public int Free => _free.Count;

    public byte[] Rent()
    {
        if (_free.TryPop(out var segment))
        {
            return segment;
        }

        segment = GC.AllocateUninitializedArray<byte>(segmentSize);
        Made++;
        return segment;
    }

    public void Return(byte[] segment) => _free.Push(segment);

    /// <summary>Makes sure that this many segments exist, so that a capture need not make them.</summary>
    public void Prepare(int count)
    {
        while (Made < count)
        {
            _free.Push(GC.AllocateUninitializedArray<byte>(segmentSize));
            Made++;
        }
    }

    /// <summary>Drops free segments until at most this many are left in all.</summary>
    public void Trim(int keep)
    {
        var dropped = false;
        while (Made > keep && _free.TryPop(out _))
        {
            Made--;
            dropped = true;
        }

        if (dropped)
        {
            _free.TrimExcess();
        }
    }
}

/// <summary>
/// Records one after another: key, length (-1 for a deletion) and that many bytes. A record may span segments.
/// </summary>
internal sealed class SegmentBuffer(SegmentPool pool)
{
    private readonly List<byte[]> _segments = [];
    private byte[] _current = [];
    private int _at;

    public long Length { get; private set; }

    public int Segments => _segments.Count;

    // Reading.
    private long _read;

    /// <summary>Starts a record; its <paramref name="length"/> bytes follow.</summary>
    public void Record(int key, int length)
    {
        Value(in key);
        Value(in length);
    }

    public void Delete(int key) => Record(key, -1);

    public void Value<T>(in T value)
        where T : unmanaged
    {
        if (_current.Length - _at >= Unsafe.SizeOf<T>())
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_current), _at), value);
            _at += Unsafe.SizeOf<T>();
            Length += Unsafe.SizeOf<T>();
        }
        else
        {
            Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));
        }
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        Length += bytes.Length;
        while (!bytes.IsEmpty)
        {
            if (_at == _current.Length)
            {
                // Listed before it is used: a failure to grow the list leaves the buffer as it was.
                var segment = pool.Rent();
                _segments.Add(segment);
                (_current, _at) = (segment, 0);
            }

            var count = Math.Min(_current.Length - _at, bytes.Length);
            bytes[..count].CopyTo(_current.AsSpan(_at));
            bytes = bytes[count..];
            _at += count;
        }
    }

    public void Rewind() => _read = 0;

    /// <summary>The next bytes, in place when they lie in one segment and otherwise gathered in the scratch.</summary>
    public ReadOnlySpan<byte> Take(int count, Span<byte> scratch)
    {
        var size = pool.SegmentSize;
        var offset = (int)(_read % size);
        if (count <= size - offset && count != 0)
        {
            var direct = _segments[(int)(_read / size)].AsSpan(offset, count);
            _read += count;
            return direct;
        }

        var into = scratch[..count];
        while (!into.IsEmpty)
        {
            offset = (int)(_read % size);
            var part = Math.Min(size - offset, into.Length);
            _segments[(int)(_read / size)].AsSpan(offset, part).CopyTo(into);
            into = into[part..];
            _read += part;
        }

        return scratch[..count];
    }

    public int TakeInt32()
    {
        Span<byte> scratch = stackalloc byte[4];
        return MemoryMarshal.Read<int>(Take(4, scratch));
    }

    /// <summary>Gives the segments back to the pool.</summary>
    public void Clear()
    {
        foreach (var segment in _segments)
        {
            pool.Return(segment);
        }

        _segments.Clear();
        (_current, _at, _read, Length) = ([], 0, 0, 0);
    }
}

/// <summary>Finds the flagged keys of a store.</summary>
internal static class DirtyFlags
{
    /// <summary>The first flagged key at or after <paramref name="from"/> with the mask of the 32 keys there.</summary>
    public static bool Next(byte[] flags, ref int from, out uint mask)
    {
        ref var first = ref MemoryMarshal.GetArrayDataReference(flags);
        for (; from <= flags.Length - Vector256<byte>.Count; from += Vector256<byte>.Count)
        {
            var block = Vector256.LoadUnsafe(ref first, (nuint)from);
            if (block != Vector256<byte>.Zero)
            {
                mask = ~Vector256.Equals(block, Vector256<byte>.Zero).ExtractMostSignificantBits();
                return true;
            }
        }

        mask = 0;
        for (var i = from; i < flags.Length; i++)
        {
            mask |= flags[i] != 0 ? 1u << (i - from) : 0;
        }

        return mask != 0;
    }

    /// <summary>Flags the key of each of the next records of the buffer again.</summary>
    public static void Restore(byte[] flags, SegmentBuffer buffer, int records, Span<byte> scratch)
    {
        for (var i = 0; i < records; i++)
        {
            flags[buffer.TakeInt32()] = 1;
            var length = buffer.TakeInt32();
            while (length > 0)
            {
                var part = Math.Min(length, scratch.Length);
                buffer.Take(part, scratch);
                length -= part;
            }
        }
    }
}

public abstract partial class Store
{
    /// <summary>One byte per key, set by every change; null while the store is not persisted.</summary>
    internal byte[]? Dirty;

    /// <summary>Keys there is room for.</summary>
    internal abstract int KeyCapacity { get; }

    internal abstract StoreShape Shape { get; }

    /// <summary>Component stores only: whether the entity with this key has a value.</summary>
    internal virtual bool Has(int key) => throw new InvalidOperationException($"'{Name}' is not a component store.");

    /// <summary>Holds nothing, as a scratch store must when a consistent point is captured.</summary>
    internal abstract bool IsEmpty { get; }

    internal void MarkChanged(int key)
    {
        if (Dirty is not { } dirty)
        {
            return;
        }

        // Tested first: partitions of a pass share the cache lines of the flags. Distinct keys are distinct bytes.
        ref var flag = ref dirty[key];
        if (flag == 0)
        {
            flag = 1;
        }
    }

    /// <summary>Starts tracking with every existing record flagged.</summary>
    internal void Track()
    {
        var dirty = new byte[KeyCapacity];
        MarkExisting(dirty);
        Dirty = dirty;
    }

    internal void Untrack() => Dirty = null;

    private protected abstract void MarkExisting(Span<byte> flags);

    /// <summary>Appends the latest record of one key, or its deletion.</summary>
    private protected abstract void CaptureRecord(int key, SegmentBuffer into);

    /// <summary>Appends a record for every flagged key, in key order, and returns how many. Flags are kept.</summary>
    internal int CaptureDirty(SegmentBuffer into)
    {
        if (Dirty is not { } dirty)
        {
            return 0;
        }

        var records = 0;
        for (var from = 0; DirtyFlags.Next(dirty, ref from, out var mask); from += 32)
        {
            for (; mask != 0; mask &= mask - 1)
            {
                CaptureRecord(from + BitOperations.TrailingZeroCount(mask), into);
                records++;
            }
        }

        return records;
    }

    /// <summary>Called when the key arrays grew. New keys have no record yet.</summary>
    private protected void Grew()
    {
        if (Dirty is { } dirty && KeyCapacity > dirty.Length)
        {
            Array.Resize(ref dirty, KeyCapacity);
            Dirty = dirty;
        }
    }

    /// <summary>
    /// Puts one saved record back, inside the atomic setup scope of a load. <paramref name="raw"/> holds the values
    /// after the header; <paramref name="extra"/> is the capacity class of a sequence or the insertion number of
    /// a request.
    /// </summary>
    internal abstract void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw);
}

public sealed partial class ComponentStore<T>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => _sparse.Length;

    internal override StoreShape Shape => _shape ??= new(StoreKind.Component, [RowPart.Of<T>()]);

    internal override bool IsEmpty => _count == 0;

    internal override bool Has(int key) => SlotOf(key) >= 0;

    private protected override void MarkExisting(Span<byte> flags)
    {
        for (var slot = 0; slot < _count; slot++)
        {
            flags[_owners[slot].Index] = 1;
        }
    }

    private protected override void CaptureRecord(int key, SegmentBuffer into)
    {
        var slot = _sparse[key] - 1;
        if (slot < 0)
        {
            into.Delete(key);
            return;
        }

        into.Record(key, 4 + Unsafe.SizeOf<T>());
        into.Value(_owners[slot].Generation);
        into.Value(in Values[slot]);
    }

    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw) =>
        frame.Add(this, Unrestricted, owner, MemoryMarshal.Read<T>(raw));
}

public sealed partial class DenseStore<TAddress, T>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => Values.Length;

    internal override StoreShape Shape => _shape ??= new(StoreKind.Dense, [RowPart.Of<T>()]);

    internal override bool IsEmpty => !MemoryMarshal.AsBytes(Values.AsSpan()).ContainsAnyExcept((byte)0);

    private protected override void MarkExisting(Span<byte> flags) => flags.Fill(1);

    private protected override void CaptureRecord(int key, SegmentBuffer into)
    {
        into.Record(key, Unsafe.SizeOf<T>());
        into.Value(in Values[key]);
    }

    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw) =>
        Write(frame, key, key, MemoryMarshal.Read<T>(raw));
}

public sealed partial class SequenceStore<T>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => _descriptors.Length;

    internal override StoreShape Shape => _shape ??= new(StoreKind.Sequence, [RowPart.Of<T>()]);

    internal override bool IsEmpty => _inUse == 0;

    internal static int CapacityClasses => Classes;

    private protected override void MarkExisting(Span<byte> flags)
    {
        for (var key = 0; key < _descriptors.Length; key++)
        {
            flags[key] = _descriptors[key].Owner.IsNone ? (byte)0 : (byte)1;
        }
    }

    private protected override void CaptureRecord(int key, SegmentBuffer into)
    {
        ref readonly var descriptor = ref _descriptors[key];
        if (descriptor.Owner.IsNone)
        {
            into.Delete(key);
            return;
        }

        var items = MemoryMarshal.AsBytes(Items(in descriptor));
        into.Record(key, checked(9 + items.Length));
        into.Value(descriptor.Owner.Generation);
        into.Value((byte)descriptor.Class);
        into.Value(in descriptor.Count);
        into.Write(items);
    }

    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw)
    {
        var size = checked((int)extra);
        var items = MemoryMarshal.Cast<byte, T>(raw);
        if ((uint)size >= Classes || items.Length > CapacityOf(size))
        {
            throw new SimulationException("sequence.capacity", $"'{Name}' cannot hold the saved sequence.");
        }

        Attach(frame.SequenceJournalFor(this), owner, CapacityOf(size));
        ref var descriptor = ref _descriptors[owner.Index];
        descriptor.Count = items.Length;
        items.CopyTo(_arenas[size].Span(descriptor.Block));
    }
}

public sealed partial class RelationshipStore<TSource, TTarget, TValue>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => _slots.Length;

    internal override StoreShape Shape => _shape ??= new(
        StoreKind.Relationship,
        [RowPart.Of<TSource>("source."), RowPart.Of<TTarget>("target."), RowPart.Of<TValue>()]);

    internal override bool IsEmpty => _count == 0;

    private protected override void MarkExisting(Span<byte> flags)
    {
        for (var slot = 0; slot < _used; slot++)
        {
            flags[slot] = _slots[slot].Occupied ? (byte)1 : (byte)0;
        }
    }

    private protected override void CaptureRecord(int key, SegmentBuffer into)
    {
        if (!_slots[key].Occupied)
        {
            into.Delete(key);
            return;
        }

        into.Record(key, Unsafe.SizeOf<TSource>() + Unsafe.SizeOf<TTarget>() + Unsafe.SizeOf<TValue>());
        into.Value(in _slots[key].Source);
        into.Value(in _slots[key].Target);
        into.Value(in Values[key]);
    }

    // A historical endpoint was alive when the pair was added, not necessarily now.
    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw)
    {
        var source = MemoryMarshal.Read<TSource>(raw);
        var target = MemoryMarshal.Read<TTarget>(raw[Unsafe.SizeOf<TSource>()..]);
        var value = MemoryMarshal.Read<TValue>(raw[(Unsafe.SizeOf<TSource>() + Unsafe.SizeOf<TTarget>())..]);
        if (_pairs.ContainsKey(new Pair(source, target)))
        {
            throw new SimulationException("relationship.duplicate", $"'{Name}' holds a saved pair twice.");
        }

        Insert(frame, source, target, in value);
    }
}

public sealed partial class RequestQueue<TArgs>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => Values.Length;

    internal override StoreShape Shape => _shape ??= new(StoreKind.Request, [RowPart.Of<Request<TArgs>>()]);

    internal override bool IsEmpty => _heapCount == 0;

    private protected override void MarkExisting(Span<byte> flags) => flags[.._used].Fill(1);

    // A free slot is a record too: a used handle generation stays used.
    private protected override void CaptureRecord(int key, SegmentBuffer into)
    {
        var pending = _states[key] != Free;
        into.Record(key, pending ? 13 + Unsafe.SizeOf<Request<TArgs>>() : 5);
        into.Value(in _generations[key]);
        into.Value(pending ? (byte)1 : (byte)0);
        if (pending)
        {
            into.Value(in _sequences[key]);
            into.Value(in Values[key]);
        }
    }

    /// <summary>
    /// A handle for a saved request, before any value is written. One that is not <paramref name="live"/> never
    /// names a request, and differs from every other.
    /// </summary>
    internal override RequestHandle RestoreSlot(bool live)
    {
        var slot = ReserveSlot();
        var handle = Allocate(slot);
        if (!live)
        {
            Release(slot);
        }

        return handle;
    }

    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw)
    {
        var request = MemoryMarshal.Read<Request<TArgs>>(raw);
        frame.RequestJournalFor(this).Touch(key);
        Insert(key, in request, wave: 0, extra);
        _nextSequence = Math.Max(_nextSequence, extra + 1);
    }
}
