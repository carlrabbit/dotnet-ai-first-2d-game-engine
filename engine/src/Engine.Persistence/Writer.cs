using System.Diagnostics;
using Engine.Simulation;
using Microsoft.Data.Sqlite;

namespace Engine.Persistence;

/// <summary>A recovery database that was loaded and is replaced by the first point of the new session.</summary>
internal sealed record Superseded(string Path, Lease Lease, string Session, long Point);

/// <summary>
/// The one background thread of a session and the single place between it and the host: at most one capture is
/// outstanding. The writer alone uses the database connection and never touches the world.
/// </summary>
internal sealed class Writer
{
    /// <summary>Where the one capture is.</summary>
    public enum Stage
    {
        Free,
        Published,
        Writing,
        Publishing,
        Done,
    }

    private static readonly TimeSpan SwapPatience = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromSeconds(30);
    private const int ScratchKept = 1 << 20;

    private readonly WorkingFile _file;
    private readonly PersistenceOptions _options;
    private readonly int[] _queues;
    private readonly int _world;
    private readonly Thread _thread;
    private readonly Dictionary<Part, RecordEncoder> _encoders = [];
    private byte[] _raw = new byte[64 * 1024];
    private byte[] _encoded = new byte[64 * 1024];
    private int _largest;
    private int _small;
    private long _committed;
    private Superseded? _superseded;

    // Shared with the host and used under the gate. The batch belongs to the writer from Published to Done.
    private CaptureBatch? _batch;
    private bool _stopping;

    public Writer(WorkingFile file, PersistenceOptions options, int world, int[] queues, Superseded? superseded)
    {
        _file = file;
        _options = options;
        _world = world;
        _queues = queues;
        _superseded = superseded;
        _thread = new Thread(Run) { IsBackground = true, Name = "persistence writer" };
    }

    public object Gate { get; } = new();

    public Stage State { get; private set; }

    /// <summary>The outstanding capture is durable, even if its publication is still running.</summary>
    public bool Committed { get; private set; }

    /// <summary>Why the outstanding capture was not written.</summary>
    public PersistenceIssue? Failure { get; private set; }

    /// <summary>A commit whose outcome is not yet known; nothing is written until it is.</summary>
    public PersistenceIssue? Unresolved { get; private set; }

    public void Start() => _thread.Start();

    public void Publish(CaptureBatch batch)
    {
        lock (Gate)
        {
            _batch = batch;
            (Committed, Failure, State) = (false, null, Stage.Published);
            Monitor.PulseAll(Gate);
        }
    }

    /// <summary>The host has taken the outcome; the batch is its own again.</summary>
    public void Release()
    {
        lock (Gate)
        {
            _batch = null;
            (Committed, Failure, State) = (false, null, Stage.Free);
        }
    }

    public void Wait(int milliseconds)
    {
        lock (Gate)
        {
            if (State is not (Stage.Done or Stage.Free))
            {
                Monitor.Wait(Gate, milliseconds);
            }
        }
    }

    /// <summary>
    /// A write in progress completes, one not begun is dropped, and a save not yet renamed is cancelled. Nothing
    /// can interrupt a file operation that the system never returns from.
    /// </summary>
    public void Stop()
    {
        lock (Gate)
        {
            _stopping = true;
            Monitor.PulseAll(Gate);
        }

        if ((_thread.ThreadState & System.Threading.ThreadState.Unstarted) == 0)
        {
            _thread.Join();
        }

        _superseded?.Lease.Dispose();
        _superseded = null;
    }

    private bool Stopping
    {
        get
        {
            lock (Gate)
            {
                return _stopping;
            }
        }
    }

    private void Run()
    {
        while (true)
        {
            CaptureBatch batch;
            lock (Gate)
            {
                while (State != Stage.Published && !_stopping)
                {
                    Monitor.Wait(Gate);
                }

                if (_stopping)
                {
                    return;
                }

                batch = _batch!;
                State = Stage.Writing;
            }

            var save = batch.Save;
            var point = batch.Point;
            var failure = batch.Writes ? Commit(batch) : null;
            lock (Gate)
            {
                (Committed, Failure) = (failure is null, failure);
                if (failure is null && save is not null)
                {
                    State = Stage.Publishing;
                }

                Monitor.PulseAll(Gate);
            }

            if (failure is null)
            {
                Supersede();
            }

            if (save is not null)
            {
                if (failure is null)
                {
                    Publication(save, point);
                }
                else
                {
                    save.Fail(failure.Code, failure.Message);
                }
            }

            lock (Gate)
            {
                State = Stage.Done;
                Monitor.PulseAll(Gate);
            }
        }
    }

