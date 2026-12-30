using System.Collections.ObjectModel;
using System.Text.Json;

namespace Engine.Simulation;

public enum MutationKind
{
    EntityCreated,
    EntityDestroyed,
    ComponentAdded,
    ComponentRemoved,

    /// <summary>One field of an existing value changed.</summary>
    Changed,

    /// <summary>Outcome record: an atomic scope or an immediate write was refused. Nothing of it changed.</summary>
    Rejected,

    /// <summary>Outcome record: an atomic scope had no net effect.</summary>
    NoChange,

    /// <summary>Outcome record: an atomic scope was abandoned by an exception. No state changed.</summary>
    Aborted,

    /// <summary>One field of a newly scheduled request.</summary>
    RequestScheduled,

    /// <summary>One changed field of a pending request.</summary>
    RequestRescheduled,

    /// <summary>One field of a request that was cancelled while pending.</summary>
    RequestCancelled,

    /// <summary>A dispatched request finished. The commit id is the one its handler returned.</summary>
    RequestCompleted,

    /// <summary>A dispatched request was refused by its handler and is consumed.</summary>
    RequestRejected,

    /// <summary>The handler of a dispatched request threw. The request is consumed and never retried.</summary>
    RequestFaulted,

    /// <summary>A pair became related: one field of its value, or one record for a value without fields.</summary>
    RelationshipAdded,

    /// <summary>A pair is no longer related: one field of its value, or one record for a value without fields.</summary>
    RelationshipRemoved,

    /// <summary>An entity was given a sequence. <see cref="MutationRecord.Length"/> is what it then held.</summary>
    SequenceAdded,

    /// <summary>An entity's sequence was taken away.</summary>
    SequenceRemoved,

    /// <summary>One field of an element added at <see cref="MutationRecord.Ordinal"/>.</summary>
    SequenceElementAdded,

    /// <summary>One field of the element that was at <see cref="MutationRecord.Ordinal"/>.</summary>
    SequenceElementRemoved,
}

