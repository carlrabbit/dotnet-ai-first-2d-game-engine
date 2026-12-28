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
/// The body of an evaluation: it adds what it observed and says whether it succeeded. A rejected result
/// discards the observations, as an exception does.
/// </summary>
public delegate CommitResult ObservationBody<in TArgs, T>(SimContext context, TArgs args, ObservationFill<T> fill)
    where T : unmanaged;

/// <summary>
/// Reusable transient hand over from one evaluation to one acquisition. It is not state: nothing of it is
/// authoritative, observed or persisted. It defines its own single producing operation; what that prepares
/// can be taken only after the whole execution it ran in succeeded, and then at most once, by the matching
/// occurrence. Coordinator predecessors (<c>after</c>) order the two.
/// The storage always has at most one user: the producing execution while filling, then nobody, then the one
/// execution that took the batch, until it disposes the batch or ends. Only output nobody took can expire by
/// its instant. A buffer serves one world, and is produced for outside atomic scopes only.
/// </summary>
public sealed class ObservationBuffer<T> : IExecutionHandoff
    where T : unmanaged
{
    private const long Empty = 0;
    private const long Filling = 1;
    private const long Published = 2;
    private const long Taken = 3;
    private const long StateMask = 3;
    private const long NextGeneration = 4;

    private T[] _items;
    private int _count;

    // Generation and state in one word: a handle is valid while the word is the one it was issued for.
    private long _word;
    private int _producerDefined;
    private long _refusedFills;
    private SimulationWorld? _world;
    private SensoryOccurrence _occurrence;

    public ObservationBuffer(int capacity = 16) => _items = new T[Math.Max(1, capacity)];

    public int Capacity => _items.Length;

    public bool HasPending => (Volatile.Read(ref _word) & StateMask) == Published;

    /// <summary>Batches published.</summary>
    public long PublishedBatches { get; private set; }

    /// <summary>Batches taken by their acquisition, whether it then committed or not.</summary>
    public long TakenBatches { get; private set; }

    /// <summary>Evaluations whose observations were dropped: faulted or rejected.</summary>
    public long DiscardedFills { get; private set; }

    /// <summary>Published batches nothing took before their instant passed.</summary>
    public long ExpiredBatches { get; private set; }

    /// <summary>Evaluations refused because the buffer was still in use.</summary>
    public long RefusedFills => Interlocked.Read(ref _refusedFills);

    /// <summary>
    /// Defines the one operation that fills this buffer; a second definition is refused, whatever its name.
    /// While the buffer is in use, the operation is rejected without running <paramref name="body"/>. It may
    /// be composed into another operation; its observations then stay unavailable until that whole execution
    /// has succeeded. Invoking it inside an atomic scope fails with <c>perception.scope</c>: what a scope
    /// rolls back must not be published. A scope body cannot reach the fill, so none can add from inside one.
    /// </summary>
    public Operation<TArgs, CommitResult> DefineProducer<TArgs>(string name, AccessSet access, ObservationBody<TArgs, T> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var operation = Operation.Define<TArgs, CommitResult>(name, access, (context, args) => Evaluate(context, args, body));
        return Interlocked.Exchange(ref _producerDefined, 1) == 0
            ? operation
            : throw new SimulationException("perception.producer", $"'{name}' cannot produce: the buffer already has its producer.");
    }

    /// <summary>
    /// Takes the output of one occurrence of the current instant, once. When there is none, because the
    /// evaluation failed, was refused, or the batch was already taken, <see cref="ObservationBatch{T}.Found"/>
    /// is false. The batch belongs to the running execution: disposing it, or the end of the execution however
    /// it ends, drops it, whatever became of the acquisition.
    /// </summary>
    public ObservationBatch<T> Take(SimContext context, SensoryOccurrence occurrence)
    {
        // The world is read once and first. Unbound, there is nothing to take, and another world's first
        // evaluation may bind and publish right after this read, so the ownership word must not be consulted.
        var owner = Volatile.Read(ref _world);
        if (owner is null)
        {
            return default;
        }

        if (owner != context.Frame.World)
        {
            throw OtherWorld(context);
        }

        var word = Volatile.Read(ref _word);
        if ((word & StateMask) != Published || occurrence.At != context.Now || _occurrence != occurrence)
        {
            return default;
        }

        var taken = word - Published + Taken;
        if (Interlocked.CompareExchange(ref _word, taken, word) != word)
        {
            return default;
        }

        TakenBatches++;
        context.Frame.HandOff(this, taken);
        return new ObservationBatch<T>(this, taken);
    }

    // A taken batch ends with its execution, a filled one is published or discarded by its outcome.
    void IExecutionHandoff.Settle(long ticket, bool succeeded)
    {
        if ((ticket & StateMask) == Taken)
        {
            Release(ticket);
        }
        else
        {
            Complete(ticket, succeeded);
        }
    }

    internal void Add(long ticket, in T item)
    {
        if (!Holds(ticket))
        {
            throw Closed();
        }

        if (_count == _items.Length)
        {
            Array.Resize(ref _items, checked(_count * 2));
        }

        _items[_count++] = item;
    }

    internal int CountOf(long ticket) => Holds(ticket) ? _count : 0;

    internal T ItemOf(long ticket, int index)
    {
        if (!Holds(ticket))
        {
            throw Closed();
        }

        return (uint)index < (uint)_count ? _items[index] : throw new ArgumentOutOfRangeException(nameof(index));
    }

    internal bool Holds(long ticket) => ticket != 0 && Volatile.Read(ref _word) == ticket;

    internal void Release(long ticket)
    {
        if (Holds(ticket))
        {
            _count = 0;
            Volatile.Write(ref _word, ticket - Taken + Empty);
        }
    }

    private static SimulationException Closed() =>
        new("perception.closed", "The handle no longer owns the buffer: its evaluation or batch has ended.");

    private static SimulationException OtherWorld(SimContext context) =>
        context.Frame.Fail("world.mismatch", "The observation buffer serves another world.");

    private CommitResult Evaluate<TArgs>(SimContext context, TArgs args, ObservationBody<TArgs, T> body)
    {
        if (context.InAtomicScope)
        {
            throw context.Frame.Fail("perception.scope", $"'{context.Origin}' cannot evaluate inside an atomic scope.");
        }

        var world = context.Frame.World;
        if (Interlocked.CompareExchange(ref _world, world, null) is { } owner && owner != world)
        {
            throw OtherWorld(context);
        }

        var ticket = Open(context);
        if (ticket == 0)
        {
            return new CommitResult(CommitStatus.Rejected, 0, "perception.pending: the observation buffer is still in use");
        }

        var handedOff = false;
        try
        {
            var result = body(context, args, new ObservationFill<T>(this, ticket));
            if (result.Status != CommitStatus.Rejected)
            {
                context.Frame.HandOff(this, ticket);
                handedOff = true;
            }

            return result;
        }
        finally
        {
            if (!handedOff)
            {
                Complete(ticket, succeeded: false);
            }
        }
    }

    /// <summary>The ticket of a new generation, or 0 when the buffer is still in use.</summary>
    private long Open(SimContext context)
    {
        var occurrence = SensoryOccurrence.Of(context);
        var word = Volatile.Read(ref _word);
        var state = word & StateMask;

        // Output nobody took by the end of its instant has no user left. A taken batch has one, however late.
        var expired = state == Published && _occurrence.At < occurrence.At;
        var ticket = word - state + NextGeneration + Filling;
        if ((state != Empty && !expired) || Interlocked.CompareExchange(ref _word, ticket, word) != word)
        {
            Interlocked.Increment(ref _refusedFills);
            return 0;
        }

        ExpiredBatches += expired ? 1 : 0;
        _occurrence = occurrence;
        _count = 0;
        return ticket;
    }

    /// <summary>Ends a filling generation, once: later calls with its ticket change nothing.</summary>
    internal void Complete(long ticket, bool succeeded)
    {
        if (!Holds(ticket))
        {
            return;
        }

        if (succeeded)
        {
            PublishedBatches++;
            Volatile.Write(ref _word, ticket - Filling + Published);
        }
        else
        {
            DiscardedFills++;
            _count = 0;
            Volatile.Write(ref _word, ticket - Filling + Empty);
        }
    }
}