    // One transaction for the whole point. Null when it is committed.
    private PersistenceIssue? Commit(CaptureBatch batch)
    {
        var committing = false;
        try
        {
            _options.Probe?.Invoke("write");
            if (_file.InTransaction)
            {
                _file.Rollback();
            }

            _file.Begin();
            Records(batch);
            foreach (var row in batch.Names)
            {
                _file.PutName(row.List, row.Number, row.Name, row.Fact);
            }

            _file.PutPoint(batch.Point, batch.Now, batch.Periodic.AsSpan(0, batch.PeriodicLength));
            _options.Probe?.Invoke("commit");
            committing = true;
            _options.Probe?.Invoke("committing");
            _file.Commit();
            _options.Probe?.Invoke("committed");
            _committed = batch.Point;
            return null;
        }
        catch (ForeignIdentityException foreign)
        {
            TryRollback();
            return new("id.foreign", foreign.Message, foreign.Store);
        }
        catch (Exception exception)
        {
            // Nothing may escape a background thread; whatever failed, the capture is kept by the host.
            if (committing)
            {
                return Resolve(batch.Point, exception);
            }

            TryRollback();
            return new("file.write", exception.Message);
        }
    }

    // COMMIT was called and something failed: the database says which point it holds. Each cycle makes one
    // attempt; while none succeeds the capture stays outstanding and nothing is written.
    private PersistenceIssue? Resolve(long point, Exception cause)
    {
        var delay = _options.FirstRetry;
        var broken = false;
        while (true)
        {
            var found = ReadOutcome(ref broken, ref cause);
            if (found == point)
            {
                _committed = point;
                ClearUnresolved();
                return null;
            }

            if (found == _committed)
            {
                ClearUnresolved();
                return new("file.write", cause.Message);
            }

            if (found is { } other)
            {
                cause = new IOException($"The file holds point {other}, which is neither the last nor the next.");
            }

            lock (Gate)
            {
                Unresolved = new("file.unresolved", $"Whether point {point} was committed cannot be read: {cause.Message}");
                Monitor.PulseAll(Gate);

                // Only Stop ends the wait early.
                var started = Stopwatch.GetTimestamp();
                for (var left = delay; !_stopping && left > TimeSpan.Zero; left = delay - Stopwatch.GetElapsedTime(started))
                {
                    Monitor.Wait(Gate, left);
                }

                if (_stopping)
                {
                    return Unresolved;
                }
            }

            delay = delay * 2 < LongestRetry ? delay * 2 : LongestRetry;
        }
    }

    // One bounded attempt: read on the connection there is; if that fails, open the file again once and read. A
    // connection that failed before is not tried again. Null while the point cannot be read.
    private long? ReadOutcome(ref bool broken, ref Exception cause)
    {
        if (!broken)
        {
            try
            {
                return ReadPoint();
            }
            catch (Exception exception)
            {
                // Nothing may escape a background thread.
                (broken, cause) = (true, exception);
            }
        }

        if (Stopping)
        {
            return null;
        }

        try
        {
            _options.Probe?.Invoke("resolve-reopen");
            _file.Reopen();
            var found = ReadPoint();
            broken = false;
            return found;
        }
        catch (Exception exception)
        {
            cause = exception;
            return null;
        }
    }

    private long ReadPoint()
    {
        _options.Probe?.Invoke("resolve-read");
        _file.Rollback();
        return _file.Point();
    }

    private void ClearUnresolved()
    {
        lock (Gate)
        {
            Unresolved = null;
        }
    }

    private void Records(CaptureBatch batch)
    {
        var records = batch.Records;
        records.Rewind();
        _largest = 0;
        var probe = _options.Probe;
        foreach (var run in batch.Runs)
        {
            var part = run.Part;
            if (!_encoders.TryGetValue(part, out var encoder))
            {
                _encoders.Add(part, encoder = new(part.Shape, part.Name, _world, _queues));
            }

            for (var i = 0; i < run.Records; i++)
            {
                var key = records.TakeInt32();
                var length = records.TakeInt32();
                probe?.Invoke("record");
                if (length < 0)
                {
                    _file.Delete(part.Id, key);
                    continue;
                }

                if (length > _raw.Length)
                {
                    var size = (int)Math.Min(Array.MaxLength, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length));
                    (_raw, _encoded) = (new byte[size], new byte[size]);
                }

                _largest = Math.Max(_largest, length);
                var encoded = encoder.Encode(records.Take(length, _raw), _encoded);
                var payload = _encoded.AsSpan(0, encoded);
                _file.Put(part.Id, key, Format.Crc(part.Id, key, payload), payload);
            }
        }

