using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>What an endpoint of a relationship is, and what the store does about its lifetime.</summary>
public enum EndpointPolicy
{
    /// <summary>A domain identifier. The game owns its validity and lifecycle.</summary>
    Domain,

    /// <summary>
    /// An <see cref="EntityId"/> that must be alive. Destroying the entity removes its relationships in the
    /// same commit.
    /// </summary>
    Live,

    /// <summary>
    /// An <see cref="EntityId"/> that must be alive when a new pair is added. The pair outlives the entity and
    /// stays readable, writable and removable.
    /// </summary>
    Historical,
}

/// <summary>A detached copy of one relationship.</summary>
public readonly record struct Relationship<TSource, TTarget, TValue>(TSource Source, TTarget Target, TValue Value)
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged;

/// <summary>
/// Sizes of a relationship store. Inside an atomic scope, the pairs and endpoints it emptied still count in
/// <paramref name="Sources"/> and <paramref name="Targets"/> until it settles.
/// </summary>
/// <param name="Count">Pairs present.</param>
/// <param name="Slots">Record slots ever used.</param>
/// <param name="Capacity">Record slots reserved.</param>
/// <param name="PairCapacity">Reserved entries of the pair index.</param>
/// <param name="Sources">Distinct sources the outgoing index holds.</param>
/// <param name="Targets">Distinct targets the incoming index holds.</param>
public readonly record struct RelationshipStorage(int Count, int Slots, int Capacity, int PairCapacity, int Sources, int Targets);

