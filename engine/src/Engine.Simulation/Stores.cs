using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>A value predicate every committed value of a store must satisfy.</summary>
public delegate bool Invariant<T>(in T value)
    where T : unmanaged;

/// <summary>
/// One authoritative store of a world. Stores are engine types: values go in and out by copy, and every
/// change passes through the access, commit and observation authority of the owning world.
/// </summary>
public abstract partial class Store
{
    private readonly ReadOnlyCollection<FieldDescriptor> _fields;

    private protected Store(SimulationWorld world, int id, string name, FieldLayout[] fields)
    {
        World = world;
        Id = id;
        Name = name;
        Leaves = [.. fields.Select((f, i) => new FieldDescriptor(this, f, i))];
        _fields = Array.AsReadOnly(Leaves);
        Unrestricted = StoreAccess.Unrestricted(this);
    }

    public string Name { get; }

    public IReadOnlyList<FieldDescriptor> Fields => _fields;

    /// <summary>The array behind <see cref="Fields"/>; write paths iterate it, which does not allocate.</summary>
    internal FieldDescriptor[] Leaves { get; }

    internal SimulationWorld World { get; }

    internal int Id { get; }

    internal StoreAccess Unrestricted { get; }

    internal abstract bool HasMembership { get; }

    /// <summary>Indexed stores and derived-state inputs are written only under a claim covering every key.</summary>
    internal virtual bool IsIndexed => Participants.Length != 0;

    /// <summary>Request queues only: a slot for a saved handle.</summary>
    internal virtual RequestHandle RestoreSlot(bool live) => throw new InvalidOperationException($"'{Name}' has no request slots.");

    /// <summary>Replaced, never mutated, and only under exclusive access.</summary>
    internal CommitParticipant[] Participants { get; set; } = [];

    internal virtual bool AllowsStructure => HasMembership;

    internal virtual bool AllowsKeyRanges => true;

    /// <summary>Generation of a key for stores whose keys are generational; zero otherwise.</summary>
    internal virtual uint GenerationAt(int key) => 0;

    internal virtual RequestHandle HandleOf(int key, uint generation) => default;

    /// <summary>Replaced, never mutated, and only under exclusive access.</summary>
    internal MutationSubscription[] Observers { get; set; } = [];

    /// <summary>Per field ordinal: whether any observer retains it. Records of other fields are not built.</summary>
    internal bool[] ObservedFields { get; set; } = [];

    public FieldDescriptor Field(string name) =>
        Fields.FirstOrDefault(f => f.Name == name) ?? throw new SimulationException("field.unknown", $"Store '{Name}' has no field '{name}'.");

    public override string ToString() => Name;

    internal abstract Journal CreateJournal();

    /// <summary>Field equality: bitwise, leaf by leaf.</summary>
    internal bool SameFields<TValue>(in TValue left, in TValue right)
        where TValue : unmanaged
    {
        var a = MemoryMarshal.AsBytes(new ReadOnlySpan<TValue>(in left));
        var b = MemoryMarshal.AsBytes(new ReadOnlySpan<TValue>(in right));
        if (a.SequenceEqual(b))
        {
            return true;
        }

        // The bytes may differ in padding only.
        foreach (var field in Leaves)
        {
            if (!a.Slice(field.Offset, field.Size).SequenceEqual(b.Slice(field.Offset, field.Size)))
            {
                return false;
            }
        }

        // Includes tags: a value without fields has nothing authoritative that could differ.
        return true;
    }

    /// <summary>Whether destroying an entity can change this store.</summary>
    internal virtual bool FollowsEntities => HasMembership;

    /// <summary>Drops the entity's membership as part of its destruction.</summary>
    internal virtual void RemoveFor(Frame frame, EntityId id)
    {
    }
}

