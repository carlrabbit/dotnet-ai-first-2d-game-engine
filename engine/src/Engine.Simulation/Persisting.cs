using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

// What persistence needs of the stores: which blocks of keys changed, the rows of a block as they are in
// memory, and the entry points that put rows back into a world that has not run. Nothing here touches a file.

internal enum StoreKind
{
    Component,
    Dense,
    Sequence,
    Relationship,
    Request,
    Entities,
}

/// <summary>One value inside a row: its fields, and the composite types it is made of.</summary>
/// <param name="Prefix">Put before the field names, to tell the values of one row apart.</param>
internal sealed record RowPart(string Prefix, FieldLayout[] Fields, NestedType[] Nested, int Size)
{
    public static RowPart Of<T>(string prefix = "")
        where T : unmanaged => new(prefix, ValueSchema<T>.Fields, ValueSchema<T>.Nested, Unsafe.SizeOf<T>());
}

/// <summary>
/// The rows of one store. A raw row is a header of <see cref="HeaderSize"/> bytes, which depends on the kind,
/// followed by the values of the parts as they are in memory; a row of a sequence repeats its one part.
/// </summary>
internal sealed record StoreShape(StoreKind Kind, RowPart[] Parts)
{
    public int HeaderSize => Kind switch
    {
        StoreKind.Component or StoreKind.Relationship => 4, // entity index; slot
        StoreKind.Sequence => 9, // entity index, capacity class, count
        StoreKind.Request => 16, // slot, generation, insertion number or -1 for a free slot
        StoreKind.Entities => 13, // index, current generation, highest issued generation, alive
        _ => 0,
    };
}

/// <summary>Where the raw rows of a block go.</summary>
internal interface IBlockSink
{
    void Write(ReadOnlySpan<byte> bytes);
}

internal static class BlockSinkExtensions
{
    public static void Value<TSink, T>(this TSink sink, in T value)
        where TSink : IBlockSink
        where T : unmanaged => sink.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));
}

public abstract partial class Store
{
    /// <summary>One byte per block of keys, set by every change; null while the world is not persisted.</summary>
    internal byte[]? Dirty;

    /// <summary>A block is the keys that agree above this many bits.</summary>
    internal int BlockShift;

    /// <summary>Keys there is room for.</summary>
    internal abstract int KeyCapacity { get; }

    internal abstract StoreShape Shape { get; }

    /// <summary>Component stores only: whether the entity with this key has a value.</summary>
    internal virtual bool Has(int key) => throw new InvalidOperationException($"'{Name}' is not a component store.");

    /// <summary>Holds nothing, as a scratch store must when a consistent point is closed.</summary>
    internal abstract bool IsEmpty { get; }

    internal int BlockCount(int shift) => (int)(((long)KeyCapacity + (1 << shift) - 1) >> shift);

    internal void MarkChanged(int key)
    {
        if (Dirty is not { } dirty)
        {
            return;
        }

        // Tested first: partitions of a pass share the cache lines of the flags.
        ref var flag = ref dirty[key >> BlockShift];
        if (flag == 0)
        {
            flag = 1;
        }
    }

    /// <summary>Starts tracking with every block changed.</summary>
    internal void Track(int shift)
    {
        BlockShift = shift;
        Dirty = new byte[BlockCount(shift)];
        Dirty.AsSpan().Fill(1);
    }

    internal void Untrack() => Dirty = null;

    /// <summary>Called when the key arrays grew. Blocks without rows need no flag yet.</summary>
    private protected void Grew()
    {
        if (Dirty is { } dirty && BlockCount(BlockShift) is var blocks && blocks > dirty.Length)
        {
            Array.Resize(ref dirty, blocks);
            Dirty = dirty;
        }
    }

    /// <summary>The raw size of the rows of the keys <paramref name="first"/> to <paramref name="end"/>.</summary>
    internal abstract int MeasureBlock(int first, int end, out int rows);

    internal abstract void CopyBlock<TSink>(int first, int end, TSink sink)
        where TSink : IBlockSink;

    /// <summary>
    /// Puts one saved row back, inside the atomic setup scope of a load. <paramref name="raw"/> holds the values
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

    internal override int MeasureBlock(int first, int end, out int rows)
    {
        rows = 0;
        for (var key = first; key < Math.Min(end, _sparse.Length); key++)
        {
            rows += _sparse[key] != 0 ? 1 : 0;
        }

        return rows * (4 + Unsafe.SizeOf<T>());
    }

