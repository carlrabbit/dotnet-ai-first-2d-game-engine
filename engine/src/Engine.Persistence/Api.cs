using Engine.Simulation;

namespace Engine.Persistence;

// What a game sees of persistence. docs/greenfield/persistence.md states what each member does.

/// <summary>How a session writes.</summary>
public sealed record PersistenceOptions
{
    /// <summary>Where the recovery database of a session lives; created when missing.</summary>
    public required string RecoveryDirectory { get; init; }

    /// <summary>Written into saves to show to people; never compared.</summary>
    public required string Build { get; init; }

    /// <summary>The game's own text, needed to compose the game again. The engine only stores it.</summary>
    public string Settings { get; init; } = "";

    /// <summary>
    /// The least real time from a committed point to the next capture. The first point and an explicit save do
    /// not wait for it.
    /// </summary>
    public TimeSpan CaptureInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>For tests: told each step of the writer before it happens, on the writer thread.</summary>
    internal Action<string>? Probe { get; init; }

    /// <summary>For tests and measurement: the wait after a first failed write.</summary>
    internal TimeSpan FirstRetry { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The size of one capture buffer segment.</summary>
    internal int SegmentSize { get; init; } = 64 * 1024;

    /// <summary>How long without a capture until buffers beyond the first ones are dropped.</summary>
    internal TimeSpan IdleRelease { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>One thing that is wrong, with a stable code.</summary>
public sealed record PersistenceIssue(string Code, string Message, string? Store = null, string? Name = null)
{
    public override string ToString() => $"{Code}: {Message}";
}

/// <summary>A session that could not be attached, or a file that could not be deleted, with what is wrong.</summary>
public sealed class PersistenceException : Exception
{
    internal PersistenceException(IReadOnlyList<PersistenceIssue> issues)
        : base(string.Join(Environment.NewLine, issues)) => Issues = issues;

    internal PersistenceException(string code, string message)
        : this([new PersistenceIssue(code, message)])
    {
    }

    public IReadOnlyList<PersistenceIssue> Issues { get; }
}

public enum WriterState
{
    /// <summary>Nothing is outstanding.</summary>
    Idle,

    /// <summary>A capture is being written.</summary>
    Writing,

    /// <summary>A committed point is being published as a named save.</summary>
    Publishing,

    /// <summary>The last attempt failed and the next one waits.</summary>
    Retrying,
}

/// <summary>Where persistence stands. Reading it costs nothing that grows with the world.</summary>
/// <param name="Point">The number of the last committed point; 0 while nothing can be recovered.</param>
/// <param name="Instant">The simulated moment of that point.</param>
/// <param name="Lag">Simulated time since that point, or since the session was attached.</param>
/// <param name="SinceCommit">Real time since that point was committed; null before the first.</param>
/// <param name="Paused">An explicit save holds writes and the clock until its instant is captured.</param>
/// <param name="CapturedRecords">Records of the last capture.</param>
/// <param name="CapturedBytes">Their bytes as copied from the stores.</param>
/// <param name="CaptureTime">What that capture took of the host.</param>
/// <param name="BufferBytes">Capture buffers kept at the moment.</param>
/// <param name="Issue">What keeps the next point from being committed; null after a success.</param>
public readonly record struct PersistenceStatus(
    long Point,
    SimulationInstant? Instant,
    SimulationDuration Lag,
    TimeSpan? SinceCommit,
    WriterState Writer,
    bool Paused,
    int CapturedRecords,
    long CapturedBytes,
    TimeSpan CaptureTime,
    long BufferBytes,
    PersistenceIssue? Issue)
{
    /// <summary>Whether a crash now would lose no more than <see cref="Lag"/>.</summary>
    public bool Recoverable => Point != 0;
}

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
    private bool _captured;
    private PersistenceIssue? _error;

    internal SaveTicket(string path) => Path = path;

    internal string Path { get; set; }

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

    /// <summary>The instant is copied: the game may write and advance again while the file is published.</summary>
    public bool Captured
    {
        get
        {
            lock (_gate)
            {
                return _captured;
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

    internal void MarkCaptured()
    {
        lock (_gate)
        {
            _captured = true;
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