/// <summary>Values of one type addressed by an integer key, with per-key revisions.</summary>
public abstract class Store<T> : Store
    where T : unmanaged
{
    private readonly List<(string Reason, Invariant<T> Holds)> _invariants = [];

    private protected T[] Values = [];

    // Indexed by key. Revisions order the changes of one address; Touched is scratch for atomic scopes and
    // is only written by the holder of the write claim on that key.
    private protected long[] Revisions = [];
    private protected int[] Touched = [];

    private protected Store(SimulationWorld world, int id, string name)
        : base(world, id, name, ValueSchema<T>.Fields)
    {
    }

    /// <summary>Set at registration only, by engine stores with derived state.</summary>
    internal IStoreIndex<T>? Index { get; set; }

    internal override bool IsIndexed => Index is not null || Participants.Length != 0;

    /// <summary>Adds an invariant. Existing values must already satisfy it.</summary>
    public void Require(string reason, Invariant<T> invariant)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        ArgumentNullException.ThrowIfNull(invariant);
        World.Quiescent(() =>
        {
            for (var slot = 0; slot < ValueCount; slot++)
            {
                if (IsOccupied(slot) && !invariant(in Values[slot]))
                {
                    throw new SimulationException("invariant.violated", $"Store '{Name}' already violates '{reason}'.");
                }
            }

            _invariants.Add((reason, invariant));
        });
    }

    internal abstract int ValueCount { get; }

    internal virtual bool IsOccupied(int slot) => true;

    internal abstract int SlotOf(int key);

    internal abstract EntityId OwnerAt(int slot);

    internal ref T ValueRef(int slot) => ref Values[slot];

    internal ref long RevisionRef(int key) => ref Revisions[key];

    internal ref int TouchedRef(int key) => ref Touched[key];

    internal string? Violation(in T value)
    {
        foreach (var (reason, holds) in _invariants)
        {
            if (!holds(in value))
            {
                return reason;
            }
        }

        return null;
    }

    internal bool Same(in T left, in T right) => SameFields(in left, in right);

    /// <summary>The single write path of existing values. Claim and liveness are checked by the caller.</summary>
    internal WriteStatus Write(Frame frame, int slot, int key, in T value)
    {
        ref var current = ref Values[slot];
        if (Same(in current, in value))
        {
            return WriteStatus.NoChange;
        }

        if (frame.InAtomic)
        {
            frame.JournalFor<T>(this).Touch(key);
            current = value;
            return WriteStatus.Staged;
        }

        // Derived state is maintained at the commit boundary of atomic scopes, so an immediate write is one.
        if (IsIndexed)
        {
            var commit = frame.Atomic((Store: this, Frame: frame, Slot: slot, Key: key, Value: value), static (_, s) =>
            {
                s.Store.Write(s.Frame, s.Slot, s.Key, in s.Value);
                return Decision.Commit;
            });
            return commit.Status == CommitStatus.Committed ? WriteStatus.Committed : WriteStatus.Rejected;
        }

        if (_invariants.Count != 0 && Violation(in value) is { } reason)
        {
            return Refuse(frame, reason);
        }

        if (Observers.Length != 0)
        {
            PublishImmediate(frame, slot, key, in value);
        }

        // Evidence is sealed first: if retaining it fails, authority has not changed.
        MarkChanged(key);
        current = value;
        Revisions[key]++;
        return WriteStatus.Committed;
    }

    /// <summary>
    /// The write of a bulk pass over an observed store: evidence is collected and delivered for many keys at
    /// once, so partitions do not take the subscription lock per entity. The pass body cannot read the
    /// store, so applying a value at the end of its chunk is not observable to anyone.
    /// </summary>
    internal WriteStatus WriteDeferred(Frame frame, Journal<T> chunk, int slot, int key, in T value)
    {
        if (Same(in Values[slot], in value))
        {
            return WriteStatus.NoChange;
        }

        if (_invariants.Count != 0 && Violation(in value) is { } reason)
        {
            return Refuse(frame, reason);
        }

        var subject = OwnerAt(slot);
        if (Selected(frame, key, subject))
        {
            Emit(frame.Pending, frame, MutationKind.Changed, key, subject, Revisions[key] + 1, in Values[slot], in value);
        }

        if (chunk.Defer(slot, key, in value))
        {
            Flush(frame, chunk);
        }

        return WriteStatus.Committed;
    }

    /// <summary>Seals the chunk's evidence first, then applies its values.</summary>
    internal void Flush(Frame frame, Journal<T> chunk)
    {
        if (frame.Pending.Count != 0)
        {
            frame.MatchAll(Observers);
            World.Deliver(frame, commitPerKey: true);
            frame.Pending.Clear();
        }

        chunk.ApplyDeferred();
    }

    internal bool Selected(Frame frame, int key, EntityId subject)
    {
        foreach (var observer in Observers)
        {
            if (observer.Filter.MaySelect(frame, key, subject))
            {
                return true;
            }
        }

        return false;
    }

    private WriteStatus Refuse(Frame frame, string reason)
    {
        World.PublishOutcome(frame, MutationKind.Rejected, $"{Name}: {reason}");
        return WriteStatus.Rejected;
    }

    internal void Emit(List<MutationRecord> into, Frame frame, MutationKind kind, int key, EntityId subject, long revision, in T before, in T after)
    {
        var record = new MutationRecord(frame, kind, this, key, subject, revision);
        EmitFields(into, in record, in before, in after);
    }

    /// <summary>One record per observed field that the record's kind reports; one for a value without fields.</summary>
    internal void EmitFields(List<MutationRecord> into, in MutationRecord record, in T before, in T after)
    {
        var kind = record.Kind;
        if (Leaves.Length == 0)
        {
            into.Add(record);
            return;
        }

        var observed = ObservedFields;
        foreach (var field in Leaves)
        {
            if (!observed[field.Ordinal])
            {
                continue;
            }

            var old = kind is MutationKind.ComponentAdded or MutationKind.RequestScheduled or MutationKind.RelationshipAdded
                ? default
                : FieldValue.Read(in before, field.Offset, field.Size);
            var now = kind is MutationKind.ComponentRemoved or MutationKind.RequestCancelled or MutationKind.RelationshipRemoved
                ? default
                : FieldValue.Read(in after, field.Offset, field.Size);
            if (kind is MutationKind.Changed or MutationKind.RequestRescheduled && old.Low == now.Low && old.High == now.High)
            {
                continue;
            }

            into.Add(record.With(field, old, now));
        }
    }

    internal override Journal CreateJournal() => new Journal<T>(this);

    internal virtual void RemoveRaw(int key) => throw new InvalidOperationException();

    internal virtual void InsertRaw(int key, EntityId owner, in T value) => throw new InvalidOperationException();

    private void PublishImmediate(Frame frame, int slot, int key, in T value)
    {
        // Cost follows enabled evidence: nothing is built for an address no subscription selects.
        var subject = OwnerAt(slot);
        if (!frame.Match(this, key, subject))
        {
            return;
        }

        var records = frame.Pending;
        records.Clear();
        Emit(records, frame, MutationKind.Changed, key, subject, Revisions[key] + 1, in Values[slot], in value);
        World.Deliver(frame);
    }
}

