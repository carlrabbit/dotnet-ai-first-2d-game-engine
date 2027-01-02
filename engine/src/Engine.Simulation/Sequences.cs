using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>A condition every committed sequence of a store must satisfy as a whole.</summary>
public delegate bool SequenceInvariant<T>(ReadOnlySpan<T> items)
    where T : unmanaged;

/// <summary>Physical storage a sequence store holds. Capacity is placement, never game state.</summary>
/// <param name="Owners">Entities with an attached sequence, empty ones included.</param>
/// <param name="Elements">Logical elements of all of them.</param>
/// <param name="Blocks">Blocks in use.</param>
/// <param name="RetainedBlocks">Blocks ever made and kept for reuse, in use or free.</param>
/// <param name="HighWaterBlocks">Most blocks in use at once.</param>
/// <param name="RetainedBytes">Element bytes of all retained blocks.</param>
public readonly record struct SequenceStatistics(
    int Owners, long Elements, int Blocks, int RetainedBlocks, int HighWaterBlocks, long RetainedBytes);

/// <summary>
/// One authoritative variable length sequence of values per entity. Elements live in preallocated blocks of
/// power of two capacities (4 and up); a freed block is reused and nothing is compacted. An unattached owner
/// has no sequence, which is different from an empty one. Membership and growth need a structure claim;
/// writes within the capacity need a write claim on the owner's key and touch nothing other owners share.
/// </summary>
public sealed partial class SequenceStore<T> : Store
    where T : unmanaged
{
    private const int SmallestShift = 2;
    private const int Classes = 24;

    private readonly Blocks[] _arenas = new Blocks[Classes];
    private readonly List<(string Reason, SequenceInvariant<T> Holds)> _invariants = [];
    private Descriptor[] _descriptors = [];
    private long[] _revisions = [];
    private int[] _touched = [];
    private int _inUse;
    private int _highWater;

    internal SequenceStore(SimulationWorld world, int id, string name)
        : base(world, id, name, ValueSchema<T>.Fields)
    {
    }

    internal override bool HasMembership => true;

    /// <summary>Adds a whole sequence invariant. Existing sequences must already satisfy it.</summary>
    public void Require(string reason, SequenceInvariant<T> invariant)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        ArgumentNullException.ThrowIfNull(invariant);
        World.Quiescent(() =>
        {
            for (var key = 0; key < _descriptors.Length; key++)
            {
                if (!_descriptors[key].Owner.IsNone && !invariant(Items(in _descriptors[key])))
                {
                    throw new SimulationException("invariant.violated", $"Store '{Name}' already violates '{reason}'.");
                }
            }

            _invariants.Add((reason, invariant));
        });
    }

    /// <summary>
    /// Makes storage ahead of use: room for entity keys below <paramref name="keys"/> and
    /// <paramref name="blocks"/> blocks that hold <paramref name="capacity"/> elements.
    /// </summary>
    public void Preallocate(int keys, int capacity, int blocks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keys);
        ArgumentOutOfRangeException.ThrowIfNegative(blocks);
        var size = ClassOf(capacity);
        World.Quiescent(() =>
        {
            if (keys > 0)
            {
                ReserveKey(keys - 1);
            }

            Arena(size).Reserve(blocks);
        });
    }

    public SequenceStatistics Measure()
    {
        SequenceStatistics result = default;
        World.Quiescent(() =>
        {
            var owners = 0;
            long elements = 0, bytes = 0;
            var retained = 0;
            foreach (var descriptor in _descriptors)
            {
                if (!descriptor.Owner.IsNone)
                {
                    owners++;
                    elements += descriptor.Count;
                }
            }

            foreach (var arena in _arenas)
            {
                if (arena is not null)
                {
                    retained += arena.Made;
                    bytes += (long)arena.Made * arena.Capacity * Unsafe.SizeOf<T>();
                }
            }

            result = new(owners, elements, _inUse, retained, _highWater, bytes);
        });
        return result;
    }

    internal override Journal CreateJournal() => new SequenceJournal<T>(this);

    internal override void RemoveFor(Frame frame, EntityId id)
    {
        if (IsAttached(id))
        {
            var journal = frame.SequenceJournalFor(this);
            journal.Touch(id.Index);
            Detach(journal, id.Index);
        }
    }

    internal static int CapacityOf(int size) => 1 << (size + SmallestShift);

    internal bool IsAttached(EntityId owner) =>
        (uint)owner.Index < (uint)_descriptors.Length && !owner.IsNone && _descriptors[owner.Index].Owner == owner;

    internal ref Descriptor At(int key) => ref _descriptors[key];

    internal ref long RevisionRef(int key) => ref _revisions[key];

    internal ref int TouchedRef(int key) => ref _touched[key];

    internal ReadOnlySpan<T> Items(in Descriptor descriptor) =>
        _arenas[descriptor.Class].Span(descriptor.Block)[..descriptor.Count];

    internal Span<T> Block(in Descriptor descriptor) => _arenas[descriptor.Class].Span(descriptor.Block);

    internal string? Violation(ReadOnlySpan<T> items)
    {
        foreach (var (reason, holds) in _invariants)
        {
            if (!holds(items))
            {
                return reason;
            }
        }

        return null;
    }

    internal void Attach(SequenceJournal<T> journal, EntityId owner, int capacity)
    {
        var size = ClassOf(capacity);
        ReserveKey(owner.Index);
        journal.Touch(owner.Index);
        var block = Take(size);
        journal.Provisional(size, block);
        _descriptors[owner.Index] = new Descriptor { Owner = owner, Class = size, Block = block };
    }

    /// <summary>Moves a sequence to a larger block. The old one is kept until the scope settles.</summary>
    internal void Grow(SequenceJournal<T> journal, int key, int capacity)
    {
        var size = ClassOf(capacity);
        var block = Take(size);
        journal.Provisional(size, block);
        ref var descriptor = ref _descriptors[key];
        Items(in descriptor).CopyTo(_arenas[size].Span(block));
        journal.Retire(descriptor.Class, descriptor.Block);
        (descriptor.Class, descriptor.Block) = (size, block);

        // Capacity is saved, and a reservation alone commits as no change.
        MarkChanged(key);
    }

    internal void Detach(SequenceJournal<T> journal, int key)
    {
        journal.Retire(_descriptors[key].Class, _descriptors[key].Block);
        _descriptors[key] = default;
    }

    internal void Free(int size, int block)
    {
        _arenas[size].Return(block);
        _inUse--;
    }

    internal void Emit(List<MutationRecord> into, in MutationRecord record, in T before, in T after)
    {
        if (Leaves.Length == 0)
        {
            into.Add(record);
            return;
        }

        var kind = record.Kind;
        var observed = ObservedFields;
        foreach (var field in Leaves)
        {
            if (!observed[field.Ordinal])
            {
                continue;
            }

            var old = kind == MutationKind.SequenceElementAdded ? default : FieldValue.Read(in before, field.Offset, field.Size);
            var now = kind == MutationKind.SequenceElementRemoved ? default : FieldValue.Read(in after, field.Offset, field.Size);
            if (kind == MutationKind.Changed && old.Low == now.Low && old.High == now.High)
            {
                continue;
            }

            into.Add(record.With(field, old, now));
        }
    }

    private static int ClassOf(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        var size = capacity <= CapacityOf(0) ? 0 : BitOperations.Log2((uint)(capacity - 1)) + 1 - SmallestShift;
        return size < Classes ? size : throw new SimulationException("sequence.capacity", $"{capacity} elements are too many.");
    }

    private Blocks Arena(int size) => _arenas[size] ??= new Blocks(CapacityOf(size));

    private int Take(int size)
    {
        var block = Arena(size).Take();
        _highWater = Math.Max(_highWater, ++_inUse);
        return block;
    }

    private void ReserveKey(int key)
    {
        if (key < _descriptors.Length)
        {
            return;
        }

        var length = Math.Max(16, (int)Math.Min(Array.MaxLength, BitOperations.RoundUpToPowerOf2((uint)key + 1)));
        var descriptors = _descriptors;
        var revisions = _revisions;
        var touched = _touched;
        Array.Resize(ref descriptors, length);
        Array.Resize(ref revisions, length);
        Array.Resize(ref touched, length);
        (_descriptors, _revisions, _touched) = (descriptors, revisions, touched);
        Grew();
    }

    internal struct Descriptor
    {
        public EntityId Owner;
        public int Count;
        public int Class;
        public int Block;
    }

    /// <summary>Blocks of one capacity. The free list always has room for every block made.</summary>
    private sealed class Blocks(int capacity)
    {
        private T[] _items = [];
        private int[] _free = [];
        private int _freeCount;

        public int Capacity => capacity;

        public int Made { get; private set; }

        private int Room => _items.Length / capacity;

        public Span<T> Span(int block) => _items.AsSpan(block * capacity, capacity);

        /// <summary>Makes sure that at least this many blocks exist.</summary>
        public void Reserve(int blocks)
        {
            if (blocks > Room)
            {
                var items = _items;
                var free = _free;
                Array.Resize(ref items, checked(blocks * capacity));
                Array.Resize(ref free, blocks);
                (_items, _free) = (items, free);
            }

            while (Made < blocks)
            {
                _free[_freeCount++] = Made++;
            }
        }

        public int Take()
        {
            if (_freeCount == 0)
            {
                if (Made == Room)
                {
                    var blocks = Math.Max(4, Room * 2);
                    var items = _items;
                    var free = _free;
                    Array.Resize(ref items, checked(blocks * capacity));
                    Array.Resize(ref free, blocks);
                    (_items, _free) = (items, free);
                }

                return Made++;
            }

            return _free[--_freeCount];
        }

        public void Return(int block) => _free[_freeCount++] = block;
    }
}

