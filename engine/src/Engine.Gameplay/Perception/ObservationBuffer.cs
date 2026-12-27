using Engine.Simulation;

namespace Engine.Gameplay.Perception;

/// <summary>
/// Which evaluation a batch of observations belongs to: the semantic instant and the coordinator's
/// discriminator, which is the request being handled or default for a periodic occurrence.
/// </summary>
public readonly record struct SensoryOccurrence(SimulationInstant At, RequestHandle Request = default)
{
    /// <summary>The occurrence of the running execution.</summary>
    public static SensoryOccurrence Of(SimContext context) => new(context.Now, context.Request);
}

/// <summary>
/// Reusable transient hand over from one evaluation to one acquisition. It is not state: nothing of it is
/// authoritative, observed or persisted. One producing operation fills it and publishes on success; the
/// matching occurrence takes it at most once. Coordinator predecessors (<c>after</c>) order the two.
/// Output of an earlier instant can no longer be taken and is dropped by the next fill; output of the same
/// instant is never overwritten.
/// </summary>
public sealed class ObservationBuffer<T>
    where T : unmanaged
{
    private const int Empty = 0;
    private const int Filling = 1;
    private const int Published = 2;
    private const int Taken = 3;

    private T[] _items;
    private int _count;
    private int _state;
    private string? _producer;
    private SensoryOccurrence _occurrence;

    public ObservationBuffer(int capacity = 16) => _items = new T[Math.Max(1, capacity)];

    public int Capacity => _items.Length;

    public bool HasPending => Volatile.Read(ref _state) == Published;

    /// <summary>Batches published.</summary>
    public long PublishedBatches { get; private set; }

    /// <summary>Batches taken by their acquisition, whether it then committed or not.</summary>
    public long TakenBatches { get; private set; }

    /// <summary>Fills abandoned without publishing: failed or refused evaluations.</summary>
    public long DiscardedFills { get; private set; }

    /// <summary>Published batches nothing took before their instant passed.</summary>
    public long ExpiredBatches { get; private set; }

    /// <summary>Fills refused because output of the same instant was still in use.</summary>
    public long RefusedFills { get; private set; }

    /// <summary>
    /// Starts this occurrence's output. Check <see cref="ObservationFill{T}.IsOpen"/>: it is false while the
    /// buffer still holds output of the same instant. Dispose without
    /// <see cref="ObservationFill{T}.Publish"/>, as an exception does, discards everything.
    /// </summary>
    public ObservationFill<T> Begin(SimContext context)
    {
        var occurrence = SensoryOccurrence.Of(context);
        var producer = Interlocked.CompareExchange(ref _producer, context.Origin, null);
        if (producer is not null && producer != context.Origin)
        {
            throw new SimulationException("perception.producer", $"The buffer of '{producer}' cannot be filled by '{context.Origin}'.");
        }

        var state = Volatile.Read(ref _state);
        var expired = state == Published && _occurrence.At < occurrence.At;
        if ((state != Empty && !expired) || Interlocked.CompareExchange(ref _state, Filling, state) != state)
        {
            RefusedFills++;
            return default;
        }

        ExpiredBatches += expired ? 1 : 0;
        _occurrence = occurrence;
        _count = 0;
        return new ObservationFill<T>(this);
    }

    /// <summary>
    /// Takes the output of one occurrence of the current instant, once. When there is none, because the
    /// evaluation failed, was refused, or the batch was already taken, <see cref="ObservationBatch{T}.Found"/>
    /// is false. Disposing the batch drops it, whatever became of the acquisition.
    /// </summary>
    public ObservationBatch<T> Take(SimContext context, SensoryOccurrence occurrence)
    {
        if (occurrence.At != context.Now || Volatile.Read(ref _state) != Published || _occurrence != occurrence ||
            Interlocked.CompareExchange(ref _state, Taken, Published) != Published)
        {
            return default;
        }

        TakenBatches++;
        return new ObservationBatch<T>(this);
    }

    internal ReadOnlySpan<T> Items => _items.AsSpan(0, _count);

    internal void Add(in T item)
    {
        if (_count == _items.Length)
        {
            Array.Resize(ref _items, checked(_count * 2));
        }

        _items[_count++] = item;
    }

    internal void Publish()
    {
        PublishedBatches++;
        Volatile.Write(ref _state, Published);
    }

    internal void CloseFill()
    {
        if (Volatile.Read(ref _state) == Filling)
        {
            DiscardedFills++;
            _count = 0;
            Volatile.Write(ref _state, Empty);
        }
    }

    internal void CloseBatch()
    {
        _count = 0;
        Volatile.Write(ref _state, Empty);
    }
}

/// <summary>The producer's exclusive access to a buffer for one occurrence.</summary>
public ref struct ObservationFill<T>
    where T : unmanaged
{
    private ObservationBuffer<T>? _buffer;

    internal ObservationFill(ObservationBuffer<T> buffer) => _buffer = buffer;

    public readonly bool IsOpen => _buffer is not null;

    public readonly void Add(in T item) => Open().Add(in item);

    /// <summary>The last step of a successful evaluation.</summary>
    public void Publish()
    {
        Open().Publish();
        _buffer = null;
    }

    public void Dispose()
    {
        _buffer?.CloseFill();
        _buffer = null;
    }

    private readonly ObservationBuffer<T> Open() =>
        _buffer ?? throw new SimulationException("perception.closed", "The fill was refused, published or disposed.");
}

/// <summary>A taken batch; dispose it when the acquisition is done with it.</summary>
public ref struct ObservationBatch<T>
    where T : unmanaged
{
    private ObservationBuffer<T>? _buffer;

    internal ObservationBatch(ObservationBuffer<T> buffer) => _buffer = buffer;

    public readonly bool Found => _buffer is not null;

    public readonly ReadOnlySpan<T> Items => _buffer is null ? default : _buffer.Items;

    public void Dispose()
    {
        _buffer?.CloseBatch();
        _buffer = null;
    }
}