/// <summary>
/// Sparse-set store of one attribute type. Membership changes need a structure claim, so during any
/// shared or partitioned pass the layout is fixed and distinct keys occupy distinct array elements.
/// </summary>
public sealed partial class ComponentStore<T> : Store<T>
    where T : unmanaged
{
    private int[] _sparse = []; // key -> slot + 1
    private EntityId[] _owners = [];
    private int _count;

    internal ComponentStore(SimulationWorld world, int id, string name)
        : base(world, id, name)
    {
    }

    internal override bool HasMembership => true;

    internal override int ValueCount => _count;

    internal int KeyLimit => _sparse.Length;

    /// <summary>Changes with every insert and remove, to stop enumeration over a mutated layout.</summary>
    internal int LayoutVersion { get; private set; }

    internal override int SlotOf(int key) => (uint)key < (uint)_sparse.Length ? _sparse[key] - 1 : -1;

    internal override EntityId OwnerAt(int slot) => _owners[slot];

    internal override void RemoveFor(Frame frame, EntityId id)
    {
        if (SlotOf(id) >= 0)
        {
            frame.JournalFor<T>(this).Touch(id.Index);
            RemoveRaw(id.Index);
        }
    }

    internal int SlotOf(EntityId id)
    {
        var slot = SlotOf(id.Index);
        return slot >= 0 && _owners[slot] == id ? slot : -1;
    }

    /// <summary>Makes room for a key and one more member. Fallible; never changes content.</summary>
    internal void Reserve(int key)
    {
        if (key >= _sparse.Length)
        {
            var size = Math.Max(16, (int)Math.Min(Array.MaxLength, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)key + 1)));
            var sparse = _sparse;
            var revisions = Revisions;
            var touched = Touched;
            Array.Resize(ref sparse, size);
            Array.Resize(ref revisions, size);
            Array.Resize(ref touched, size);
            (_sparse, Revisions, Touched) = (sparse, revisions, touched);
            Grew();
        }

        if (_count == Values.Length)
        {
            var size = Math.Max(16, _count * 2);
            var values = Values;
            var owners = _owners;
            Array.Resize(ref values, size);
            Array.Resize(ref owners, size);
            (Values, _owners) = (values, owners);
        }
    }

    internal override void InsertRaw(int key, EntityId owner, in T value)
    {
        // Arrays never shrink, so re-inserting during rollback does not allocate.
        Values[_count] = value;
        _owners[_count] = owner;
        _sparse[key] = ++_count;
        LayoutVersion++;
    }

    internal override void RemoveRaw(int key)
    {
        var slot = _sparse[key] - 1;
        var last = --_count;
        if (slot != last)
        {
            Values[slot] = Values[last];
            _owners[slot] = _owners[last];
            _sparse[_owners[slot].Index] = slot + 1;
        }

        _sparse[key] = 0;
        LayoutVersion++;
    }
}