        // Scratch that one exceptional record grew is not kept for long.
        _small = _raw.Length > ScratchKept && _largest < _raw.Length / 4 ? _small + 1 : 0;
        if (_small >= 8)
        {
            (_raw, _encoded, _small) = (new byte[ScratchKept], new byte[ScratchKept], 0);
        }
    }

    // The loaded database stays until the new one can be recovered.
    private void Supersede()
    {
        if (_superseded is not { } old || _committed == 0)
        {
            return;
        }

        _superseded = null;
        try
        {
            var found = SavedFile.Inspect(old.Path, old.Lease);
            if (found.Session == old.Session && found.Point == old.Point)
            {
                WorkingFile.Delete(old.Path);
                old.Lease.Remove();
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that stays is offered again; it does not harm this session.
        }

        old.Lease.Dispose();
    }

    private void TryRollback()
    {
        try
        {
            _file.Rollback();
        }
        catch (SqliteException)
        {
            // The next attempt rolls back again and reports what is still wrong.
        }
    }

    /// <summary>Copies the committed point beside the save, checks the copy and renames it over the save.</summary>
    private void Publication(SaveTicket ticket, long point)
    {
        var code = "file.write";
        string? copy = null;
        FileStream? owner = null;
        try
        {
            try
            {
                // One publisher of a destination at a time, in this process and others.
                owner = new FileStream(
                    ticket.Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                    FileOptions.DeleteOnClose);
            }
            catch (IOException exception)
            {
                ticket.Fail("file.locked", $"Another save is being written to '{ticket.Path}': {exception.Message}");
                return;
            }

            copy = $"{ticket.Path}.{Guid.NewGuid():N}.tmp";
            _options.Probe?.Invoke("vacuum");
            Sqlite.Execute(_file.Connection, "VACUUM INTO $path", ("$path", copy));

            code = "save.check";
            _options.Probe?.Invoke("verify");
            using (var stream = new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                stream.Flush(flushToDisk: true);
            }

            Verify(copy, point);

            code = "save.swap";
            var started = Stopwatch.GetTimestamp();
            while (true)
            {
                if (Stopping)
                {
                    ticket.Fail("save.cancelled", "The session ended before the save was renamed.");
                    return;
                }

                // The path may have become something else since it was asked for.
                if (Destination.Check(ticket.Path, _options.RecoveryDirectory).Issue is { } refused)
                {
                    ticket.Fail(refused.Code, refused.Message);
                    return;
                }

                try
                {
                    _options.Probe?.Invoke("swap");
                    AtomicFile.Replace(copy, ticket.Path);
                    copy = null;
                    ticket.Succeed();
                    _options.Probe?.Invoke("swapped");
                    return;
                }
                catch (IOException) when (copy is not null && Stopwatch.GetElapsedTime(started) < SwapPatience)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception exception)
        {
            ticket.Fail(code, exception.Message);
        }
        finally
        {
            if (copy is not null)
            {
                TryDelete(copy);
            }

            owner?.Dispose();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A temporary file of its own name that stays harms nothing.
        }
    }

    private void Verify(string copy, long point)
    {
        using var connection = Sqlite.Open(copy, SqliteOpenMode.ReadOnly);
        if (Sqlite.Scalar(connection, "PRAGMA integrity_check") as string != "ok")
        {
            throw new IOException("The copy is not an intact database.");
        }

        if (Sqlite.Scalar(connection, "SELECT value FROM meta WHERE key = 'format'") is not long format ||
            format != Format.Version ||
            Sqlite.Scalar(connection, "SELECT value FROM meta WHERE key = 'point'") is not long found || found != point)
        {
            throw new IOException("The copy does not hold the point that was captured.");
        }

        foreach (var table in (ReadOnlySpan<string>)["meta", "store", "name", "record", "section"])
        {
            var count = $"SELECT count(*) FROM {table}";
            if (!Equals(Sqlite.Scalar(connection, count), Sqlite.Scalar(_file.Connection, count)))
            {
                throw new IOException($"The copy does not hold every row of '{table}'.");
            }
        }

        using (var records = new Statement(connection, "SELECT store_id, record_key, crc, payload FROM record"))
        {
            while (records.Step())
            {
                if (Format.Crc((int)records.Integer(0), (int)records.Integer(1), records.Blob(3)) != records.Integer(2))
                {
                    throw new IOException("A record of the copy has the wrong checksum.");
                }
            }
        }

        using var sections = new Statement(connection, "SELECT crc, data FROM section");
        while (sections.Step())
        {
            if (Format.Crc(sections.Blob(1)) != sections.Integer(0))
            {
                throw new IOException("A section of the copy has the wrong checksum.");
            }
        }
    }
}