/// <summary>
/// One detached fact. State records describe one field of one committed transition; records of one commit
/// share <see cref="CommitId"/>. <see cref="StreamRevision"/> orders the changes of one (store, key)
/// address, or of one incarnation of a relationship pair. There is no global order between independent
/// commits.
/// </summary>
public readonly struct MutationRecord
{
    private readonly FieldValue _before;
    private readonly FieldValue _after;
    private readonly uint _requestGeneration;

    // One based, so that a record of anything else has no position without being told.
    private readonly int _position;

    // The reason of an outcome, or the identity of a relationship record; no record has both.
    private readonly object? _detail;

    internal MutationRecord(Frame frame, MutationKind kind, Store? store, int key, EntityId subject, long revision, string? reason = null)
    {
        Kind = kind;
        Store = store;
        Key = key;
        Subject = subject;
        StreamRevision = revision;
        At = frame.Stamp.At;
        Correlation = frame.Stamp.Correlation;
        Origin = frame.Origin;
        _detail = reason;
        _requestGeneration = store?.GenerationAt(key) ?? 0;
    }

    /// <summary>A record of one owner's sequence, at one position or about the sequence itself (-1).</summary>
    internal MutationRecord(Frame frame, MutationKind kind, Store store, int key, EntityId owner, long revision, int ordinal, int length)
        : this(frame, kind, store, key, owner, revision)
    {
        _position = ordinal + 1;
        Length = length;
    }

    /// <summary>A relationship record. Its key is no address, so no key range can select it.</summary>
    internal MutationRecord(Frame frame, MutationKind kind, Store store, RelationshipIdentity identity, long revision)
        : this(frame, kind, store, -1, default, revision) => _detail = identity;

    private MutationRecord(in MutationRecord source, FieldDescriptor field, FieldValue before, FieldValue after)
    {
        this = source;
        Field = field;
        _before = before;
        _after = after;
    }

    private MutationRecord(in MutationRecord source, long commitId)
    {
        this = source;
        CommitId = commitId;
    }

    public MutationKind Kind { get; }

    /// <summary>Zero for outcome records.</summary>
    public long CommitId { get; }

    public long StreamRevision { get; }

    public SimulationInstant At { get; }

    public long Correlation { get; }

    /// <summary>Name of the operation that was executing, or <c>setup</c>.</summary>
    public string Origin { get; }

    /// <summary>Null for entity lifecycle and outcome records.</summary>
    public Store? Store { get; }

    /// <summary>Entity index, cell index of a dense store, or slot of a request queue; -1 for a relationship.</summary>
    public int Key { get; }

    /// <summary>The request a record of a request queue is about; default for every other record.</summary>
    public RequestHandle Request => Store?.HandleOf(Key, _requestGeneration) ?? default;

    /// <summary>Default for dense stores, relationships and outcome records.</summary>
    public EntityId Subject { get; }

    /// <summary>Null for lifecycle records, tags without fields and outcomes.</summary>
    public FieldDescriptor? Field { get; }

    public string? Reason => _detail as string;

    /// <summary>The element position of a sequence record; -1 for every other record.</summary>
    public int Ordinal => _position - 1;

    /// <summary>The logical length of the sequence after the commit; zero for every other record.</summary>
    public int Length { get; }

    /// <summary>Whether the record is about a relationship pair.</summary>
    public bool IsRelationship => _detail is RelationshipIdentity;

    /// <summary>Which continuous existence of the pair; zero for every other record.</summary>
    public long Incarnation => Identity?.Incarnation ?? 0;

    public object? BoxedSource => Identity?.BoxedSource;

    public object? BoxedTarget => Identity?.BoxedTarget;

    internal RelationshipIdentity? Identity => _detail as RelationshipIdentity;

    /// <summary>The source of a relationship record, as exactly its registered type.</summary>
    public TSource Source<TSource>()
        where TSource : unmanaged => Pair().Source<TSource>();

    /// <summary>The target of a relationship record, as exactly its registered type.</summary>
    public TTarget Target<TTarget>()
        where TTarget : unmanaged => Pair().Target<TTarget>();

    public bool HasBefore => Field is not null &&
        Kind is MutationKind.Changed or MutationKind.ComponentRemoved or MutationKind.RequestRescheduled or MutationKind.RequestCancelled or
            MutationKind.RelationshipRemoved or MutationKind.SequenceElementRemoved;

    public bool HasAfter => Field is not null &&
        Kind is MutationKind.Changed or MutationKind.ComponentAdded or MutationKind.RequestRescheduled or MutationKind.RequestScheduled or
            MutationKind.RelationshipAdded or MutationKind.SequenceElementAdded;

    public TField Before<TField>()
        where TField : unmanaged => Typed<TField>(HasBefore, _before);

    public TField After<TField>()
        where TField : unmanaged => Typed<TField>(HasAfter, _after);

    public object? BoxedBefore => HasBefore ? Field!.Box(_before) : null;

    public object? BoxedAfter => HasAfter ? Field!.Box(_after) : null;

    public override string ToString() =>
        $"#{CommitId} {Kind} {(Store is null ? Subject.ToString() : IsRelationship ? $"{Store.Name}[{BoxedSource}->{BoxedTarget}#{Incarnation}]" : $"{Store.Name}[{Key}]{(Ordinal < 0 ? string.Empty : $"#{Ordinal}")}")}" +
        $"{(Field is null ? string.Empty : "." + Field.Name)} {BoxedBefore}->{BoxedAfter} by {Origin} at {At.Ticks}{(Reason is null ? string.Empty : ": " + Reason)}";

    internal MutationRecord With(FieldDescriptor field, FieldValue before, FieldValue after) => new(in this, field, before, after);

    internal MutationRecord Committed(long commitId) => new(in this, commitId);

    private RelationshipIdentity Pair() =>
        Identity ?? throw new SimulationException("evidence.type", "Record is not about a relationship.");

    private TField Typed<TField>(bool present, FieldValue value)
        where TField : unmanaged
    {
        if (!present || Field!.ValueType != typeof(TField))
        {
            throw new SimulationException("evidence.type", $"Record has no {typeof(TField).Name} value of that side.");
        }

        return value.As<TField>();
    }
}

/// <summary>Which records a subscription retains. Unset members do not restrict.</summary>
public sealed record MutationFilter
{
    public IReadOnlyCollection<Store>? Stores { get; init; }

    public IReadOnlyCollection<FieldDescriptor>? Fields { get; init; }

    /// <summary>Records of these entities. Relationship records have no subject; select their endpoints.</summary>
    public IReadOnlyCollection<EntityId>? Subjects { get; init; }

    /// <summary>Entity or cell keys. Relationship records have no key and are never selected by it.</summary>
    public KeyRange? Keys { get; init; }

    /// <summary>Relationship records of these sources only. No other state record is selected.</summary>
    public EndpointSet? Sources { get; init; }

    /// <summary>Relationship records of these targets only. No other state record is selected.</summary>
    public EndpointSet? Targets { get; init; }

    /// <summary>Relationship records of these directed pairs only. No other state record is selected.</summary>
    public PairSet? Pairs { get; init; }

    /// <summary>Records of sequence elements at these positions only.</summary>
    public KeyRange? Elements { get; init; }

    /// <summary>Records of these kinds only.</summary>
    public IReadOnlyCollection<MutationKind>? Kinds { get; init; }

    public string? Origin { get; init; }

    public long? Correlation { get; init; }

    /// <summary>Inclusive.</summary>
    public SimulationInstant? From { get; init; }

    /// <summary>Inclusive.</summary>
    public SimulationInstant? To { get; init; }

    /// <summary>Entity creation and destruction. Defaults to on when neither stores nor fields are named.</summary>
    public bool? EntityLifecycle { get; init; }

    /// <summary>
    /// Also retain rejected, aborted and no-op atomic scopes and refused immediate writes (matched by origin,
    /// correlation and time). An immediate write of the current value is reported to its caller only.
    /// </summary>
    public bool Outcomes { get; init; }

    internal bool WantsLifecycle => EntityLifecycle ?? (Stores is null && Fields is null);

    // Built by Detach. Matching reads these; the public collections are read-only views of the same content.

    /// <summary>Stores named directly or through fields. Null selects every store.</summary>
    internal HashSet<Store>? SelectedStores { get; private init; }

    internal HashSet<FieldDescriptor>? SelectedFields { get; private init; }

    private HashSet<EntityId>? SelectedSubjects { get; init; }

    private HashSet<MutationKind>? SelectedKinds { get; init; }

    /// <summary>A copy that shares nothing mutable with the caller, hashed for matching.</summary>
    internal MutationFilter Detach()
    {
        var stores = Stores?.ToHashSet();
        var fields = Fields?.ToHashSet();
        var subjects = Subjects?.ToHashSet();
        var kinds = Kinds?.ToHashSet();
        return this with
        {
            Kinds = kinds is null ? null : new ReadOnlySet<MutationKind>(kinds),
            SelectedKinds = kinds,
            Stores = stores is null ? null : new ReadOnlySet<Store>(stores),
            Fields = fields is null ? null : new ReadOnlySet<FieldDescriptor>(fields),
            Subjects = subjects is null ? null : new ReadOnlySet<EntityId>(subjects),
            SelectedStores = fields?.Select(f => f.Store).Where(s => stores?.Contains(s) ?? true).ToHashSet() ?? stores,
            SelectedFields = fields,
            SelectedSubjects = subjects,
        };
    }

    internal bool Observes(Store store) => SelectedStores is null || SelectedStores.Contains(store);

    /// <summary>The part of the filter that is known before any record of an address is built.</summary>
    internal bool MaySelect(Frame frame, int key, EntityId subject) =>
        SelectsExecution(frame.Origin, frame.Stamp.Correlation, frame.Stamp.At) &&
        (Keys is not { } keys || keys.Contains(key)) &&
        (SelectedSubjects is null || SelectedSubjects.Contains(subject)) &&
        !SelectsByEndpoint;

    /// <summary>The same for a relationship pair, which has neither key nor subject.</summary>
    internal bool MaySelect<TSource, TTarget>(Frame frame, in TSource source, in TTarget target)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget> =>
        SelectsExecution(frame.Origin, frame.Stamp.Correlation, frame.Stamp.At) &&
        Keys is null && SelectedSubjects is null && SelectsEndpoints(in source, in target);

    internal bool SelectsEndpoints<TSource, TTarget>(in TSource source, in TTarget target)
        where TSource : unmanaged, IEquatable<TSource>
        where TTarget : unmanaged, IEquatable<TTarget> =>
        (Sources is null || Sources.Contains(in source)) &&
        (Targets is null || Targets.Contains(in target)) &&
        (Pairs is null || Pairs.Contains(in source, in target));

    private bool SelectsByEndpoint => Sources is not null || Targets is not null || Pairs is not null;

    internal bool Matches(in MutationRecord record)
    {
        if (!SelectsExecution(record.Origin, record.Correlation, record.At) ||
            (SelectedKinds is not null && !SelectedKinds.Contains(record.Kind)) ||
            (Elements is { } elements && (record.Ordinal < 0 || !elements.Contains(record.Ordinal))))
        {
            return false;
        }

        if (record.Kind is MutationKind.Rejected or MutationKind.NoChange or MutationKind.Aborted)
        {
            return Outcomes;
        }

        // Subjects and keys restrict every state record; lifecycle records are keyed by the entity index.
        // Relationship records have neither, and endpoint selections admit nothing but them.
        if (record.Identity is { } identity)
        {
            if (Keys is not null || SelectedSubjects is not null || !identity.SelectedBy(this))
            {
                return false;
            }
        }
        else if (SelectsByEndpoint ||
            (SelectedSubjects is not null && !SelectedSubjects.Contains(record.Subject)) ||
            (Keys is { } keys && !keys.Contains(record.Key)))
        {
            return false;
        }

        if (record.Store is null)
        {
            return WantsLifecycle;
        }

        return Observes(record.Store) &&
            (SelectedFields is null || (record.Field is not null && SelectedFields.Contains(record.Field)));
    }

    private bool SelectsExecution(string origin, long correlation, SimulationInstant at) =>
        (Origin is null || Origin == origin) &&
        (Correlation is not { } wanted || wanted == correlation) &&
        (From is not { } from || at >= from) &&
        (To is not { } to || at <= to);
}

/// <summary>
/// Exact, caller-owned retention of matching records. Nothing is sampled or dropped: memory grows until
/// the owner drains. Records are appended while the publishing operation still holds its claims, so records
/// of one address are retained in commit order. The optional callback runs after the claims are released,
/// one batch at a time and in that same order; it cannot execute operations, and its failures are only
/// recorded here.
/// </summary>
public sealed class MutationSubscription : IDisposable
{
    private const int ChunkSize = 512; // Keeps a chunk below the large object threshold.
    private const int RetainedFaults = 16;

    private readonly SimulationWorld _world;
    private readonly Action<ReadOnlyMemory<MutationRecord>>? _callback;
    private readonly List<MutationRecord[]> _chunks = [];
    private readonly List<Exception> _faults = [];
    private List<MutationRecord> _queued = [];
    private int _count;
    private int _faultCount;
    private bool _dispatching;

    internal MutationSubscription(SimulationWorld world, int id, MutationFilter filter, Action<ReadOnlyMemory<MutationRecord>>? callback)
    {
        _world = world;
        Id = id;
        Filter = filter;
        _callback = callback;
    }

    public MutationFilter Filter { get; }

    public bool IsDisposed { get; private set; }

    public int Count
    {
        get
        {
            lock (Gate)
            {
                return _count;
            }
        }
    }

    /// <summary>Number of callback invocations that threw.</summary>
    public int CallbackFaultCount => Volatile.Read(ref _faultCount);

    /// <summary>The first callback exceptions.</summary>
    public IReadOnlyList<Exception> CallbackFaults
    {
        get
        {
            lock (Gate)
            {
                return [.. _faults];
            }
        }
    }

    internal int Id { get; }

    internal object Gate { get; } = new();

    internal bool HasCallback => _callback is not null;

    /// <summary>A detached copy of everything retained.</summary>
    public MutationRecord[] Snapshot()
    {
        lock (Gate)
        {
            var result = new MutationRecord[_count];
            for (var copied = 0; copied < _count; copied += ChunkSize)
            {
                Array.Copy(_chunks[copied / ChunkSize], 0, result, copied, Math.Min(ChunkSize, _count - copied));
            }

            return result;
        }
    }

    /// <summary>Returns and releases everything retained.</summary>
    public MutationRecord[] Drain()
    {
        lock (Gate)
        {
            var result = Snapshot();
            _count = 0;
            return result;
        }
    }

    /// <summary>Discards retained records on the owner's request. Buffers are reused.</summary>
    public void Clear()
    {
        lock (Gate)
        {
            _count = 0;
        }
    }

    /// <summary>Ends the subscription at a boundary between operations. Retained records stay readable.</summary>
    public void Dispose() => _world.Unsubscribe(this);

    internal void Close() => IsDisposed = true;

    /// <summary>The fallible part of retention. Callers hold <see cref="Gate"/>.</summary>
    internal void Reserve(int more)
    {
        var needed = (_count + more + ChunkSize - 1) / ChunkSize;
        while (_chunks.Count < needed)
        {
            _chunks.Add(new MutationRecord[ChunkSize]);
        }

        if (_callback is not null)
        {
            _queued.EnsureCapacity(_queued.Count + more);
        }
    }

    /// <summary>Appends into reserved space. Callers hold <see cref="Gate"/>.</summary>
    internal void Append(in MutationRecord record)
    {
        _chunks[_count / ChunkSize][_count % ChunkSize] = record;
        _count++;
        if (_callback is not null)
        {
            _queued.Add(record);
        }
    }

    /// <summary>Delivers queued records unless another thread is already doing so, which then takes these too.</summary>
    internal void Dispatch()
    {
        while (true)
        {
            MutationRecord[] batch;
            lock (Gate)
            {
                if (_dispatching || IsDisposed || _queued.Count == 0)
                {
                    return;
                }

                _dispatching = true;
                batch = [.. _queued];
                _queued.Clear();
            }

            try
            {
                _world.InCallback(_callback!, batch);
            }
            catch (Exception exception)
            {
                lock (Gate)
                {
                    _faultCount++;
                    if (_faults.Count < RetainedFaults)
                    {
                        _faults.Add(exception);
                    }
                }
            }
            finally
            {
                lock (Gate)
                {
                    _dispatching = false;
                }
            }
        }
    }
}

/// <summary>On demand, machine readable export of retained evidence.</summary>
public static class MutationExport
{
    public static void WriteJson(Stream stream, IEnumerable<MutationRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartArray();
        foreach (var record in records)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", record.Kind.ToString());
            writer.WriteNumber("commit", record.CommitId);
            writer.WriteNumber("revision", record.StreamRevision);
            writer.WriteNumber("at", record.At.Ticks);
            writer.WriteNumber("correlation", record.Correlation);
            writer.WriteString("origin", record.Origin);
            if (record.Store is not null)
            {
                writer.WriteString("store", record.Store.Name);
                if (!record.IsRelationship)
                {
                    writer.WriteNumber("key", record.Key);
                }

                if (record.Ordinal >= 0)
                {
                    writer.WriteNumber("ordinal", record.Ordinal);
                }

                if (record.Kind is MutationKind.SequenceAdded or MutationKind.SequenceRemoved ||
                    record.Ordinal >= 0)
                {
                    writer.WriteNumber("length", record.Length);
                }
            }

            if (record.Identity is { } identity)
            {
                identity.WriteEndpoints(writer);
                writer.WriteNumber("incarnation", identity.Incarnation);
            }

            if (!record.Request.IsNone)
            {
                writer.WriteString("request", record.Request.ToString());
            }

            if (!record.Subject.IsNone)
            {
                writer.WriteString("subject", record.Subject.ToString());
            }

            if (record.Field is not null)
            {
                writer.WriteString("field", record.Field.Name);
            }

            if (record.HasBefore)
            {
                Write(writer, "before", record.BoxedBefore!);
            }

            if (record.HasAfter)
            {
                Write(writer, "after", record.BoxedAfter!);
            }

            if (record.Reason is not null)
            {
                writer.WriteString("reason", record.Reason);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// An endpoint identifier, from its value schema and never from a <c>ToString</c> of its type: a single
    /// value for a type the schema treats as one, otherwise an object of its leaf fields. Engine identities are
    /// objects of all their parts, world included; only a direct entity endpoint, which the store guarantees to
    /// be of its own world, keeps the string form of <c>subject</c>.
    /// </summary>
    internal static void WriteEndpoint<T>(Utf8JsonWriter writer, string name, in T value)
        where T : unmanaged
    {
        if (typeof(T) == typeof(EntityId))
        {
            Write(writer, name, value);
            return;
        }

        if (ValueSchema<T>.IsScalar)
        {
            WriteIdentifier(writer, name, value);
            return;
        }

        writer.WriteStartObject(name);
        foreach (var field in ValueSchema<T>.Fields)
        {
            WriteIdentifier(writer, field.Name, field.Box(FieldValue.Read(in value, field.Offset, field.Size)));
        }

        writer.WriteEndObject();
    }

    private static void WriteIdentifier(Utf8JsonWriter writer, string name, object value)
    {
        switch (value)
        {
            // Their ToString leaves the world out, and an identifier may hold one of any world.
            case EntityId entity:
                writer.WriteStartObject(name);
                writer.WriteNumber("Index", entity.Index);
                writer.WriteNumber("Generation", entity.Generation);
                writer.WriteNumber("World", entity.World);
                writer.WriteEndObject();
                break;
            case RequestHandle request:
                writer.WriteStartObject(name);
                writer.WriteNumber("Slot", request.Slot);
                writer.WriteNumber("Generation", request.Generation);
                writer.WriteNumber("World", request.World);
                writer.WriteNumber("Queue", request.Queue);
                writer.WriteEndObject();
                break;

            // A surrogate code unit is not text: every one of them would be written as the replacement character.
            case char unit when char.IsSurrogate(unit):
                writer.WriteNumber(name, unit);
                break;
            default:
                Write(writer, name, value);
                break;
        }
    }

    private static void Write(Utf8JsonWriter writer, string name, object value)
    {
        // Non-finite numbers have no JSON literal and are written as strings.
        switch (value)
        {
            case bool flag:
                writer.WriteBoolean(name, flag);
                break;
            case float number when float.IsFinite(number):
                writer.WriteNumber(name, number);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumber(name, number);
                break;
            case sbyte or byte or short or ushort or int or uint or long:
                writer.WriteNumber(name, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case ulong number:
                writer.WriteNumber(name, number);
                break;
            case decimal number:
                writer.WriteNumber(name, number);
                break;
            case SimulationInstant instant:
                writer.WriteNumber(name, instant.Ticks);
                break;
            case SimulationDuration duration:
                writer.WriteNumber(name, duration.Microseconds);
                break;
            default:
                writer.WriteString(name, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
        }
    }
}
