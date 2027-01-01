using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace Engine.Persistence;

/// <summary>
/// The one background thread of a session. It writes batches in order; a failed one is written again from the
/// same buffers, and only a committed one gives its buffers back.
/// </summary>
internal sealed class Writer
{
    private static readonly TimeSpan LongestRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SwapPatience = TimeSpan.FromSeconds(5);

    private readonly WorkingFile _file;
    private readonly PersistenceOptions _options;
    private readonly int[] _queues;
    private readonly int _world;
    private readonly Thread _thread;

    // Blocks written for the point that is not closed yet, and whether they are empty.
    private readonly Dictionary<(int Part, int Block), bool> _pending = [];
    private readonly Dictionary<Part, RowEncoder> _encoders = [];
    private byte[] _raw = new byte[Batch.BufferSize];
    private byte[] _encoded = new byte[Batch.BufferSize];
    private string? _replaces;

    // Everything below is shared with the host and read under the gate.
    private readonly Queue<Batch> _queue;
    private readonly Stack<Batch> _spare;
    private readonly Stack<byte[]> _free;

    public Writer(WorkingFile file, PersistenceOptions options, int world, int[] queues, string? replaces)
    {
        _file = file;
        _options = options;
        _world = world;
        _queues = queues;
        _replaces = replaces;
        BufferCount = options.Buffers;
        _free = new(options.Buffers);
        _queue = new(options.Buffers + 2);
        _spare = new(options.Buffers + 2);
        for (var i = 0; i < options.Buffers; i++)
        {
            _free.Push(new byte[Batch.BufferSize]);
        }

        for (var i = 0; i < options.Buffers + 2; i++)
        {
            _spare.Push(new Batch());
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "persistence writer" };
    }

    public object Gate { get; } = new();

    public int BufferCount { get; private set; }

    /// <summary>The last consistent point, 0 before the first.</summary>
    public long CommittedPoint { get; private set; }

    public long CommittedNow { get; private set; }

    public long CommittedAt { get; private set; }

    /// <summary>The last write failed and is being retried.</summary>
    public bool Failing { get; private set; }

    public PersistenceIssue? Error { get; private set; }

    /// <summary>Counts passes that had to be thrown away; the session then copies everything again.</summary>
    public int Discarded { get; private set; }

    private bool Stopping { get; set; }

    public void Start() => _thread.Start();

    public void Stop()
    {
        lock (Gate)
        {
            Stopping = true;
            Monitor.PulseAll(Gate);
        }

        if (_thread.ThreadState != System.Threading.ThreadState.Unstarted)
        {
            _thread.Join();
        }

        foreach (var batch in _queue)
        {
            batch.Save?.Fail("save.cancelled", "The session ended before the save was written.");
        }
    }

    public Batch Take()
    {
        lock (Gate)
        {
            return _spare.TryPop(out var batch) ? batch : new Batch();
        }
    }

    /// <summary>Gives back a batch that was not submitted.</summary>
    public void Return(Batch batch)
    {
        lock (Gate)
        {
            Release(batch);
        }
    }

    /// <summary>The bytes the free buffers and the rest of the batch's own can take.</summary>
    public long Capacity(Batch? batch)
    {
        lock (Gate)
        {
            return ((long)_free.Count * Batch.BufferSize) + (batch?.Room ?? 0);
        }
    }

    /// <summary>Gives the batch buffers for this many more bytes, or false when not enough are free.</summary>
    public bool TryReserve(Batch batch, int size)
    {
        lock (Gate)
        {
            if (size > (long)BufferCount * Batch.BufferSize)
            {
                // A single block larger than all buffers together: the pool grows once, when it is all free.
                if (batch.Records.Count != 0 || _free.Count != BufferCount)
                {
                    return false;
                }

                while ((long)BufferCount * Batch.BufferSize < size)
                {
                    _free.Push(new byte[Batch.BufferSize]);
                    BufferCount++;
                }
            }

            var missing = size - batch.Room;
            var need = missing <= 0 ? 0 : (int)((missing + Batch.BufferSize - 1) / Batch.BufferSize);
            if (need > _free.Count)
            {
                return false;
            }

            for (var i = 0; i < need; i++)
            {
                batch.Buffers.Add(_free.Pop());
            }

            return true;
        }
    }

    /// <summary>
    /// Queues a batch, unless a pass was thrown away since the session read <paramref name="discarded"/>: what
    /// it copied then is only part of a pass and must never be written.
    /// </summary>
    public void Submit(Batch batch, int discarded)
    {
        lock (Gate)
        {
            if (discarded != Discarded)
            {
                // Only a discard leads here, and its error stays until a later pass is committed.
                batch.Save?.Fail(Error!.Code, Error.Message);
                Release(batch);
                return;
            }

            _queue.Enqueue(batch);
            Monitor.PulseAll(Gate);
        }
    }

    private void Release(Batch batch)
    {
        foreach (var buffer in batch.Buffers)
        {
            _free.Push(buffer);
        }

        batch.Buffers.Clear();
        batch.Reset();
        _spare.Push(batch);
    }

