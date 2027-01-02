using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>
/// Keeps the recovery database of one running game and writes its saves. Every member is a host call, made from
/// outside operations. <see cref="Pump"/> copies what changed at a settled instant and hands it to a background
/// writer; nothing here waits for the disk except <see cref="Finish"/>, <see cref="End"/> and
/// <see cref="Dispose"/>. See docs/greenfield/persistence.md.
/// </summary>
public sealed class PersistenceSession : IDisposable
{
    private const int PreparedSegments = 16;
    private static readonly TimeSpan LongestRetry = TimeSpan.FromSeconds(30);

    private readonly Lock _host = new();
    private readonly Composition _composition;
    private readonly PersistenceOptions _options;
    private readonly WorkingFile _file;
    private readonly Lease _lease;
    private readonly Writer _writer;
    private readonly SegmentPool _pool;
    private readonly CaptureBatch _batch;
    private readonly SimulationInstant _attached;
    private readonly Action _capture;
    private readonly Action _restore;
    private readonly Dictionary<string, int> _namesCommitted = new(StringComparer.Ordinal);
    private readonly Dictionary<PeriodicSystem, byte[]> _systemNames = [];
    private readonly byte[] _scratch = new byte[4096];

    // How many segments each of the last captures took; buffers beyond the largest of them are dropped.
    private readonly int[] _recent = new int[8];
    private int _recentAt;

    private long _point;
    private long _committedNow;
    private long _committedAt;
    private bool _acknowledged;
    private byte[] _committedPeriodic = [];
    private int _committedPeriodicLength;
    private byte[] _periodic = [];
    private int _periodicLength;

    private long _notBefore;
    private TimeSpan _retry;
    private bool _retrying;
    private PersistenceIssue? _issue;

    private SaveTicket? _ticket;
    private bool _pinned;

    private int _capturedRecords;
    private long _capturedBytes;
    private TimeSpan _captureTime;
    private long _lastCapture;
    private bool _disposed;

    private PersistenceSession(
        Composition composition, PersistenceOptions options, WorkingFile file, Lease lease, Superseded? superseded)
    {
        _composition = composition;
        _options = options;
        _file = file;
        _lease = lease;
        _writer = new(file, options, composition.World.Id, composition.Queues, superseded);
        _pool = new(options.SegmentSize);
        _batch = new(_pool);
        _attached = composition.Clock.Now;
        _retry = options.FirstRetry;
        _capture = Capture;
        _restore = Restore;
        _lastCapture = Stopwatch.GetTimestamp();
    }

    /// <summary>For tests: runs after the records are copied and before the flags are cleared.</summary>
    internal Action? BeforeClear { get; set; }

    /// <summary>For tests: runs after the flags are cleared and before the writer can see the capture.</summary>
    internal Action? BeforePublish { get; set; }

    /// <summary>The recovery database of this session.</summary>
    internal string RecoveryPath => _file.Path;

    internal Writer.Stage Outstanding
    {
        get
        {
            lock (_writer.Gate)
            {
                return _writer.State;
            }
        }
    }

    /// <summary>Where persistence stands, without doing anything.</summary>
    public PersistenceStatus Status
    {
        get
        {
            lock (_host)
            {
                return Snapshot();
            }
        }
    }

