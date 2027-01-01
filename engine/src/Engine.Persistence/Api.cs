using Engine.Simulation;

namespace Engine.Persistence;

// What a game sees of persistence. docs/greenfield/persistence.md states what each member does.

/// <summary>How a session writes.</summary>
public sealed record PersistenceOptions
{
    /// <summary>Where the recovery file of a session lives; created when missing.</summary>
    public required string RecoveryDirectory { get; init; }

    /// <summary>Written into saves to show to people; never compared.</summary>
    public required string Build { get; init; }

    /// <summary>The game's own text, needed to compose the game again. The engine only stores it.</summary>
    public string Settings { get; init; } = "";

    /// <summary>The number of copy buffers of 64 KB, at least 4.</summary>
    public int Buffers { get; init; } = 64;

    /// <summary>How long after a consistent point the next pass may begin.</summary>
    public TimeSpan PassPause { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>For tests: told each step of the writer before it happens, on the writer thread.</summary>
    internal Action<string>? Probe { get; init; }

    /// <summary>For tests: the wait after a first failed write.</summary>
    internal TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>One thing that is wrong, with a stable code.</summary>
public sealed record PersistenceIssue(string Code, string Message, string? Store = null, string? Name = null)
{
    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>A session that could not be attached, with everything that is wrong.</summary>
public sealed class PersistenceException : Exception
{
    internal PersistenceException(IReadOnlyList<PersistenceIssue> issues)
        : base(string.Join(Environment.NewLine, issues)) => Issues = issues;

    public IReadOnlyList<PersistenceIssue> Issues { get; }
}

/// <summary>What one call of <see cref="PersistenceSession.Stream"/> did and where saving stands.</summary>
/// <param name="Copied">Bytes copied by this call.</param>
/// <param name="Remaining">An estimate of the bytes that are still to copy.</param>
/// <param name="Point">The instant of the last consistent point; null before the first.</param>
/// <param name="Lag">Simulated time since that point, or since the session was attached.</param>
/// <param name="Held">The clock does not move until more calls have copied the rest.</param>
/// <param name="Error">The last error that keeps a pass from finishing; null after the next success.</param>
public readonly record struct StreamStatus(
    long Copied, long Remaining, SimulationInstant? Point, SimulationDuration Lag, bool Held, PersistenceIssue? Error);

public enum SaveState
{
    Pending,
    Saved,
    Failed,
}

/// <summary>The result of one explicit save, readable from any thread.</summary>
public sealed class SaveTicket
{
    private readonly Lock _gate = new();
    private SaveState _state;
    private SimulationInstant? _instant;
    private PersistenceIssue? _error;

    internal SaveTicket(string path) => Path = path;

    internal string Path { get; }

    public SaveState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>The moment the save shows, once it is fixed.</summary>
    public SimulationInstant? Instant
    {
        get
        {
            lock (_gate)
            {
                return _instant;
            }
        }
    }

    public PersistenceIssue? Error
    {
        get
        {
            lock (_gate)
            {
                return _error;
            }
        }
    }

    internal void Fix(SimulationInstant instant)
    {
        lock (_gate)
        {
            _instant = instant;
        }
    }

    internal void Succeed()
    {
        lock (_gate)
        {
            if (_state == SaveState.Pending)
            {
                _state = SaveState.Saved;
            }
        }
    }

    internal void Fail(string code, string message)
    {
        lock (_gate)
        {
            if (_state == SaveState.Pending)
            {
                _error = new(code, message);
                _state = SaveState.Failed;
            }
        }
    }
}