    private void Run()
    {
        var delay = _options.FirstRetry;
        while (true)
        {
            Batch batch;
            lock (Gate)
            {
                while (_queue.Count == 0 && !Stopping)
                {
                    Monitor.Wait(Gate);
                }

                if (Stopping)
                {
                    return;
                }

                batch = _queue.Peek();
            }

            try
            {
                Write(batch);
            }
            catch (ForeignIdentityException foreign)
            {
                Discard(new("id.foreign", foreign.Message, foreign.Store));
                continue;
            }
            catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
            {
                TryRollback();
                lock (Gate)
                {
                    Failing = true;
                    Error = new("file.write", exception.Message);
                    batch.Save?.Fail("file.write", exception.Message);
                    batch.Save = null;
                    Monitor.PulseAll(Gate);
                    var until = Stopwatch.GetTimestamp();
                    while (!Stopping && Stopwatch.GetElapsedTime(until) < delay)
                    {
                        Monitor.Wait(Gate, delay);
                    }
                }

                delay = delay * 2 < LongestRetry ? delay * 2 : LongestRetry;
                continue;
            }

            delay = _options.FirstRetry;
            var save = batch.Save;
            var point = batch.Point;
            var closes = batch.Closes;
            var now = batch.Now;
            lock (Gate)
            {
                _queue.Dequeue();
                Release(batch);
                Failing = false;
                if (Error?.Code == "file.write" || (closes && Error is not null))
                {
                    Error = null;
                }

                if (closes)
                {
                    CommittedPoint = point;
                    CommittedNow = now;
                    CommittedAt = Stopwatch.GetTimestamp();
                }

                Monitor.PulseAll(Gate);
            }

            if (closes && _replaces is { } replaced)
            {
                _replaces = null;
                TryDelete(replaced);
            }

            if (save is not null)
            {
                Save(save, point);
                lock (Gate)
                {
                    Monitor.PulseAll(Gate);
                }
            }
        }
    }

    private void Write(Batch batch)
    {
        _options.Probe?.Invoke("write");
        _file.Begin();
        var offset = 0;
        foreach (var record in batch.Records)
        {
            if (_raw.Length < record.Length)
            {
                _raw = new byte[Grow(record.Length)];
            }

            batch.Read(offset, _raw.AsSpan(0, record.Length));
            offset += record.Length;
            if (_encoded.Length < RowEncoder.Bound(record.Length))
            {
                _encoded = new byte[Grow(RowEncoder.Bound(record.Length))];
            }

            if (!_encoders.TryGetValue(record.Part, out var encoder))
            {
                _encoders.Add(record.Part, encoder = new(record.Part.Shape, record.Part.Name, _world, _queues));
            }

            var length = encoder.Encode(_raw.AsSpan(0, record.Length), record.Rows, _encoded);
            _file.PutBlock(record.Part.Id, record.Block, batch.Point, _encoded.AsSpan(0, length));
            _pending[(record.Part.Id, record.Block)] = record.Rows == 0;
        }

        if (batch.Closes)
        {
            _options.Probe?.Invoke("close");
            foreach (var ((part, block), empty) in _pending)
            {
                _file.Settle(part, block, batch.Point, empty);
            }

            foreach (var row in batch.Names)
            {
                _file.PutName(row.List, row.Number, row.Name, row.Fact);
            }

            _file.PutPoint(batch.Point, batch.Now, batch.Periodic.AsSpan(0, batch.PeriodicLength));
        }

        _options.Probe?.Invoke("commit");
        _file.Commit();
        if (batch.Closes)
        {
            _pending.Clear();
        }
    }

    private static int Grow(int length) => (int)Math.Min(Array.MaxLength, System.Numerics.BitOperations.RoundUpToPowerOf2((uint)length));

    // The pass cannot be written as it is. Everything queued goes, and the session copies the world again.
    private void Discard(PersistenceIssue error)
    {
        TryRollback();
        lock (Gate)
        {
            while (_queue.TryDequeue(out var batch))
            {
                batch.Save?.Fail(error.Code, error.Message);
                Release(batch);
            }

            Error = error;
            Discarded++;
            Monitor.PulseAll(Gate);
        }
    }

    private void TryRollback()
    {
        try
        {
            _file.Rollback();
        }
        catch (SqliteException)
        {
            // The next attempt begins a transaction and reports what is still wrong.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            WorkingFile.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that stays is offered again; it does not harm this session.
        }
    }

    /// <summary>Copies the closed point beside the save, checks the copy and renames it over the save.</summary>
    private void Save(SaveTicket ticket, long point)
    {
        var copy = ticket.Path + ".new";
        var code = "file.write";
        try
        {
            _options.Probe?.Invoke("vacuum");
            File.Delete(copy);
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
                lock (Gate)
                {
                    if (Stopping)
                    {
                        ticket.Fail("save.cancelled", "The session ended before the save was renamed.");
                        break;
                    }
                }

                try
                {
                    _options.Probe?.Invoke("swap");
                    AtomicFile.Replace(copy, ticket.Path);
                    ticket.Succeed();
                    return;
                }
                catch (IOException) when (Stopwatch.GetElapsedTime(started) < SwapPatience)
                {
                    Thread.Sleep(50);
                }
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            ticket.Fail(code, exception.Message);
        }

        TryDelete(copy);
    }

    private void Verify(string copy, long point)
    {
        using var connection = Sqlite.Open(copy, SqliteOpenMode.ReadOnly);
        if (Sqlite.Scalar(connection, "PRAGMA integrity_check") as string != "ok")
        {
            throw new IOException("The copy is not an intact database.");
        }

        if (Sqlite.Scalar(connection, "SELECT value FROM meta WHERE key = 'point'") is not long found || found != point)
        {
            throw new IOException("The copy does not hold the point that was closed.");
        }

        const string Count = "SELECT count(*) FROM block";
        if (!Equals(Sqlite.Scalar(connection, Count), Sqlite.Scalar(_file.Connection, Count)))
        {
            throw new IOException("The copy does not hold every block.");
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT crc, data FROM block UNION ALL SELECT crc, data FROM section";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (Format.Crc(reader.GetFieldValue<byte[]>(1)) != reader.GetInt64(0))
            {
                throw new IOException("A block of the copy has the wrong checksum.");
            }
        }
    }
}
