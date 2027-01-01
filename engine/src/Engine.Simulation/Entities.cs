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

    /// <summary>One byte per block of slots; null while the world is not persisted.</summary>
    internal byte[]? Dirty;

    internal int BlockShift;

    public int KeyBound { get; private set; }

    public int Count { get; private set; }

    internal int KeyCapacity => _generations.Length;

    internal int BlockCount(int shift) => (int)(((long)KeyCapacity + (1 << shift) - 1) >> shift);

    internal void Track(int shift)
    {
        BlockShift = shift;
        Dirty = new byte[BlockCount(shift)];
        Dirty.AsSpan().Fill(1);
    }

    internal int MeasureBlock(int first, int end, out int rows)
    {
        rows = Math.Max(0, Math.Min(end, KeyBound) - first);
        return rows * 13;
    }

    internal void CopyBlock<TSink>(int first, int end, TSink sink)
        where TSink : IBlockSink
    {
        for (var index = first; index < Math.Min(end, KeyBound); index++)
        {
            sink.Value(in index);
            sink.Value(in _generations[index]);
            sink.Value(in _issued[index]);
            sink.Value(_alive[index] ? (byte)1 : (byte)0);
        }
    }

    private void MarkChanged(int index)
    {
        if (Dirty is { } dirty && dirty[index >> BlockShift] == 0)
        {
            dirty[index >> BlockShift] = 1;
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
                    Array.Resize(ref dirty, BlockCount(BlockShift));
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