/// <summary>Undo state: each touched owner's placement and populated elements, captured once.</summary>
internal sealed class SequenceJournal<T>(SequenceStore<T> store) : Journal
    where T : unmanaged
{
    private readonly List<Entry> _entries = [];
    private readonly List<(int Class, int Block)> _retired = [];
    private readonly List<(int Class, int Block)> _provisional = [];
    private T[] _images = [];
    private int _imageCount;
    private bool _rolledBack;

    public override Store Store => store;

    public override int Count => _entries.Count;

    public override int KeyAt(int index) => _entries[index].Key;

    public void Touch(int key)
    {
        if (store.TouchedRef(key) != 0)
        {
            return;
        }

        var before = store.At(key);
        var start = _imageCount;
        if (before.Count != 0)
        {
            if (_images.Length - _imageCount < before.Count)
            {
                Array.Resize(ref _images, Math.Max(16, Math.Max(_images.Length * 2, _imageCount + before.Count)));
            }

            store.Items(in before).CopyTo(_images.AsSpan(_imageCount));
            _imageCount += before.Count;
        }

        _entries.Add(new Entry(key, before, start));
        store.TouchedRef(key) = _entries.Count;
    }

    public void Provisional(int size, int block) => _provisional.Add((size, block));

    public void Retire(int size, int block) => _retired.Add((size, block));

    public override string? Prepare(Frame frame, ref int changes)
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            var after = store.At(entry.Key);
            var was = !entry.Before.Owner.IsNone;
            var present = !after.Owner.IsNone;
            var replaced = was && present && entry.Before.Owner != after.Owner;
            var old = _images.AsSpan(entry.Start, entry.Before.Count);
            var now = present ? store.Items(in after) : default;
            entry.Changed = was != present || replaced || !Same(old, now);
            if (!entry.Changed)
            {
                continue;
            }

            if (present && store.Violation(now) is { } reason)
            {
                return $"{store.Name}: {reason}";
            }

            changes++;
            var revision = store.RevisionRef(entry.Key) + 1;
            if (replaced)
            {
                Evidence(frame, entry.Key, revision, entry.Before.Owner, old, default, removed: true, added: false);
                Evidence(frame, entry.Key, revision, after.Owner, default, now, removed: false, added: true);
            }
            else
            {
                Evidence(frame, entry.Key, revision, present ? after.Owner : entry.Before.Owner, old, now, was && !present, !was);
            }
        }

        return null;
    }

    public override void Publish()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.MarkChanged(entry.Key);
            if (entry.Changed)
            {
                store.RevisionRef(entry.Key)++;
            }
        }
    }

    public override void Rollback()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            // The original block was only retired, never freed, so it is still this owner's.
            store.At(entry.Key) = entry.Before;
            if (entry.Before.Count != 0)
            {
                _images.AsSpan(entry.Start, entry.Before.Count).CopyTo(store.Block(in entry.Before));
            }

            // A reservation inside the scope flagged the key; an extra record is harmless, a missing one is not.
            store.MarkChanged(entry.Key);
        }

        foreach (var (size, block) in _provisional)
        {
            store.Free(size, block);
        }

        _rolledBack = true;
    }

    /// <summary>Settles the scope; unless it was rolled back, what was replaced becomes free.</summary>
    public override void Clear()
    {
        if (!_rolledBack)
        {
            foreach (var (size, block) in _retired)
            {
                store.Free(size, block);
            }
        }

        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.TouchedRef(entry.Key) = 0;
        }

        _entries.Clear();
        _retired.Clear();
        _provisional.Clear();
        _imageCount = 0;
        _rolledBack = false;
    }

    private bool Same(ReadOnlySpan<T> left, ReadOnlySpan<T> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (!store.SameFields(in left[i], in right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private void Evidence(
        Frame frame,
        int key,
        long revision,
        EntityId owner,
        ReadOnlySpan<T> old,
        ReadOnlySpan<T> now,
        bool removed,
        bool added)
    {
        if (store.Observers.Length == 0 || !Selected(frame, key, owner))
        {
            return;
        }

        var records = frame.Pending;
        if (added)
        {
            records.Add(new MutationRecord(frame, MutationKind.SequenceAdded, store, key, owner, revision, -1, now.Length));
        }

        if (removed)
        {
            records.Add(new MutationRecord(frame, MutationKind.SequenceRemoved, store, key, owner, revision, -1, 0));
        }

        T none = default;
        var common = Math.Min(old.Length, now.Length);
        for (var i = 0; i < common; i++)
        {
            if (!store.SameFields(in old[i], in now[i]))
            {
                var changed = new MutationRecord(frame, MutationKind.Changed, store, key, owner, revision, i, now.Length);
                store.Emit(records, in changed, in old[i], in now[i]);
            }
        }

        for (var i = common; i < old.Length; i++)
        {
            var gone = new MutationRecord(frame, MutationKind.SequenceElementRemoved, store, key, owner, revision, i, now.Length);
            store.Emit(records, in gone, in old[i], in none);
        }

        for (var i = common; i < now.Length; i++)
        {
            var came = new MutationRecord(frame, MutationKind.SequenceElementAdded, store, key, owner, revision, i, now.Length);
            store.Emit(records, in came, in none, in now[i]);
        }
    }

    private bool Selected(Frame frame, int key, EntityId owner)
    {
        foreach (var observer in store.Observers)
        {
            if (observer.Filter.MaySelect(frame, key, owner))
            {
                return true;
            }
        }

        return false;
    }

    private struct Entry(int key, SequenceStore<T>.Descriptor before, int start)
    {
        public readonly int Key = key;
        public readonly SequenceStore<T>.Descriptor Before = before;
        public readonly int Start = start;
        public bool Changed;
    }
}

/// <summary>Copies values out of the sequences within the claimed keys.</summary>
public readonly ref struct SequenceReader<T>
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly SequenceStore<T> _store;
    private readonly StoreAccess _access;

    internal SequenceReader(Frame frame, SequenceStore<T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    /// <summary>False for a stale id or an owner without a sequence.</summary>
    public bool Has(EntityId owner) => Sequences.Has(_frame, _store, _access, owner);

    public int Count(EntityId owner) => Sequences.Count(_frame, _store, _access, owner);

    public int Capacity(EntityId owner) => Sequences.Capacity(_frame, _store, _access, owner);

    /// <summary>The committed revision of the owner's sequence.</summary>
    public long Revision(EntityId owner) => Sequences.Revision(_frame, _store, _access, owner);

    public bool TryGet(EntityId owner, int index, out T value) =>
        Sequences.TryGet(_frame, _store, _access, owner, index, out value);

    /// <summary>Copies every element, or nothing when <paramref name="destination"/> is too short.</summary>
    public bool CopyTo(EntityId owner, Span<T> destination, out int required) =>
        Sequences.CopyTo(_frame, _store, _access, owner, destination, out required);
}

/// <summary>
/// Changes sequences by copy. Changes of several elements need an atomic scope; single element changes outside
/// one form their own commit.
/// </summary>
public readonly ref struct SequenceWriter<T>
    where T : unmanaged
{
    private readonly Frame _frame;
    private readonly SequenceStore<T> _store;
    private readonly StoreAccess _access;

    internal SequenceWriter(Frame frame, SequenceStore<T> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    public bool Has(EntityId owner) => Sequences.Has(_frame, _store, _access, owner);

    public int Count(EntityId owner) => Sequences.Count(_frame, _store, _access, owner);

    public int Capacity(EntityId owner) => Sequences.Capacity(_frame, _store, _access, owner);

    public long Revision(EntityId owner) => Sequences.Revision(_frame, _store, _access, owner);

    public bool TryGet(EntityId owner, int index, out T value) =>
        Sequences.TryGet(_frame, _store, _access, owner, index, out value);

    public bool CopyTo(EntityId owner, Span<T> destination, out int required) =>
        Sequences.CopyTo(_frame, _store, _access, owner, destination, out required);

    /// <summary>Gives the owner an empty sequence. Needs a structure claim.</summary>
    public WriteStatus Attach(EntityId owner, int capacity = 0)
    {
        _frame.CheckStructure(_store, _access);
        if (!_frame.World.Entities.IsAlive(owner))
        {
            throw _frame.Fail("entity.stale", $"{owner} is not alive.");
        }

        if (_store.IsAttached(owner))
        {
            throw _frame.Fail("sequence.exists", $"{owner} already has '{_store.Name}'.");
        }

        if (!_frame.InAtomic)
        {
            return Own(_frame.Atomic((_frame, _store, _access, owner, capacity), static (_, s) =>
            {
                new SequenceWriter<T>(s._frame, s._store, s._access).Attach(s.owner, s.capacity);
                return Decision.Commit;
            }));
        }

        _store.Attach(_frame.SequenceJournalFor(_store), owner, capacity);
        return WriteStatus.Staged;
    }

    /// <summary>Makes room without changing content. Growth needs a structure claim.</summary>
    public WriteStatus Reserve(EntityId owner, int capacity)
    {
        Require(owner);
        if (capacity <= SequenceStore<T>.CapacityOf(_store.At(owner.Index).Class))
        {
            return WriteStatus.NoChange;
        }

        _frame.CheckStructure(_store, _access);
        if (!_frame.InAtomic)
        {
            return Own(_frame.Atomic((_frame, _store, _access, owner, capacity), static (_, s) =>
            {
                new SequenceWriter<T>(s._frame, s._store, s._access).Reserve(s.owner, s.capacity);
                return Decision.Commit;
            }));
        }

        var journal = _frame.SequenceJournalFor(_store);
        journal.Touch(owner.Index);
        _store.Grow(journal, owner.Index, capacity);
        return WriteStatus.Staged;
    }

    /// <summary>Replaces the whole content. Needs an atomic scope.</summary>
    public WriteStatus Replace(EntityId owner, ReadOnlySpan<T> items)
    {
        Require(owner);
        Scoped();
        var current = _store.Items(in _store.At(owner.Index));
        if (items.Length == current.Length && MemoryMarshal.AsBytes(items).SequenceEqual(MemoryMarshal.AsBytes(current)))
        {
            return WriteStatus.NoChange;
        }

        var journal = Room(owner, items.Length);
        ref var descriptor = ref _store.At(owner.Index);
        items.CopyTo(_store.Block(in descriptor));
        descriptor.Count = items.Length;
        return WriteStatus.Staged;
    }

    public WriteStatus AppendRange(EntityId owner, ReadOnlySpan<T> items)
    {
        Require(owner);
        Scoped();
        if (items.IsEmpty)
        {
            return WriteStatus.NoChange;
        }

        var count = _store.At(owner.Index).Count;
        Room(owner, checked(count + items.Length));
        ref var descriptor = ref _store.At(owner.Index);
        items.CopyTo(_store.Block(in descriptor)[count..]);
        descriptor.Count = count + items.Length;
        return WriteStatus.Staged;
    }

    public WriteStatus Append(EntityId owner, in T item)
    {
        Require(owner);
        if (!_frame.InAtomic)
        {
            return Own(_frame.Atomic((_frame, _store, _access, owner, item), static (_, s) =>
            {
                new SequenceWriter<T>(s._frame, s._store, s._access).Append(s.owner, in s.item);
                return Decision.Commit;
            }));
        }

        return AppendRange(owner, new ReadOnlySpan<T>(in item));
    }

    /// <summary>Drops the elements from <paramref name="count"/> on; capacity is kept.</summary>
    public WriteStatus Truncate(EntityId owner, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        Require(owner);
        if (count >= _store.At(owner.Index).Count)
        {
            return WriteStatus.NoChange;
        }

        if (!_frame.InAtomic)
        {
            return Own(_frame.Atomic((_frame, _store, _access, owner, count), static (_, s) =>
            {
                new SequenceWriter<T>(s._frame, s._store, s._access).Truncate(s.owner, s.count);
                return Decision.Commit;
            }));
        }

        _frame.SequenceJournalFor(_store).Touch(owner.Index);
        _store.At(owner.Index).Count = count;
        return WriteStatus.Staged;
    }

    public WriteStatus Clear(EntityId owner) => Truncate(owner, 0);

    /// <summary>Takes the sequence away. Needs a structure claim.</summary>
    public WriteStatus Remove(EntityId owner)
    {
        _frame.CheckStructure(_store, _access);
        if (!_store.IsAttached(owner))
        {
            return _frame.World.Entities.IsAlive(owner)
                ? WriteStatus.NoChange
                : throw _frame.Fail("entity.stale", $"{owner} is not alive.");
        }

        if (!_frame.InAtomic)
        {
            return Own(_frame.Atomic((_frame, _store, _access, owner), static (_, s) =>
            {
                new SequenceWriter<T>(s._frame, s._store, s._access).Remove(s.owner);
                return Decision.Commit;
            }));
        }

        var journal = _frame.SequenceJournalFor(_store);
        journal.Touch(owner.Index);
        _store.Detach(journal, owner.Index);
        return WriteStatus.Staged;
    }

    private static WriteStatus Own(CommitResult result) => result.Status switch
    {
        CommitStatus.Committed => WriteStatus.Committed,
        CommitStatus.NoChange => WriteStatus.NoChange,
        _ => WriteStatus.Rejected,
    };

    private void Require(EntityId owner)
    {
        _frame.CheckKey(_store, _access.Written, owner.Index, "write");
        if (!_store.IsAttached(owner))
        {
            throw _frame.Missing(_store, owner);
        }
    }

    private void Scoped()
    {
        if (!_frame.InAtomic)
        {
            throw _frame.Fail("sequence.scope", $"Changing several elements of '{_store.Name}' needs an atomic scope.");
        }
    }

    /// <summary>Journals the owner and grows its block when the new length does not fit.</summary>
    private SequenceJournal<T> Room(EntityId owner, int length)
    {
        var fits = length <= SequenceStore<T>.CapacityOf(_store.At(owner.Index).Class);
        if (!fits && !_access.Structure)
        {
            throw _frame.Fail("sequence.capacity", $"{owner} has no room for {length} elements of '{_store.Name}' and '{_frame.Origin}' holds no structure claim.");
        }

        var journal = _frame.SequenceJournalFor(_store);
        journal.Touch(owner.Index);
        if (!fits)
        {
            _store.Grow(journal, owner.Index, length);
        }

        return journal;
    }
}

internal static class Sequences
{
    public static bool Has<T>(Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner)
        where T : unmanaged
    {
        frame.CheckKey(store, access.Readable, owner.Index, "read");
        return store.IsAttached(owner);
    }

    public static int Count<T>(Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner)
        where T : unmanaged =>
        Has(frame, store, access, owner) ? store.At(owner.Index).Count : throw frame.Missing(store, owner);

    public static int Capacity<T>(Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner)
        where T : unmanaged =>
        Has(frame, store, access, owner) ? SequenceStore<T>.CapacityOf(store.At(owner.Index).Class) : throw frame.Missing(store, owner);

    public static long Revision<T>(Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner)
        where T : unmanaged =>
        Has(frame, store, access, owner) ? store.RevisionRef(owner.Index) : throw frame.Missing(store, owner);

    public static bool TryGet<T>(Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner, int index, out T value)
        where T : unmanaged
    {
        value = default;
        if (!Has(frame, store, access, owner) || (uint)index >= (uint)store.At(owner.Index).Count)
        {
            return false;
        }

        value = store.Items(in store.At(owner.Index))[index];
        return true;
    }

    public static bool CopyTo<T>(
        Frame frame, SequenceStore<T> store, StoreAccess access, EntityId owner, Span<T> destination, out int required)
        where T : unmanaged
    {
        required = Count(frame, store, access, owner);
        return store.Items(in store.At(owner.Index)).TryCopyTo(destination);
    }
}