/// <summary>
/// Sparse directed associations: at most one value per (source, target). A pair is found through one
/// dictionary, and its record is linked into the outgoing list of its source and the incoming list of its
/// target; a dense list of occupied slots serves full enumeration. Nothing is symmetric or transitive.
/// Claims cover the whole store. Records live in pooled slots, and a removed pair or an endpoint without
/// pairs leaves no entry behind, so memory follows the largest population that was present at once.
/// </summary>
public sealed partial class RelationshipStore<TSource, TTarget, TValue> : Store<TValue>
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private const int None = -1;

    private readonly Dictionary<Pair, int> _pairs = [];
    private readonly Dictionary<TSource, Adjacency> _outgoing = [];
    private readonly Dictionary<TTarget, Adjacency> _incoming = [];
    private Slot[] _slots = [];
    private int[] _active = [];
    private int[] _free = [];
    private int _count;
    private int _freeCount;
    private int _used;
    private long _incarnations;

    internal RelationshipStore(SimulationWorld world, int id, string name, EndpointPolicy source, EndpointPolicy target)
        : base(world, id, name)
    {
        CheckEndpoint<TSource>(source, "source");
        CheckEndpoint<TTarget>(target, "target");
        SourcePolicy = source;
        TargetPolicy = target;
    }

    public EndpointPolicy SourcePolicy { get; }

    public EndpointPolicy TargetPolicy { get; }

    internal override bool HasMembership => false;

    internal override bool AllowsStructure => true;

    internal override bool AllowsKeyRanges => false;

    internal override bool FollowsEntities => SourcePolicy == EndpointPolicy.Live || TargetPolicy == EndpointPolicy.Live;

    internal override int ValueCount => _used;

    internal int Count => _count;

    /// <summary>Changes with every insert and remove, to stop enumeration over a mutated layout.</summary>
    internal int LayoutVersion { get; private set; }

    internal RelationshipStorage Storage =>
        new(_count, _used, _slots.Length, _pairs.Capacity, _outgoing.Count, _incoming.Count);

    internal override bool IsOccupied(int slot) => _slots[slot].Occupied;

    internal override int SlotOf(int key) => key;

    internal override EntityId OwnerAt(int slot) => default;

    internal override Journal CreateJournal() => new RelationshipJournal<TSource, TTarget, TValue>(this);

    /// <summary>The slot of a present pair, or -1.</summary>
    internal int Find(Frame frame, TSource source, TTarget target)
    {
        CheckIdentity(frame, source);
        CheckIdentity(frame, target);
        return _pairs.TryGetValue(new Pair(source, target), out var slot) && _slots[slot].Occupied ? slot : None;
    }

    internal Relationship<TSource, TTarget, TValue> At(int slot) =>
        new(_slots[slot].Source, _slots[slot].Target, Values[slot]);

    internal int ActiveAt(int position) => _active[position];

    internal int NextOutgoing(int slot) => _slots[slot].NextOut;

    internal int NextIncoming(int slot) => _slots[slot].NextIn;

    internal (int Head, int Count) Outgoing(Frame frame, TSource source)
    {
        CheckIdentity(frame, source);
        return _outgoing.TryGetValue(source, out var list) ? (list.Head, list.Count) : (None, 0);
    }

    internal (int Head, int Count) Incoming(Frame frame, TTarget target)
    {
        CheckIdentity(frame, target);
        return _incoming.TryGetValue(target, out var list) ? (list.Head, list.Count) : (None, 0);
    }

    internal WriteStatus Add(Frame frame, StoreAccess access, TSource source, TTarget target, in TValue value)
    {
        frame.CheckStructure(this, access);
        CheckIdentity(frame, source);
        CheckIdentity(frame, target);
        var pair = new Pair(source, target);
        var known = _pairs.TryGetValue(pair, out var slot);
        if (known && _slots[slot].Occupied)
        {
            throw frame.Fail("relationship.exists", $"'{Name}' already relates {source} to {target}.");
        }

        // A pair removed by this very scope keeps its slot until settlement. Adding it again continues the
        // committed relationship if there was one, which is not a new insertion for a historical endpoint.
        var continues = known && frame.InAtomic && ActiveJournal(frame) is { } journal && journal.WasPresent(slot);
        CheckAlive(frame, source, SourcePolicy, continues);
        CheckAlive(frame, target, TargetPolicy, continues);
        return Insert(frame, source, target, in value);
    }

    /// <summary>An absent pair becomes present; whether its ends may be is for the caller.</summary>
    private WriteStatus Insert(Frame frame, TSource source, TTarget target, in TValue value)
    {
        var pair = new Pair(source, target);
        var known = _pairs.TryGetValue(pair, out var slot);

        if (!frame.InAtomic)
        {
            var result = frame.Atomic((this, source, target, value), static (context, s) =>
            {
                context.Write(s.Item1).Add(s.source, s.target, in s.value);
                return Decision.Commit;
            });
            return Immediate(result);
        }

        var changes = frame.RelationshipJournalFor(this);
        if (known)
        {
            changes.Touch(slot);
        }
        else
        {
            // Everything that can fail comes first: what follows only fills reserved storage.
            slot = ReserveSlot();
            _pairs.EnsureCapacity(_pairs.Count + 1);
            _outgoing.EnsureCapacity(_outgoing.Count + 1);
            _incoming.EnsureCapacity(_incoming.Count + 1);
            changes.Touch(slot);
            TakeSlot(slot, pair);
        }

        Values[slot] = value;
        Link(slot);
        return WriteStatus.Staged;
    }

    internal WriteStatus Set(Frame frame, TSource source, TTarget target, in TValue value)
    {
        var slot = Find(frame, source, target);
        if (slot < 0)
        {
            throw frame.Fail("relationship.missing", $"'{Name}' does not relate {source} to {target}.");
        }

        if (Same(in Values[slot], in value))
        {
            return WriteStatus.NoChange;
        }

        if (!frame.InAtomic)
        {
            var result = frame.Atomic((this, source, target, value), static (context, s) =>
            {
                context.Write(s.Item1).Set(s.source, s.target, in s.value);
                return Decision.Commit;
            });
            return Immediate(result);
        }

        frame.RelationshipJournalFor(this).Touch(slot);
        Values[slot] = value;
        return WriteStatus.Staged;
    }

    internal WriteStatus Remove(Frame frame, StoreAccess access, TSource source, TTarget target)
    {
        frame.CheckStructure(this, access);
        var slot = Find(frame, source, target);
        if (slot < 0)
        {
            return WriteStatus.NoChange;
        }

        if (!frame.InAtomic)
        {
            var result = frame.Atomic((this, source, target), static (context, s) =>
            {
                context.Write(s.Item1).Remove(s.source, s.target);
                return Decision.Commit;
            });
            return Immediate(result);
        }

        frame.RelationshipJournalFor(this).Touch(slot);
        Unlink(slot);
        return WriteStatus.Staged;
    }

    /// <summary>Removes the live-policy relationships of a destroyed entity; cost follows its degree.</summary>
    internal override void RemoveFor(Frame frame, EntityId id)
    {
        if (SourcePolicy == EndpointPolicy.Live &&
            _outgoing.TryGetValue(Unsafe.As<EntityId, TSource>(ref id), out var outgoing))
        {
            for (var slot = outgoing.Head; slot != None;)
            {
                var next = _slots[slot].NextOut;
                frame.RelationshipJournalFor(this).Touch(slot);
                Unlink(slot);
                slot = next;
            }
        }

        // A self relationship is already gone from this list if both ends are live.
        if (TargetPolicy == EndpointPolicy.Live &&
            _incoming.TryGetValue(Unsafe.As<EntityId, TTarget>(ref id), out var incoming))
        {
            for (var slot = incoming.Head; slot != None;)
            {
                var next = _slots[slot].NextIn;
                frame.RelationshipJournalFor(this).Touch(slot);
                Unlink(slot);
                slot = next;
            }
        }
    }

    internal bool Selected(Frame frame, int slot)
    {
        ref readonly var record = ref _slots[slot];
        foreach (var observer in Observers)
        {
            if (observer.Filter.MaySelect(frame, in record.Source, in record.Target))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The detached identity evidence refers to; one per observed incarnation.</summary>
    internal RelationshipIdentity IdentityOf(int slot)
    {
        ref var record = ref _slots[slot];
        return record.Identity ??= new RelationshipIdentity<TSource, TTarget>(record.Source, record.Target, record.Incarnation);
    }

    internal bool IsPresent(int slot) => slot < _used && _slots[slot].Occupied;

    /// <summary>Puts a slot into both adjacency lists and the dense list. Never allocates.</summary>
    internal void Link(int slot)
    {
        ref var record = ref _slots[slot];

        // Endpoint entries exist from the first link until settlement, so only that first link can add one,
        // into capacity reserved before it. Rollback relinks existing entries only.
        ref var outgoing = ref CollectionsMarshal.GetValueRefOrAddDefault(_outgoing, record.Source, out var hasOutgoing);
        if (!hasOutgoing)
        {
            outgoing.Head = None;
        }

        record.PreviousOut = None;
        record.NextOut = outgoing.Head;
        if (outgoing.Head != None)
        {
            _slots[outgoing.Head].PreviousOut = slot;
        }

        outgoing.Head = slot;
        outgoing.Count++;

        ref var incoming = ref CollectionsMarshal.GetValueRefOrAddDefault(_incoming, record.Target, out var hasIncoming);
        if (!hasIncoming)
        {
            incoming.Head = None;
        }

        record.PreviousIn = None;
        record.NextIn = incoming.Head;
        if (incoming.Head != None)
        {
            _slots[incoming.Head].PreviousIn = slot;
        }

        incoming.Head = slot;
        incoming.Count++;

        record.Occupied = true;
        record.Position = _count;
        _active[_count++] = slot;
        LayoutVersion++;
    }

    /// <summary>
    /// Takes a slot out of the lists. Its pair and endpoint entries stay until settlement, so that the scope
    /// finds the slot again and rollback adds nothing to a dictionary.
    /// </summary>
    internal void Unlink(int slot)
    {
        ref var record = ref _slots[slot];
        ref var outgoing = ref CollectionsMarshal.GetValueRefOrNullRef(_outgoing, record.Source);
        if (record.PreviousOut == None)
        {
            outgoing.Head = record.NextOut;
        }
        else
        {
            _slots[record.PreviousOut].NextOut = record.NextOut;
        }

        if (record.NextOut != None)
        {
            _slots[record.NextOut].PreviousOut = record.PreviousOut;
        }

        outgoing.Count--;

        ref var incoming = ref CollectionsMarshal.GetValueRefOrNullRef(_incoming, record.Target);
        if (record.PreviousIn == None)
        {
            incoming.Head = record.NextIn;
        }
        else
        {
            _slots[record.PreviousIn].NextIn = record.NextIn;
        }

        if (record.NextIn != None)
        {
            _slots[record.NextIn].PreviousIn = record.PreviousIn;
        }

        incoming.Count--;

        var last = _active[--_count];
        _active[record.Position] = last;
        _slots[last].Position = record.Position;
        record.Occupied = false;
        LayoutVersion++;
    }

    /// <summary>Settlement of a slot a scope touched: an absent pair now leaves nothing behind. Never allocates.</summary>
    internal void Release(int slot)
    {
        // A slot reserved but never taken holds nothing.
        if (slot >= _used || _slots[slot].Occupied)
        {
            return;
        }

        ref var record = ref _slots[slot];
        _pairs.Remove(new Pair(record.Source, record.Target));
        if (_outgoing.TryGetValue(record.Source, out var outgoing) && outgoing.Count == 0)
        {
            _outgoing.Remove(record.Source);
        }

        if (_incoming.TryGetValue(record.Target, out var incoming) && incoming.Count == 0)
        {
            _incoming.Remove(record.Target);
        }

        record = default;
        _free[_freeCount++] = slot;
    }

    private static void CheckEndpoint<TEndpoint>(EndpointPolicy policy, string side)
        where TEndpoint : unmanaged
    {
        // Refuses the same shapes a value refuses.
        _ = ValueSchema<TEndpoint>.Fields;
        if (Unsafe.SizeOf<TEndpoint>() > Unsafe.SizeOf<FieldValue>())
        {
            throw new SimulationException("schema.unsupported", $"{typeof(TEndpoint).Name}: a relationship endpoint is limited to 16 bytes.");
        }

        var entity = typeof(TEndpoint) == typeof(EntityId);
        if (!Enum.IsDefined(policy) || entity == (policy == EndpointPolicy.Domain))
        {
            throw new SimulationException(
                "relationship.policy",
                entity
                    ? $"An entity {side} is Live or Historical."
                    : $"A {side} of {typeof(TEndpoint).Name} is a Domain identifier.");
        }
    }

    private static WriteStatus Immediate(CommitResult result) =>
        result.Status == CommitStatus.Committed ? WriteStatus.Committed : WriteStatus.Rejected;

    private void CheckIdentity<TEndpoint>(Frame frame, TEndpoint endpoint)
        where TEndpoint : unmanaged
    {
        if (typeof(TEndpoint) == typeof(EntityId))
        {
            var id = Unsafe.As<TEndpoint, EntityId>(ref endpoint);
            if (id.IsNone || id.World != World.Id)
            {
                throw frame.Fail("relationship.endpoint", $"'{Name}' needs an entity of its own world, not {(id.IsNone ? "default" : "a foreign one")}.");
            }
        }
    }

    private void CheckAlive<TEndpoint>(Frame frame, TEndpoint endpoint, EndpointPolicy policy, bool continues)
        where TEndpoint : unmanaged
    {
        if (policy == EndpointPolicy.Live || (policy == EndpointPolicy.Historical && !continues))
        {
            var id = Unsafe.As<TEndpoint, EntityId>(ref endpoint);
            if (!World.Entities.IsAlive(id))
            {
                throw frame.Fail("entity.stale", $"{id} is not alive.");
            }
        }
    }

    private RelationshipJournal<TSource, TTarget, TValue>? ActiveJournal(Frame frame) =>
        frame.ActiveJournalOf(this) as RelationshipJournal<TSource, TTarget, TValue>;

    /// <summary>The slot the next insert will use, with all slot storage for it reserved. Changes no content.</summary>
    private int ReserveSlot()
    {
        if (_freeCount > 0)
        {
            return _free[_freeCount - 1];
        }

        if (_used == _slots.Length)
        {
            var size = Math.Max(16, checked(_used * 2));
            var (values, revisions, touched) = (Values, Revisions, Touched);
            var (slots, active, free) = (_slots, _active, _free);
            Array.Resize(ref values, size);
            Array.Resize(ref revisions, size);
            Array.Resize(ref touched, size);
            Array.Resize(ref slots, size);
            Array.Resize(ref active, size);
            Array.Resize(ref free, size);
            (Values, Revisions, Touched) = (values, revisions, touched);
            (_slots, _active, _free) = (slots, active, free);
            Grew();
        }

        return _used;
    }

    /// <summary>Gives the reserved slot to a new incarnation of a pair. The incarnation is consumed for good.</summary>
    private void TakeSlot(int slot, Pair pair)
    {
        if (slot == _used)
        {
            _used++;
        }
        else
        {
            _freeCount--;
        }

        _slots[slot] = new Slot { Source = pair.Source, Target = pair.Target, Incarnation = ++_incarnations };
        Revisions[slot] = 0;
        _pairs.Add(pair, slot);
    }

    private readonly record struct Pair(TSource Source, TTarget Target);

    private struct Adjacency
    {
        public int Head;
        public int Count;
    }

    private struct Slot
    {
        public TSource Source;
        public TTarget Target;
        public long Incarnation;
        public RelationshipIdentity? Identity;
        public int NextOut;
        public int PreviousOut;
        public int NextIn;
        public int PreviousIn;
        public int Position;
        public bool Occupied;
    }
}

/// <summary>
/// Undo state of one relationship store inside an atomic scope, held under its write or structure claim. An
/// entry is per slot, and a touched slot keeps its pair until settlement, so it is also per pair.
/// </summary>
internal sealed class RelationshipJournal<TSource, TTarget, TValue>(RelationshipStore<TSource, TTarget, TValue> store) : Journal
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private readonly List<Entry> _entries = [];

    public override Store Store => store;

    /// <summary>Records the state before the first change of a slot in this scope.</summary>
    public void Touch(int slot)
    {
        if (store.TouchedRef(slot) != 0)
        {
            return;
        }

        var present = store.IsPresent(slot);
        _entries.Add(new Entry(slot, present, present ? store.ValueRef(slot) : default));
        store.TouchedRef(slot) = _entries.Count;
    }

    /// <summary>Whether a touched slot held a committed relationship when the scope began.</summary>
    public bool WasPresent(int slot) => store.TouchedRef(slot) is var entry && entry != 0 && _entries[entry - 1].WasPresent;

    public override string? Prepare(Frame frame, ref int changes)
    {
        var observed = store.Observers.Length != 0;
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            var present = store.IsPresent(entry.Slot);
            entry.Changed = entry.WasPresent != present ||
                (present && !store.Same(in entry.Before, in store.ValueRef(entry.Slot)));
            if (!entry.Changed)
            {
                continue;
            }

            if (present && store.Violation(in store.ValueRef(entry.Slot)) is { } reason)
            {
                return $"{store.Name}: {reason}";
            }

            changes++;
            if (!observed || !store.Selected(frame, entry.Slot))
            {
                continue;
            }

            var kind = !entry.WasPresent ? MutationKind.RelationshipAdded
                : present ? MutationKind.Changed
                : MutationKind.RelationshipRemoved;
            var record = new MutationRecord(frame, kind, store, store.IdentityOf(entry.Slot), store.RevisionRef(entry.Slot) + 1);
            store.EmitFields(frame.Pending, in record, in entry.Before, in store.ValueRef(entry.Slot));
        }

        return null;
    }

    public override void Publish()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.MarkChanged(entry.Slot);
            if (entry.Changed)
            {
                store.RevisionRef(entry.Slot)++;
            }
        }
    }

    public override void Rollback()
    {
        var entries = CollectionsMarshal.AsSpan(_entries);

        // Removals first; every relink then fits where it was.
        foreach (ref var entry in entries)
        {
            if (!entry.WasPresent && store.IsPresent(entry.Slot))
            {
                store.Unlink(entry.Slot);
            }
        }

        foreach (ref var entry in entries)
        {
            if (!entry.WasPresent)
            {
                continue;
            }

            store.ValueRef(entry.Slot) = entry.Before;
            if (!store.IsPresent(entry.Slot))
            {
                store.Link(entry.Slot);
            }
        }
    }

    public override void Clear()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.TouchedRef(entry.Slot) = 0;

            // Slots become reusable only now, so a scope never gives away one it may still restore.
            store.Release(entry.Slot);
        }

        _entries.Clear();
    }

    private struct Entry(int slot, bool wasPresent, TValue before)
    {
        public readonly int Slot = slot;
        public readonly bool WasPresent = wasPresent;
        public readonly TValue Before = before;
        public bool Changed;
    }
}

