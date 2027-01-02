using System.Runtime.InteropServices;

namespace Engine.Simulation;

/// <summary>
/// Undo state of one store inside an atomic scope. Writes go straight to the store: the scope holds the
/// write claim until it has committed or rolled back, so nobody else can observe the intermediates.
/// </summary>
internal abstract class Journal
{
    public bool Active { get; set; }

    public abstract Store Store { get; }

    /// <summary>Keys touched so far.</summary>
    public virtual int Count => 0;

    public virtual int KeyAt(int index) => throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Validates the net changes and collects evidence. Returns a rejection reason.</summary>
    public abstract string? Prepare(Frame frame, ref int changes);

    /// <summary>Bumps revisions of changed keys. Cannot fail.</summary>
    public abstract void Publish();

    /// <summary>Restores every touched key. Cannot fail: it only assigns into storage that already exists.</summary>
    public abstract void Rollback();

    public abstract void Clear();
}

internal sealed class Journal<T>(Store<T> store) : Journal
    where T : unmanaged
{
    private readonly List<Entry> _entries = [];

    private const int ChunkSize = 256;

    // Values of a bulk pass that are waiting for their evidence to be delivered.
    private (int Slot, int Key, T Value)[] _deferred = [];
    private int _deferredCount;

    public override Store Store => store;

    public override int Count => _entries.Count;

    public override int KeyAt(int index) => _entries[index].Key;

    /// <summary>False when the scope has not touched the key; otherwise what it held before.</summary>
    public bool TryBefore(int key, out bool present, out EntityId owner, out T value)
    {
        var at = store.TouchedRef(key);
        if (at == 0)
        {
            (present, owner, value) = (false, default, default);
            return false;
        }

        var entry = _entries[at - 1];
        (present, owner, value) = (entry.WasPresent, entry.Owner, entry.Before);
        return true;
    }

    public void BeginDeferred()
    {
        if (_deferred.Length == 0)
        {
            _deferred = new (int, int, T)[ChunkSize];
        }

        _deferredCount = 0;
    }

    /// <summary>True when the chunk is full.</summary>
    public bool Defer(int slot, int key, in T value)
    {
        _deferred[_deferredCount++] = (slot, key, value);
        return _deferredCount == ChunkSize;
    }

    public void ApplyDeferred()
    {
        for (var i = 0; i < _deferredCount; i++)
        {
            ref var entry = ref _deferred[i];
            store.MarkChanged(entry.Key);
            store.ValueRef(entry.Slot) = entry.Value;
            store.RevisionRef(entry.Key)++;
        }

        _deferredCount = 0;
    }

    /// <summary>Records the state before the first change of a key in this scope.</summary>
    public void Touch(int key)
    {
        if (store.TouchedRef(key) != 0)
        {
            return;
        }

        var slot = store.SlotOf(key);
        _entries.Add(slot < 0
            ? new Entry(key, false, default, default)
            : new Entry(key, true, store.OwnerAt(slot), store.ValueRef(slot)));
        store.TouchedRef(key) = _entries.Count;
    }

    public override string? Prepare(Frame frame, ref int changes)
    {
        var observed = store.Observers.Length != 0;
        var index = store.Index;
        index?.BeginPlan();
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            var slot = store.SlotOf(entry.Key);
            var present = slot >= 0;
            var owner = present ? store.OwnerAt(slot) : default;
            var replaced = entry.WasPresent && present && owner != entry.Owner;
            entry.Changed = entry.WasPresent != present || replaced ||
                (present && !store.Same(in entry.Before, in store.ValueRef(slot)));
            if (!entry.Changed)
            {
                continue;
            }

            if (present && store.Violation(in store.ValueRef(slot)) is { } reason)
            {
                return $"{store.Name}: {reason}";
            }

            if (index is not null)
            {
                T value = present ? store.ValueRef(slot) : default;
                if (index.Plan(entry.Key, present, in value) is { } refused)
                {
                    return $"{store.Name}: {refused}";
                }
            }

            changes++;
            if (!observed || !(store.Selected(frame, entry.Key, present ? owner : entry.Owner) ||
                (replaced && store.Selected(frame, entry.Key, entry.Owner))))
            {
                continue;
            }

            var revision = store.RevisionRef(entry.Key) + 1;
            T none = default;
            if (entry.WasPresent && (!present || replaced))
            {
                store.Emit(frame.Pending, frame, MutationKind.ComponentRemoved, entry.Key, entry.Owner, revision, in entry.Before, in none);
            }

            if (present && (!entry.WasPresent || replaced))
            {
                store.Emit(frame.Pending, frame, MutationKind.ComponentAdded, entry.Key, owner, revision, in none, in store.ValueRef(slot));
            }
            else if (present)
            {
                store.Emit(frame.Pending, frame, MutationKind.Changed, entry.Key, owner, revision, in entry.Before, in store.ValueRef(slot));
            }
        }

        index?.Reserve();
        return null;
    }

    public override void Publish()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.MarkChanged(entry.Key);
            if (!entry.Changed)
            {
                continue;
            }

            store.RevisionRef(entry.Key)++;
            if (store.Index is { } index)
            {
                var slot = store.SlotOf(entry.Key);
                T value = slot < 0 ? default : store.ValueRef(slot);
                index.Apply(entry.Key, slot >= 0, in value);
            }
        }
    }

    public override void Rollback()
    {
        var entries = CollectionsMarshal.AsSpan(_entries);

        // Removals first, so re-insertion never exceeds the capacity the scope started with.
        foreach (ref var entry in entries)
        {
            var slot = store.SlotOf(entry.Key);
            if (slot >= 0 && (!entry.WasPresent || store.OwnerAt(slot) != entry.Owner))
            {
                store.RemoveRaw(entry.Key);
            }
        }

        foreach (ref var entry in entries)
        {
            if (!entry.WasPresent)
            {
                continue;
            }

            var slot = store.SlotOf(entry.Key);
            if (slot >= 0)
            {
                store.ValueRef(slot) = entry.Before;
            }
            else
            {
                store.InsertRaw(entry.Key, entry.Owner, in entry.Before);
            }
        }
    }

    public override void Clear()
    {
        foreach (ref var entry in CollectionsMarshal.AsSpan(_entries))
        {
            store.TouchedRef(entry.Key) = 0;
        }

        _entries.Clear();
    }

    private struct Entry(int key, bool wasPresent, EntityId owner, T before)
    {
        public readonly int Key = key;
        public readonly bool WasPresent = wasPresent;
        public readonly EntityId Owner = owner;
        public readonly T Before = before;
        public bool Changed;
    }
}
