namespace Engine.Simulation;

/// <summary>Entity slots. Mutated only under exclusive access, therefore safely readable by any admitted operation.</summary>
internal sealed class EntityTable(int world)
{
    private uint[] _generations = new uint[16];

    // Highest generation ever handed out per slot. Rollback may restore an older generation for a
    // revived entity, but a generation once issued is never issued again.
    private uint[] _issued = new uint[16];
    private bool[] _alive = new bool[16];
    private int[] _free = new int[16];
    private int _freeCount;

    /// <summary>One byte per slot, set by every change; null while the world is not persisted.</summary>
    internal byte[]? Dirty;

    public int KeyBound { get; private set; }

    public int Count { get; private set; }

    /// <summary>Starts tracking with every slot that was ever used flagged.</summary>
    internal void Track()
    {
        var dirty = new byte[_generations.Length];
        dirty.AsSpan(0, KeyBound).Fill(1);
        Dirty = dirty;
    }

    /// <summary>Appends a record for every flagged slot and returns how many. Flags are kept.</summary>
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
                var index = from + System.Numerics.BitOperations.TrailingZeroCount(mask);
                into.Record(index, 9);
                into.Value(in _generations[index]);
                into.Value(in _issued[index]);
                into.Value(_alive[index] ? (byte)1 : (byte)0);
                records++;
            }
        }

        return records;
    }

    private void MarkChanged(int index)
    {
        if (Dirty is { } dirty && dirty[index] == 0)
        {
            dirty[index] = 1;
        }
    }

    public bool IsAlive(EntityId id) =>
        id.World == world && (uint)id.Index < (uint)KeyBound && _alive[id.Index] && _generations[id.Index] == id.Generation;

    public EntityId Current(int index) => new(index, _generations[index], world);

    public EntityId Create()
    {
        int index;
        if (_freeCount > 0)
        {
            index = _free[--_freeCount];
        }
        else
        {
            if (KeyBound == _generations.Length)
            {
                var size = checked(KeyBound * 2);
                Array.Resize(ref _generations, size);
                Array.Resize(ref _issued, size);
                Array.Resize(ref _alive, size);

                // Sized with the table so that freeing a slot can never allocate.
                Array.Resize(ref _free, size);
                if (Dirty is { } dirty)
                {
                    Array.Resize(ref dirty, size);
                    Dirty = dirty;
                }
            }

            index = KeyBound++;
        }

        _generations[index] = ++_issued[index];

        _alive[index] = true;
        MarkChanged(index);
        Count++;
        return Current(index);
    }

    /// <summary>Frees a slot. A slot that has used every generation is retired. Never allocates.</summary>
    public void Destroy(int index)
    {
        _alive[index] = false;
        MarkChanged(index);
        Count--;
        if (_issued[index] != uint.MaxValue)
        {
            _free[_freeCount++] = index;
        }
    }

    /// <summary>
    /// Takes back a creation that is rolled back. The generation stays consumed, so an id that escaped the
    /// rejected scope can never name a later entity.
    /// </summary>
    public void UndoCreate(int index) => Destroy(index);

    /// <summary>Takes back a destruction that is rolled back, restoring the original identity. Never allocates.</summary>
    public void UndoDestroy(EntityId id)
    {
        if (_freeCount > 0 && _free[_freeCount - 1] == id.Index)
        {
            _freeCount--;
        }

        _generations[id.Index] = id.Generation;
        _alive[id.Index] = true;
        Count++;
    }
}