/// <summary>
/// Enumerates relationships in no particular order: all of them, those of one source or those to one target.
/// Adding or removing during enumeration fails with <c>enumeration.modified</c>; values may be written.
/// </summary>
public ref struct RelationshipEnumerator<TSource, TTarget, TValue>
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private readonly Frame _frame;
    private readonly RelationshipStore<TSource, TTarget, TValue> _store;
    private readonly RelationshipWalk _walk;
    private readonly int _layout;
    private int _next; // Position in the dense list, or slot of an adjacency list.

    internal RelationshipEnumerator(Frame frame, RelationshipStore<TSource, TTarget, TValue> store, RelationshipWalk walk, int first, int layout)
    {
        _frame = frame;
        _store = store;
        _walk = walk;
        _layout = layout;
        _next = first;
        Current = default;
    }

    public Relationship<TSource, TTarget, TValue> Current { get; private set; }

    public bool MoveNext()
    {
        if (_layout != _store.LayoutVersion)
        {
            throw _frame.Fail("enumeration.modified", $"Members of '{_store.Name}' changed during enumeration.");
        }

        if (_walk == RelationshipWalk.All)
        {
            if (_next >= _store.Count)
            {
                return false;
            }

            Current = _store.At(_store.ActiveAt(_next++));
            return true;
        }

        if (_next < 0)
        {
            return false;
        }

        Current = _store.At(_next);
        _next = _walk == RelationshipWalk.Outgoing ? _store.NextOutgoing(_next) : _store.NextIncoming(_next);
        return true;
    }
}

