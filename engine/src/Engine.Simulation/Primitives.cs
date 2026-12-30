namespace Engine.Simulation;

/// <summary>Stable entity identity. A reused slot gets a new generation, so an old id never names a new entity.</summary>
public readonly record struct EntityId
{
    internal EntityId(int index, uint generation, int world)
    {
        Index = index;
        Generation = generation;
        World = world;
    }

    /// <summary>Slot index; the key of this entity in component stores and partitions.</summary>
    public int Index { get; }

    public uint Generation { get; }

    internal int World { get; }

    /// <summary>True for <c>default</c>, which never names an entity.</summary>
    public bool IsNone => Generation == 0;

    public override string ToString() => IsNone ? "entity:none" : $"entity:{Index}.{Generation}";
}

/// <summary>
/// Semantic simulation time, unrelated to wall time. In a coordinated world (see
/// <see cref="SimulationCoordinator"/>) a tick is one microsecond since the world origin; in a standalone world
/// the caller supplies stamps and owns their meaning. Arithmetic is checked.
/// </summary>
public readonly record struct SimulationInstant(long Ticks) : IComparable<SimulationInstant>
{
    public static SimulationInstant Zero => default;

    public static SimulationInstant operator +(SimulationInstant instant, SimulationDuration duration) =>
        new(checked(instant.Ticks + duration.Microseconds));

    public static SimulationInstant operator -(SimulationInstant instant, SimulationDuration duration) =>
        new(checked(instant.Ticks - duration.Microseconds));

    public static SimulationDuration operator -(SimulationInstant later, SimulationInstant earlier) =>
        new(checked(later.Ticks - earlier.Ticks));

    public int CompareTo(SimulationInstant other) => Ticks.CompareTo(other.Ticks);

    public static bool operator <(SimulationInstant left, SimulationInstant right) => left.Ticks < right.Ticks;

    public static bool operator >(SimulationInstant left, SimulationInstant right) => left.Ticks > right.Ticks;

    public static bool operator <=(SimulationInstant left, SimulationInstant right) => left.Ticks <= right.Ticks;

    public static bool operator >=(SimulationInstant left, SimulationInstant right) => left.Ticks >= right.Ticks;
}

/// <summary>A span of semantic time in whole microseconds. Arithmetic is checked; units are always explicit.</summary>
public readonly record struct SimulationDuration(long Microseconds) : IComparable<SimulationDuration>
{
    public static SimulationDuration Zero => default;

    public static SimulationDuration FromMicroseconds(long microseconds) => new(microseconds);

    public static SimulationDuration FromMilliseconds(long milliseconds) => new(checked(milliseconds * 1_000));

    public static SimulationDuration FromSeconds(long seconds) => new(checked(seconds * 1_000_000));

    public static SimulationDuration operator +(SimulationDuration left, SimulationDuration right) =>
        new(checked(left.Microseconds + right.Microseconds));

    public static SimulationDuration operator -(SimulationDuration left, SimulationDuration right) =>
        new(checked(left.Microseconds - right.Microseconds));

    public static SimulationDuration operator *(SimulationDuration duration, long factor) =>
        new(checked(duration.Microseconds * factor));

    public int CompareTo(SimulationDuration other) => Microseconds.CompareTo(other.Microseconds);

    public static bool operator <(SimulationDuration left, SimulationDuration right) => left.Microseconds < right.Microseconds;

    public static bool operator >(SimulationDuration left, SimulationDuration right) => left.Microseconds > right.Microseconds;

    public static bool operator <=(SimulationDuration left, SimulationDuration right) => left.Microseconds <= right.Microseconds;

    public static bool operator >=(SimulationDuration left, SimulationDuration right) => left.Microseconds >= right.Microseconds;
}

/// <summary>When and on whose behalf an execution request runs.</summary>
public readonly record struct ExecutionStamp(SimulationInstant At, long Correlation = 0)
{
    public static ExecutionStamp AtTick(long ticks, long correlation = 0) => new(new SimulationInstant(ticks), correlation);
}

/// <summary>Half-open key range <c>[Start, End)</c>: entity indices for components, cell indices for dense stores.</summary>
public readonly record struct KeyRange
{
    public KeyRange(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfLessThan(end, start);
        Start = start;
        End = end;
    }

    public int Start { get; }

    public int End { get; }

    public static KeyRange All => new(0, int.MaxValue);

    public bool IsEmpty => Start == End;

    public bool Contains(int key) => key >= Start && key < End;

    public bool Overlaps(KeyRange other) => Math.Max(Start, other.Start) < Math.Min(End, other.End);

    /// <summary>Splits <c>[0, count)</c> into <paramref name="parts"/> ranges. The last range is open ended.</summary>
    public static KeyRange[] Partition(int count, int parts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfLessThan(parts, 1);
        var ranges = new KeyRange[parts];
        var size = Math.Max(1, (count + parts - 1) / parts);
        for (var i = 0; i < parts; i++)
        {
            var start = (int)Math.Min((long)i * size, int.MaxValue);
            var end = i == parts - 1 ? int.MaxValue : (int)Math.Min((long)(i + 1) * size, int.MaxValue);
            ranges[i] = new KeyRange(start, end);
        }

        return ranges;
    }
}

/// <summary>A rejected use of the simulation core. <see cref="Code"/> is stable.</summary>
public sealed class SimulationException : Exception
{
    public SimulationException(string code, string message)
        : base($"{code}: {message}")
    {
        Code = code;
    }

    public SimulationException()
        : this("simulation.error", "Simulation error.")
    {
    }

    public SimulationException(string message)
        : this("simulation.error", message)
    {
    }

    public SimulationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Code = "simulation.error";
    }

    public string Code { get; }
}

public enum WriteStatus
{
    /// <summary>The value already was what was written (bitwise, field by field).</summary>
    NoChange,

    /// <summary>Published immediately.</summary>
    Committed,

    /// <summary>Applied inside an atomic scope; published only if the scope commits.</summary>
    Staged,

    /// <summary>A store invariant refused the value; nothing changed.</summary>
    Rejected,
}

public enum CommitStatus
{
    /// <summary>Published.</summary>
    Committed,

    /// <summary>The scope's net effect was nothing.</summary>
    NoChange,

    /// <summary>Refused by the body or a store invariant; nothing was published.</summary>
    Rejected,

    /// <summary>A nested scope joined its parent; nothing is published until the parent commits.</summary>
    Staged,
}

/// <summary>Outcome of an atomic scope. <see cref="CommitId"/> is zero unless committed.</summary>
public readonly record struct CommitResult(CommitStatus Status, long CommitId, string? Reason)
{
    public bool IsCommitted => Status == CommitStatus.Committed;
}

/// <summary>What an atomic scope body decides.</summary>
public readonly record struct Decision
{
    private Decision(string reason) => RejectionReason = reason;

    public string? RejectionReason { get; }

    public static Decision Commit => default;

    public static Decision Reject(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new Decision(reason);
    }
}