    /// <summary>
    /// Starts persisting a composed game, before or after its first advance. Refused with every issue when
    /// something is undeclared or wrong, which leaves the world as it was. The first point is captured by the
    /// following calls of <see cref="Pump"/>.
    /// </summary>
    /// <param name="replaces">A recovery file that was loaded; it is deleted once this session has a point.</param>
    public static PersistenceSession Attach(IPersistentGame game, PersistenceOptions options, SavedFile? replaces = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.RecoveryDirectory);
        ArgumentNullException.ThrowIfNull(options.Build);
        ArgumentNullException.ThrowIfNull(options.Settings);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.CaptureInterval, TimeSpan.Zero);

        Composition? composition = null;
        game.Clock.Persist(() =>
        {
            if (game.Clock.World.Persisted is not null)
            {
                throw new PersistenceException("session.attached", "The world already has a persistence session.");
            }

            List<PersistenceIssue> issues = [];
            composition = Composition.Build(game, issues);
            if (issues.Count != 0)
            {
                throw new PersistenceException(issues);
            }
        });

        // Files are made with nothing held: an attach that fails leaves the world as it was.
        var superseded = replaces is null ? null : Take(replaces);
        Lease? lease = null;
        WorkingFile? file = null;
        try
        {
            (file, lease) = Create(composition!, options);
            var session = new PersistenceSession(composition!, options, file, lease, superseded);
            game.Clock.Persist(session.Install);
            session._pool.Prepare(PreparedSegments);
            session._writer.Start();
            return session;
        }
        catch (Exception exception)
        {
            if (file is not null)
            {
                file.Dispose();
                TryDelete(file.Path);
                lease!.Remove();
            }

            superseded?.Lease.Dispose();
            if (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                throw new PersistenceException("file.write", exception.Message);
            }

            throw;
        }
    }

    /// <summary>
    /// The one call of a frame: takes the outcome of the writer and, when one is due and the instant is settled,
    /// copies what changed and hands it over. It never waits for the writer.
    /// </summary>
    public PersistenceStatus Pump()
    {
        lock (_host)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Step();
            return Snapshot();
        }
    }

    /// <summary>
    /// Saves the current instant, or the next settled one, to a file, replacing it only when the new one is
    /// complete and checked. Writes and the clock are refused from that instant until it is copied. Keep calling
    /// <see cref="Pump"/> until the ticket is no longer pending, or use <see cref="Finish"/>.
    /// </summary>
    public SaveTicket Save(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        lock (_host)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var ticket = new SaveTicket(path);
            if (_ticket is { State: SaveState.Pending })
            {
                ticket.Fail("save.busy", "Another save is pending.");
                return ticket;
            }

            var (full, refused) = Destination.Check(path, _options.RecoveryDirectory);
            if (refused is not null)
            {
                ticket.Fail(refused.Code, refused.Message);
                return ticket;
            }

            ticket.Path = full;
            _ticket = ticket;
            Step();
            return ticket;
        }
    }

    /// <summary>
    /// Drives a pending save to its end, for "save and quit". False when the time is up, or at once while the
    /// instant is not settled; the save then stays pending.
    /// </summary>
    public bool Finish(SaveTicket ticket, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var started = Stopwatch.GetTimestamp();
        while (ticket.State == SaveState.Pending)
        {
            bool unsettled;
            lock (_host)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                Step();
                unsettled = ReferenceEquals(ticket, _ticket) && !_pinned && !ticket.Captured;
            }

            if (ticket.State != SaveState.Pending)
            {
                break;
            }

            if (unsettled || Stopwatch.GetElapsedTime(started) >= timeout)
            {
                return false;
            }

            _writer.Wait(2);
        }

        return true;
    }

    /// <summary>The orderly end: abandons what is outstanding and removes the recovery database.</summary>
    public void End() => Close(delete: true);

    /// <summary>Without <see cref="End"/> the recovery database stays, as after a crash.</summary>
    public void Dispose() => Close(delete: false);

    private static Superseded Take(SavedFile replaces)
    {
        // Refused before anything is held or made: a lease beside a named save would be a change already.
        var (path, refusal) = Destination.CheckReplaced(replaces);
        if (refusal is not null)
        {
            throw new PersistenceException("file.replace", $"'{replaces.Path}' cannot be replaced: {refusal}.");
        }

        var lease = Lease.TryAcquire(path)
            ?? throw new PersistenceException("file.locked", "A running session holds the file to replace.");
        var found = SavedFile.Inspect(path, lease);
        if (found.Problem is not null || found.Session != replaces.Session || found.Point != replaces.Point)
        {
            SavedFile.Release(lease);
            throw new PersistenceException("file.changed", $"'{path}' is no longer the file that was inspected.");
        }

        return new(path, lease, replaces.Session!, found.Point);
    }

    private static (WorkingFile, Lease) Create(Composition composition, PersistenceOptions options)
    {
        Directory.CreateDirectory(options.RecoveryDirectory);
        var session = Guid.NewGuid().ToString("N");
        var path = System.IO.Path.Combine(System.IO.Path.GetFullPath(options.RecoveryDirectory), session + ".recovery");
        var lease = Lease.TryAcquire(path) ?? throw new IOException($"'{path}' is held by another.");
        WorkingFile? file = null;
        try
        {
            file = new WorkingFile(path);
            file.Begin();
            Meta("format", Format.Version);
            Meta("session", session);
            Meta("build", options.Build);
            Meta("settings", options.Settings);
            foreach (var (name, hash) in composition.Save.Maps)
            {
                Meta("map:" + name, hash);
            }

            foreach (var part in composition.Parts)
            {
                if (!part.Scratch)
                {
                    Sqlite.Execute(
                        file.Connection,
                        "INSERT INTO store (id, name, kind, layout) VALUES ($id, $name, $kind, $layout)",
                        ("$id", part.Id),
                        ("$name", part.Name),
                        ("$kind", part.Shape.Kind.ToString()),
                        ("$layout", part.Layout));
                }
            }

            file.Commit();
            return (file, lease);
        }
        catch
        {
            file?.Dispose();
            TryDelete(path);
            lease.Remove();
            throw;
        }

        void Meta(string key, object value) =>
            Sqlite.Execute(file!.Connection, "INSERT INTO meta (key, value) VALUES ($key, $value)", ("$key", key), ("$value", value));
    }

    private static void TryDelete(string path)
    {
        try
        {
            WorkingFile.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It holds no point and is never offered.
        }
    }

    // Flags are allocated for declared saved state only, and all of them or none.
    private void Install()
    {
        var world = _composition.World;
        if (world.Persisted is not null)
        {
            throw new PersistenceException("session.attached", "The world already has a persistence session.");
        }

        if (world.Stores.Count + 1 < _composition.Parts.Length || world.Stores.Count != _composition.Queues.Length)
        {
            throw new PersistenceException("declaration.invalid", "Stores were registered while the session was attached.");
        }

        try
        {
            foreach (var part in _composition.Parts)
            {
                if (part.Store is null)
                {
                    world.Entities.Track();
                }
                else if (!part.Scratch)
                {
                    part.Store.Track();
                }
            }
        }
        catch
        {
            Untrack();
            throw;
        }

        world.Persisted = this;
    }

    private void Untrack()
    {
        _composition.World.Entities.Dirty = null;
        foreach (var part in _composition.Parts)
        {
            part.Store?.Untrack();
        }
    }

    private void Close(bool delete)
    {
        lock (_host)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _composition.Clock.Persist(() =>
            {
                Unpin();
                Untrack();
                _composition.World.Persisted = null;
            });
        }

        // Outside every lock: the writer finishes what it is doing.
        _writer.Stop();
        _ticket?.Fail("save.cancelled", "The session ended before the save was complete.");
        _batch.Reset();
        _file.Dispose();
        if (delete)
        {
            TryDelete(_file.Path);
            _lease.Remove();
        }
        else
        {
            _lease.Dispose();
        }
    }

    private void Unpin()
    {
        if (_pinned)
        {
            _composition.Clock.IsHeld = false;
            _pinned = false;
        }
    }

    private PersistenceStatus Snapshot()
    {
        Writer.Stage stage;
        PersistenceIssue? unresolved;
        lock (_writer.Gate)
        {
            (stage, unresolved) = (_writer.State, _writer.Unresolved);
        }

        var writer = stage switch
        {
            Writer.Stage.Published or Writer.Stage.Writing => unresolved is null ? WriterState.Writing : WriterState.Retrying,
            Writer.Stage.Publishing => WriterState.Publishing,
            _ => _retrying ? WriterState.Retrying : WriterState.Idle,
        };
        SimulationInstant? instant = _point == 0 ? null : new SimulationInstant(_committedNow);
        return new(
            _point,
            instant,
            _composition.Clock.Now - (instant ?? _attached),
            _point == 0 ? null : Stopwatch.GetElapsedTime(_committedAt),
            writer,
            _pinned,
            _capturedRecords,
            _capturedBytes,
            _captureTime,
            (long)_pool.Made * _pool.SegmentSize,
            unresolved ?? _issue);
    }

    private void Step()
    {
        Collect();
        if (_ticket is { State: SaveState.Pending, Captured: false } || Due())
        {
            _composition.Clock.Persist(_capture);
        }
    }

    private bool Due() => Outstanding == Writer.Stage.Free && Stopwatch.GetTimestamp() >= _notBefore;

    private long After(TimeSpan delay) => Stopwatch.GetTimestamp() + (long)(delay.TotalSeconds * Stopwatch.Frequency);

    // Takes what the writer has finished. A commit counts as soon as it is durable, before any publication ends.
    private void Collect()
    {
        Writer.Stage stage;
        bool committed;
        PersistenceIssue? failure;
        lock (_writer.Gate)
        {
            (stage, committed, failure) = (_writer.State, _writer.Committed, _writer.Failure);
        }

        if (stage == Writer.Stage.Free)
        {
            if (_pool.Made > PreparedSegments && Stopwatch.GetElapsedTime(_lastCapture) >= _options.IdleRelease)
            {
                Array.Clear(_recent);
                _pool.Trim(PreparedSegments);
            }

            return;
        }

        if (committed && !_acknowledged)
        {
            _acknowledged = true;
            Acknowledge();
        }

        if (stage != Writer.Stage.Done)
        {
            return;
        }

        if (failure is not null)
        {
            // The captured keys become dirty again, beside whatever changed since.
            _composition.Clock.Persist(_restore);

            // A save that waits for this predecessor is not made from a state the disk refused.
            if (_ticket is { State: SaveState.Pending, Captured: false } ticket)
            {
                ticket.Fail(failure.Code, failure.Message);
                _composition.Clock.Persist(Unpin);
            }

            _issue = failure;
            _retrying = true;
            _notBefore = After(_retry);
            _retry = _retry * 2 < LongestRetry ? _retry * 2 : LongestRetry;
        }

        Recycle();
        _writer.Release();
        _acknowledged = false;
    }

    private void Acknowledge()
    {
        if (_batch.Writes)
        {
            _point = _batch.Point;
            _committedNow = _batch.Now;
            _committedAt = Stopwatch.GetTimestamp();
            if (_committedPeriodic.Length < _batch.PeriodicLength)
            {
                _committedPeriodic = new byte[_batch.PeriodicLength];
            }

            _batch.Periodic.AsSpan(0, _batch.PeriodicLength).CopyTo(_committedPeriodic);
            _committedPeriodicLength = _batch.PeriodicLength;
            foreach (var row in _batch.Names)
            {
                _namesCommitted[row.List] = _namesCommitted.GetValueOrDefault(row.List) + 1;
            }
        }

        _issue = null;
        _retrying = false;
        _retry = _options.FirstRetry;
        _notBefore = After(_options.CaptureInterval);
    }

    // Under exclusive access: a failed write gives its keys back, deletions among them.
    private void Restore()
    {
        var records = _batch.Records;
        records.Rewind();
        foreach (var run in _batch.Runs)
        {
            DirtyFlags.Restore(FlagsOf(run.Part)!, records, run.Records, _scratch);
        }
    }

    private byte[]? FlagsOf(Part part) =>
        part.Store is null ? _composition.World.Entities.Dirty : part.Scratch ? null : part.Store.Dirty;

    private void Recycle()
    {
        var used = _batch.Records.Segments;
        var writes = _batch.Writes;
        _batch.Reset();
        if (writes)
        {
            _recent[_recentAt] = used;
            _recentAt = (_recentAt + 1) % _recent.Length;
            var keep = PreparedSegments;
            foreach (var segments in _recent)
            {
                keep = Math.Max(keep, segments);
            }

            _pool.Trim(keep);
        }
    }

    // Under the coordinator's lock with nothing else admitted. Memory only.
    private void Capture()
    {
        var clock = _composition.Clock;
        var ticket = _ticket is { State: SaveState.Pending, Captured: false } ? _ticket : null;
        if (ticket is not null)
        {
            if (clock.Fault is not null)
            {
                ticket.Fail("save.faulted", "The world has a fault that was not acknowledged.");
                Unpin();
                ticket = null;
            }
            else if (!_pinned && clock.IsSettled)
            {
                // The instant of the save is this one: nothing may change it until it is copied.
                clock.IsHeld = true;
                _pinned = true;
                ticket.Fix(clock.Now);
            }
        }

        var saving = ticket is not null && _pinned;
        if (Outstanding != Writer.Stage.Free || !clock.IsSettled || (!saving && Stopwatch.GetTimestamp() < _notBefore))
        {
            return;
        }

        foreach (var part in _composition.Parts)
        {
            if (part.Scratch && !part.Store!.IsEmpty)
            {
                _issue = new("store.scratch", $"Scratch store '{part.Name}' is not empty at a settled instant.", part.Name);
                if (saving)
                {
                    ticket!.Fail(_issue.Code, _issue.Message);
                    Unpin();
                }

                return;
            }
        }

        if (_issue?.Code == "store.scratch")
        {
            _issue = null;
        }

        Schedules();
        if (!Changed())
        {
            if (saving)
            {
                // The committed point is this instant exactly: publish it without writing again.
                _batch.Point = _point;
                _batch.Save = ticket;
                _writer.Publish(_batch);
                ticket!.MarkCaptured();
                Unpin();
            }
            else
            {
                _notBefore = After(_options.CaptureInterval);
            }

            return;
        }

        Copy(saving ? ticket : null);
        if (saving)
        {
            // Captured, or failed and reported: either way the pause has done its work.
            Unpin();
        }
    }

    private bool Changed()
    {
        if (_point == 0 || _composition.Clock.Now.Ticks != _committedNow ||
            !_periodic.AsSpan(0, _periodicLength).SequenceEqual(_committedPeriodic.AsSpan(0, _committedPeriodicLength)))
        {
            return true;
        }

        foreach (var part in _composition.Parts)
        {
            if (FlagsOf(part) is { } flags && flags.AsSpan().ContainsAnyExcept((byte)0))
            {
                return true;
            }
        }

        foreach (var (list, names) in _composition.Save.Lists)
        {
            if (names.Names.Count != _namesCommitted.GetValueOrDefault(list))
            {
                return true;
            }
        }

        return false;
    }

    // Ownership of the changes passes from the flags to the batch here: copy, clear, then let the writer see it.
    private void Copy(SaveTicket? ticket)
    {
        var started = Stopwatch.GetTimestamp();
        var cleared = false;
        try
        {
            _batch.Point = _point + 1;
            _batch.Now = _composition.Clock.Now.Ticks;
            _batch.Writes = true;
            _batch.Save = ticket;
            foreach (var part in _composition.Parts)
            {
                if (part.Scratch)
                {
                    continue;
                }

                var records = part.Store is null
                    ? _composition.World.Entities.CaptureDirty(_batch.Records)
                    : part.Store.CaptureDirty(_batch.Records);
                if (records != 0)
                {
                    _batch.Runs.Add(new(part, records));
                }
            }

            NewNames();
            if (_batch.Periodic.Length < _periodicLength)
            {
                _batch.Periodic = new byte[_periodicLength];
            }

            _periodic.AsSpan(0, _periodicLength).CopyTo(_batch.Periodic);
            _batch.PeriodicLength = _periodicLength;
            BeforeClear?.Invoke();
            foreach (var run in _batch.Runs)
            {
                Array.Clear(FlagsOf(run.Part)!);
            }

            cleared = true;
            BeforePublish?.Invoke();
        }
        catch (Exception exception)
        {
            // Nothing was handed over: the flags keep, or get back, every change.
            if (cleared)
            {
                Restore();
            }

            _batch.Reset();
            _issue = new("capture.failed", $"The changes could not be copied: {exception.Message}");
            _retrying = true;
            _notBefore = After(_retry);
            if (ticket is not null)
            {
                ticket.Fail(_issue.Code, _issue.Message);
                Unpin();
            }

            return;
        }

        _capturedRecords = _batch.RecordCount;
        _capturedBytes = _batch.Records.Length;
        _captureTime = Stopwatch.GetElapsedTime(started);
        _lastCapture = Stopwatch.GetTimestamp();
        _writer.Publish(_batch);
        ticket?.MarkCaptured();
    }

    // The count, then for each system: length and name, next due, last success, exhausted.
    private void Schedules()
    {
        var sources = _composition.Clock.Sources;
        var count = 0;
        var length = 4;
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is PeriodicSystem system)
            {
                if (!_systemNames.TryGetValue(system, out var name))
                {
                    _systemNames.Add(system, name = Encoding.UTF8.GetBytes(system.Name));
                }

                count++;
                length += 4 + name.Length + 17;
            }
        }

        if (_periodic.Length < length)
        {
            _periodic = new byte[length];
        }

        var into = _periodic.AsSpan(0, length);
        _periodicLength = length;
        BinaryPrimitives.WriteInt32LittleEndian(into, count);
        into = into[4..];
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i] is PeriodicSystem system)
            {
                var name = _systemNames[system];
                BinaryPrimitives.WriteInt32LittleEndian(into, name.Length);
                name.CopyTo(into[4..]);
                into = into[(4 + name.Length)..];
                BinaryPrimitives.WriteInt64LittleEndian(into, system.NextDue.Ticks);
                BinaryPrimitives.WriteInt64LittleEndian(into[8..], system.LastSuccess.Ticks);
                into[16] = system.IsExhausted ? (byte)1 : (byte)0;
                into = into[17..];
            }
        }
    }

    // Lists only grow while a game runs, so the entries after those already committed are new.
    private void NewNames()
    {
        foreach (var (list, names) in _composition.Save.Lists)
        {
            for (var i = _namesCommitted.GetValueOrDefault(list); i < names.Names.Count; i++)
            {
                var number = names.First + i;
                _batch.Names.Add(new(list, number, names.Names[i], _composition.Fact(list, number)));
            }
        }
    }
}
