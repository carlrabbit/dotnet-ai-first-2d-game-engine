using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Engine.Simulation;

// The prototype under investigation: coalesced dirty keys, and their capture into independent buffers.

public enum Tracking
{
    None,

    /// <summary>A flag per key and an appended list of the flagged keys. Capture costs O(dirty).</summary>
    List,

    /// <summary>A flag per key only. Capture scans all flags, so it costs O(capacity + dirty).</summary>
    Flags,
}

internal interface IKeyVisitor
{
    void Visit(int key);
}

internal sealed class DirtyKeys
{
    private byte[] _flags;
    private int[]? _list;
    private int _count;

    public DirtyKeys(Tracking kind, int capacity)
    {
        _flags = new byte[capacity];
        // Sized to the capacity up front: partitions of a pass append concurrently, so it cannot grow in Mark.
        _list = kind == Tracking.List ? new int[capacity] : null;
    }

    public long RetainedBytes => _flags.Length + (_list is null ? 0 : 4L * _list.Length);

    /// <summary>Distinct partitions write distinct keys, hence distinct flag bytes; only the list is shared.</summary>
    public void Mark(int key)
    {
        ref var flag = ref _flags[key];
        if (flag != 0)
        {
            return;
        }

        flag = 1;
        if (_list is { } list)
        {
            list[Interlocked.Increment(ref _count) - 1] = key;
        }
    }

    public void Resize(int capacity)
    {
        if (capacity > _flags.Length)
        {
            Array.Resize(ref _flags, capacity);
            if (_list is not null)
            {
                Array.Resize(ref _list, capacity);
            }
        }
    }

    public void Clear()
    {
        _flags.AsSpan().Clear();
        _count = 0;
    }

    /// <summary>Unmarks exactly these keys, in O(keys): the benchmark baseline that mirrors <see cref="Mark"/>.</summary>
    public void Forget(int[] keys)
    {
        foreach (var key in keys)
        {
            _flags[key] = 0;
        }

        _count = 0;
    }

    /// <summary>Visits every dirty key once and leaves the set empty: discovery and rotation in one pass.</summary>
    public void Drain<TVisitor>(ref TVisitor visitor)
        where TVisitor : struct, IKeyVisitor, allows ref struct
    {
        var flags = _flags;
        if (_list is { } list)
        {
            var count = _count;
            for (var i = 0; i < count; i++)
            {
                var key = list[i];
                flags[key] = 0;
                visitor.Visit(key);
            }

            _count = 0;
            return;
        }

        ref var origin = ref MemoryMarshal.GetArrayDataReference(flags);
        var index = 0;
        for (; index <= flags.Length - Vector256<byte>.Count; index += Vector256<byte>.Count)
        {
            var chunk = Vector256.LoadUnsafe(ref origin, (nuint)index);
            var set = ~Vector256.Equals(chunk, Vector256<byte>.Zero).ExtractMostSignificantBits();
            if (set == 0)
            {
                continue;
            }

            Vector256<byte>.Zero.StoreUnsafe(ref origin, (nuint)index);
            do
            {
                visitor.Visit(index + BitOperations.TrailingZeroCount(set));
                set &= set - 1;
            }
            while (set != 0);
        }

        for (; index < flags.Length; index++)
        {
            if (flags[index] != 0)
            {
                flags[index] = 0;
                visitor.Visit(index);
            }
        }
    }
}

/// <summary>
/// An independent, reusable copy of what changed. Per record: key (4), generation (4) and kind (1) for a
/// component; key (4) for a dense cell; key, generation, kind and count (13) for a sequence. Values follow
/// as they are in memory. A store header is not written: it would be a few bytes per capture.
/// </summary>
internal sealed class CaptureBuffer
{
    private byte[] _bytes = [];

    public int Length { get; private set; }

    public int Records { get; set; }

    public int Tombstones { get; set; }

    public long Payload { get; set; }

    public int Capacity => _bytes.Length;

    public ReadOnlySpan<byte> Bytes => _bytes.AsSpan(0, Length);

    public void Reset()
    {
        Length = 0;
        Records = 0;
        Tombstones = 0;
        Payload = 0;
    }

    public void Release()
    {
        Reset();
        _bytes = [];
    }

    public ref byte Reserve(int size)
    {
        var start = Length;
        var end = checked(start + size);
        if (end > _bytes.Length)
        {
            Grow(end);
        }

        Length = end;
        return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_bytes), start);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int needed) =>
        Array.Resize(ref _bytes, (int)Math.Min(Array.MaxLength, Math.Max(needed, Math.Max(4096L, _bytes.Length * 2L))));
}

public abstract partial class Store
{
    /// <summary>Copies every dirty record and empties the dirty set. Under exclusive access only.</summary>
    internal virtual void Capture(CaptureBuffer into) =>
        throw new NotSupportedException($"M073-SP1 does not capture the kind of '{Name}'.");
}

public sealed partial class ComponentStore<T>
{
    internal override void Capture(CaptureBuffer into)
    {
        var visitor = new Copy(this, into);
        Keys!.Drain(ref visitor);
    }

    private readonly struct Copy(ComponentStore<T> store, CaptureBuffer into) : IKeyVisitor
    {
        public void Visit(int key)
        {
            var slot = store._sparse[key] - 1;
            var present = slot >= 0;
            ref var at = ref into.Reserve(9 + (present ? Unsafe.SizeOf<T>() : 0));
            Unsafe.WriteUnaligned(ref at, key);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 4), present ? store._owners[slot].Generation : 0u);
            Unsafe.Add(ref at, 8) = present ? (byte)1 : (byte)0;
            into.Records++;
            if (present)
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 9), store.Values[slot]);
                into.Payload += Unsafe.SizeOf<T>();
            }
            else
            {
                into.Tombstones++;
            }
        }
    }
}

public sealed partial class DenseStore<TAddress, T>
{
    internal override void Capture(CaptureBuffer into)
    {
        var visitor = new Copy(this, into);
        Keys!.Drain(ref visitor);
    }

    private readonly struct Copy(DenseStore<TAddress, T> store, CaptureBuffer into) : IKeyVisitor
    {
        public void Visit(int key)
        {
            ref var at = ref into.Reserve(4 + Unsafe.SizeOf<T>());
            Unsafe.WriteUnaligned(ref at, key);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 4), store.Values[key]);
            into.Records++;
            into.Payload += Unsafe.SizeOf<T>();
        }
    }
}

public sealed partial class SequenceStore<T>
{
    internal override void Capture(CaptureBuffer into)
    {
        var visitor = new Copy(this, into);
        Keys!.Drain(ref visitor);
    }

    // The logical record is the whole sequence of one owner: one changed element copies all of them.
    private readonly struct Copy(SequenceStore<T> store, CaptureBuffer into) : IKeyVisitor
    {
        public void Visit(int key)
        {
            ref readonly var descriptor = ref store._descriptors[key];
            var present = !descriptor.Owner.IsNone;
            var count = present ? descriptor.Count : 0;
            var bytes = checked(count * Unsafe.SizeOf<T>());
            ref var at = ref into.Reserve(13 + bytes);
            Unsafe.WriteUnaligned(ref at, key);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 4), present ? descriptor.Owner.Generation : 0u);
            Unsafe.Add(ref at, 8) = present ? (byte)1 : (byte)0;
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref at, 9), count);
            into.Records++;
            if (!present)
            {
                into.Tombstones++;
            }
            else if (count != 0)
            {
                var items = MemoryMarshal.AsBytes(store.Items(in descriptor));
                items.CopyTo(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref at, 13), bytes));
                into.Payload += bytes;
            }
        }
    }
}