    internal override void CopyBlock<TSink>(int first, int end, TSink sink)
    {
        for (var key = first; key < Math.Min(end, _sparse.Length); key++)
        {
            var slot = _sparse[key] - 1;
            if (slot >= 0)
            {
                sink.Value(in key);
                sink.Value(in Values[slot]);
            }
        }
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

    internal override int MeasureBlock(int first, int end, out int rows)
    {
        rows = Math.Max(0, Math.Min(end, Values.Length) - first);
        return rows * Unsafe.SizeOf<T>();
    }

    internal override void CopyBlock<TSink>(int first, int end, TSink sink)
    {
        var count = Math.Min(end, Values.Length) - first;
        if (count > 0)
        {
            sink.Write(MemoryMarshal.AsBytes(Values.AsSpan(first, count)));
        }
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

    internal override int MeasureBlock(int first, int end, out int rows)
    {
        rows = 0;
        var bytes = 0;
        for (var key = first; key < Math.Min(end, _descriptors.Length); key++)
        {
            if (!_descriptors[key].Owner.IsNone)
            {
                rows++;
                bytes = checked(bytes + 9 + (_descriptors[key].Count * Unsafe.SizeOf<T>()));
            }
        }

        return bytes;
    }

    internal override void CopyBlock<TSink>(int first, int end, TSink sink)
    {
        for (var key = first; key < Math.Min(end, _descriptors.Length); key++)
        {
            ref readonly var descriptor = ref _descriptors[key];
            if (descriptor.Owner.IsNone)
            {
                continue;
            }

            sink.Value(in key);
            sink.Value((byte)descriptor.Class);
            sink.Value(in descriptor.Count);
            sink.Write(MemoryMarshal.AsBytes(_arenas[descriptor.Class].Span(descriptor.Block)[..descriptor.Count]));
        }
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

    internal override int MeasureBlock(int first, int end, out int rows)
    {
        rows = 0;
        for (var slot = first; slot < Math.Min(end, _used); slot++)
        {
            rows += _slots[slot].Occupied ? 1 : 0;
        }

        return rows * (4 + Unsafe.SizeOf<TSource>() + Unsafe.SizeOf<TTarget>() + Unsafe.SizeOf<TValue>());
    }

    internal override void CopyBlock<TSink>(int first, int end, TSink sink)
    {
        for (var slot = first; slot < Math.Min(end, _used); slot++)
        {
            if (!_slots[slot].Occupied)
            {
                continue;
            }

            sink.Value(in slot);
            sink.Value(in _slots[slot].Source);
            sink.Value(in _slots[slot].Target);
            sink.Value(in Values[slot]);
        }
    }

    // A historical endpoint was alive when the pair was added, not necessarily now.
    internal override void RestoreRow(Frame frame, EntityId owner, int key, long extra, ReadOnlySpan<byte> raw)
    {
        var source = MemoryMarshal.Read<TSource>(raw);
        var target = MemoryMarshal.Read<TTarget>(raw[Unsafe.SizeOf<TSource>()..]);
        var value = MemoryMarshal.Read<TValue>(raw[(Unsafe.SizeOf<TSource>() + Unsafe.SizeOf<TTarget>())..]);
        Insert(frame, source, target, in value);
    }
}

public sealed partial class RequestQueue<TArgs>
{
    private StoreShape? _shape;

    internal override int KeyCapacity => Values.Length;

    internal override StoreShape Shape => _shape ??= new(StoreKind.Request, [RowPart.Of<Request<TArgs>>()]);

    internal override bool IsEmpty => _heapCount == 0;

    internal override int MeasureBlock(int first, int end, out int rows)
    {
        rows = Math.Max(0, Math.Min(end, _used) - first);
        return rows * (16 + Unsafe.SizeOf<Request<TArgs>>());
    }

    // Free slots are rows too: a used handle generation stays used.
    internal override void CopyBlock<TSink>(int first, int end, TSink sink)
    {
        for (var slot = first; slot < Math.Min(end, _used); slot++)
        {
            var pending = _states[slot] != Free;
            sink.Value(in slot);
            sink.Value(in _generations[slot]);
            sink.Value(pending ? _sequences[slot] : -1L);
            sink.Value(pending ? Values[slot] : default);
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