internal enum RelationshipWalk
{
    All,
    Outgoing,
    Incoming,
}

/// <summary>The relationships of one source or to one target, for <c>foreach</c>.</summary>
public readonly ref struct RelationshipList<TSource, TTarget, TValue>
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private readonly Frame _frame;
    private readonly RelationshipStore<TSource, TTarget, TValue> _store;
    private readonly RelationshipWalk _walk;
    private readonly int _head;
    private readonly int _layout;

    internal RelationshipList(Frame frame, RelationshipStore<TSource, TTarget, TValue> store, RelationshipWalk walk, (int Head, int Count) list)
    {
        _frame = frame;
        _store = store;
        _walk = walk;
        _head = list.Head;
        _layout = store.LayoutVersion;
        Count = list.Count;
    }

    /// <summary>
    /// The degree when the list was obtained. Enumerating after pairs were added or removed since then fails
    /// with <c>enumeration.modified</c>; obtain the list again.
    /// </summary>
    public int Count { get; }

    public RelationshipEnumerator<TSource, TTarget, TValue> GetEnumerator() => new(_frame, _store, _walk, _head, _layout);
}

/// <summary>Read access to a relationship store.</summary>
public readonly ref struct RelationshipReader<TSource, TTarget, TValue>
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private readonly Frame _frame;
    private readonly RelationshipStore<TSource, TTarget, TValue> _store;

    internal RelationshipReader(Frame frame, RelationshipStore<TSource, TTarget, TValue> store)
    {
        _frame = frame;
        _store = store;
    }

    public int Count => _store.Count;

    public RelationshipStorage Storage => _store.Storage;

    public bool Contains(TSource source, TTarget target) => _store.Find(_frame, source, target) >= 0;

    public bool TryGet(TSource source, TTarget target, out TValue value)
    {
        var slot = _store.Find(_frame, source, target);
        value = slot < 0 ? default : _store.ValueRef(slot);
        return slot >= 0;
    }

    public TValue Get(TSource source, TTarget target) =>
        TryGet(source, target, out var value)
            ? value
            : throw _frame.Fail("relationship.missing", $"'{_store.Name}' does not relate {source} to {target}.");

    /// <summary>The relationships of a source.</summary>
    public RelationshipList<TSource, TTarget, TValue> From(TSource source) =>
        new(_frame, _store, RelationshipWalk.Outgoing, _store.Outgoing(_frame, source));

    /// <summary>The relationships to a target.</summary>
    public RelationshipList<TSource, TTarget, TValue> To(TTarget target) =>
        new(_frame, _store, RelationshipWalk.Incoming, _store.Incoming(_frame, target));

    public RelationshipEnumerator<TSource, TTarget, TValue> GetEnumerator() => new(_frame, _store, RelationshipWalk.All, 0, _store.LayoutVersion);
}