/// <summary>Maps a typed address to a dense cell index. Implementations must be a stable bijection.</summary>
public abstract class AddressLayout<TAddress>
    where TAddress : unmanaged
{
    public abstract int Count { get; }

    /// <summary>The cell index of an address; throws for an address outside the layout.</summary>
    public abstract int IndexOf(TAddress address);

    public abstract TAddress AddressOf(int index);
}

public readonly record struct CellAddress(int X, int Y);

/// <summary>A rectangular grid stored row by row, so a row band is one key range.</summary>
public sealed class GridLayout : AddressLayout<CellAddress>
{
    public GridLayout(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Count = checked(width * height);
    }

    public int Width { get; }

    public int Height { get; }

    public override int Count { get; }

    public KeyRange Rows(int first, int end) => new(first * Width, end * Width);

    public override int IndexOf(CellAddress address)
    {
        if ((uint)address.X >= (uint)Width || (uint)address.Y >= (uint)Height)
        {
            throw new SimulationException("address.invalid", $"{address} is outside a {Width}x{Height} grid.");
        }

        return (address.Y * Width) + address.X;
    }

    public override CellAddress AddressOf(int index) => new(index % Width, index / Width);
}

public readonly record struct StockAddress(int Holder, int Item);

/// <summary>Quantities per holder and item; one holder's items are one key range.</summary>
public sealed class LedgerLayout : AddressLayout<StockAddress>
{
    public LedgerLayout(int holders, int items)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(holders);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(items);
        Holders = holders;
        Items = items;
        Count = checked(holders * items);
    }

    public int Holders { get; }

    public int Items { get; }

    public override int Count { get; }

    public KeyRange Holder(int holder) => new(holder * Items, (holder + 1) * Items);

    public override int IndexOf(StockAddress address)
    {
        if ((uint)address.Holder >= (uint)Holders || (uint)address.Item >= (uint)Items)
        {
            throw new SimulationException("address.invalid", $"{address} is outside the ledger.");
        }

        return (address.Holder * Items) + address.Item;
    }

    public override StockAddress AddressOf(int index) => new(index / Items, index % Items);
}

/// <summary>
/// Specialized authoritative storage: one value per address of a fixed layout, independent of entities.
/// </summary>
public sealed partial class DenseStore<TAddress, T> : Store<T>
    where TAddress : unmanaged
    where T : unmanaged
{
    internal DenseStore(SimulationWorld world, int id, string name, AddressLayout<TAddress> layout, in T initial)
        : base(world, id, name)
    {
        Layout = layout;
        Values = new T[layout.Count];
        Values.AsSpan().Fill(initial);
        Revisions = new long[layout.Count];
        Touched = new int[layout.Count];
    }

    public AddressLayout<TAddress> Layout { get; }

    internal override bool HasMembership => false;

    internal override int ValueCount => Values.Length;

    internal override int SlotOf(int key) => key;

    internal override EntityId OwnerAt(int slot) => default;
}