/// <summary>
/// What an evaluation adds its observations through. It cannot publish or discard: the outcome of the
/// execution does that. It does not outlive the evaluation body.
/// </summary>
public readonly ref struct ObservationFill<T>
    where T : unmanaged
{
    private readonly ObservationBuffer<T>? _buffer;
    private readonly long _ticket;

    internal ObservationFill(ObservationBuffer<T> buffer, long ticket)
    {
        _buffer = buffer;
        _ticket = ticket;
    }

    public void Add(in T item)
    {
        if (_buffer is null)
        {
            throw new SimulationException("perception.closed", "The fill belongs to no buffer.");
        }

        _buffer.Add(_ticket, in item);
    }
}

/// <summary>
/// A taken batch; dispose it when the acquisition is done with it, or it is dropped when the execution ends.
/// Copies share the one batch: after any of them is disposed, all of them are empty, and none can see or drop
/// a later batch.
/// </summary>
public readonly ref struct ObservationBatch<T>
    where T : unmanaged
{
    private readonly ObservationBuffer<T>? _buffer;
    private readonly long _ticket;

    internal ObservationBatch(ObservationBuffer<T> buffer, long ticket)
    {
        _buffer = buffer;
        _ticket = ticket;
    }

    public bool Found => _buffer is not null && _buffer.Holds(_ticket);

    public int Count => _buffer?.CountOf(_ticket) ?? 0;

    /// <summary>A copy of one observation; refused once the batch has ended.</summary>
    public T this[int index] => _buffer is not null
        ? _buffer.ItemOf(_ticket, index)
        : throw new SimulationException("perception.closed", "No batch was taken.");

    public Enumerator GetEnumerator() => new(this);

    public void Dispose() => _buffer?.Release(_ticket);

    public ref struct Enumerator
    {
        private readonly ObservationBatch<T> _batch;
        private int _index;

        internal Enumerator(ObservationBatch<T> batch)
        {
            _batch = batch;
            _index = -1;
        }

        public readonly T Current => _batch[_index];

        public bool MoveNext() => ++_index < _batch.Count;
    }
}