/// <summary>
/// Change access to a relationship store. Every change joins the surrounding atomic scope; outside one it is a
/// commit of its own. Adding and removing need a structure claim, writing a value a write claim.
/// </summary>
public readonly ref struct RelationshipWriter<TSource, TTarget, TValue>
    where TSource : unmanaged, IEquatable<TSource>
    where TTarget : unmanaged, IEquatable<TTarget>
    where TValue : unmanaged
{
    private readonly Frame _frame;
    private readonly RelationshipStore<TSource, TTarget, TValue> _store;
    private readonly StoreAccess _access;

    internal RelationshipWriter(Frame frame, RelationshipStore<TSource, TTarget, TValue> store, StoreAccess access)
    {
        _frame = frame;
        _store = store;
        _access = access;
    }

    private RelationshipReader<TSource, TTarget, TValue> Reader => new(_frame, _store);

    public int Count => _store.Count;

    public RelationshipStorage Storage => _store.Storage;

    public bool Contains(TSource source, TTarget target) => Reader.Contains(source, target);

    public bool TryGet(TSource source, TTarget target, out TValue value) => Reader.TryGet(source, target, out value);

    public TValue Get(TSource source, TTarget target) => Reader.Get(source, target);

    public RelationshipList<TSource, TTarget, TValue> From(TSource source) => Reader.From(source);

    public RelationshipList<TSource, TTarget, TValue> To(TTarget target) => Reader.To(target);

    public RelationshipEnumerator<TSource, TTarget, TValue> GetEnumerator() => Reader.GetEnumerator();

    /// <summary>Relates a pair that is not related yet; fails with <c>relationship.exists</c> otherwise.</summary>
    public WriteStatus Add(TSource source, TTarget target, in TValue value) => _store.Add(_frame, _access, source, target, in value);

    /// <summary>Replaces the value of an existing pair.</summary>
    public WriteStatus Set(TSource source, TTarget target, in TValue value) => _store.Set(_frame, source, target, in value);

    /// <summary><see cref="WriteStatus.NoChange"/> when the pair is not related.</summary>
    public WriteStatus Remove(TSource source, TTarget target) => _store.Remove(_frame, _access, source, target);
}
