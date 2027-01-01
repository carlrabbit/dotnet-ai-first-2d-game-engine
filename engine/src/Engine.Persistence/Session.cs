using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence;

/// <summary>
/// Keeps a recovery file of one running game and writes its saves. Every member is a host call, made from
/// outside operations, and takes the coordinator's lock like an advance. See docs/greenfield/persistence.md.
/// </summary>
public sealed class PersistenceSession : IDisposable
{
    private enum Phase
    {
        /// <summary>No pass is open.</summary>
        Idle,

        /// <summary>A pass is open and changed blocks are copied.</summary>
        Streaming,

        /// <summary>The closing copy runs and the clock is held.</summary>
        Closing,
    }

    private readonly Composition _composition;
    private readonly PersistenceOptions _options;
    private readonly WorkingFile _file;
    private readonly Writer _writer;
    private readonly SimulationInstant _attached;
    private readonly Action _step;
    private readonly Dictionary<string, int> _namesWritten = new(StringComparer.Ordinal);
    private readonly Dictionary<PeriodicSystem, byte[]> _systemNames = [];

    private Phase _phase;
    private int _part;
    private int _block;
    private int _lastRound = int.MaxValue;
    private bool _noSmaller;
    private long _closedPoint;
    private int _discarded;
    private PersistenceIssue? _scratch;
    private SaveTicket? _waiting;
    private SaveTicket? _ticket;
    private int _budget;
    private long _copied;
    private bool _disposed;

    private PersistenceSession(Composition composition, PersistenceOptions options, WorkingFile file, string? replaces)
    {
        _composition = composition;
        _options = options;
        _file = file;
        _writer = new(file, options, composition.World.Id, composition.Queues, replaces);
        _attached = composition.Clock.Now;
        _step = Step;
    }

    /// <summary>For tests: runs between the copy of a batch and its submission.</summary>
    internal Action? BeforeSubmit { get; set; }

    /// <summary>For tests: how many passes the writer has thrown away.</summary>
    internal int Discards
    {
        get
        {
            lock (_writer.Gate)
            {
                return _writer.Discarded;
            }
        }
    }

    /// <summary>The recovery file of this session.</summary>
    internal string RecoveryPath => _file.Path;

    /// <summary>The copy buffers; more than configured only after a single block outgrew them all.</summary>
    public int Buffers => _writer.BufferCount;

    /// <summary>
    /// Starts persisting a composed game, before or after its first advance. Refused with every issue when
    /// something is undeclared or wrong, which leaves the world as it was.
    /// </summary>
    /// <param name="replaces">A recovery file that was loaded; it is deleted once this session has a point.</param>
    public static PersistenceSession Attach(IPersistentGame game, PersistenceOptions options, SavedFile? replaces = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(options.RecoveryDirectory);
        ArgumentNullException.ThrowIfNull(options.Build);
        ArgumentNullException.ThrowIfNull(options.Settings);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Buffers, 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.PassPause, TimeSpan.Zero);

        PersistenceSession? session = null;
        game.Clock.Persist(() =>
        {
            var world = game.Clock.World;
            if (world.Persisted is not null)
            {
                throw new PersistenceException([new("session.attached", "The world already has a persistence session.")]);
            }

            List<PersistenceIssue> issues = [];
            var composition = Composition.Build(game, issues);
            if (issues.Count != 0)
            {
                throw new PersistenceException(issues);
            }

            var file = Create(composition, options);
            session = new(composition, options, file, replaces?.Path);
            foreach (var part in composition.Parts)
            {
                if (part.Store is null)
                {
                    world.Entities.Track(part.Shift);
                }
                else if (!part.Scratch)
                {
                    part.Store.Track(part.Shift);
                }
            }

            world.Persisted = session;
        });
        session!._writer.Start();
        return session;
    }

    /// <summary>
    /// Copies changed blocks, up to <paramref name="budget"/> bytes, and closes the pass when the rest is small
    /// enough and the instant is settled. A positive budget copies at least one block; 0 only carries on what
    /// already has to finish.
    /// </summary>
    public StreamStatus Stream(int budget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _budget = budget;
        _composition.Clock.Persist(_step);
        return Status();
    }

    /// <summary>
    /// Saves the next settled instant to a file, replacing it only when the new one is complete and checked.
    /// Keep calling <see cref="Stream"/> until the ticket is no longer pending, or use <see cref="Finish"/>.
    /// </summary>
    public SaveTicket Save(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var ticket = new SaveTicket(System.IO.Path.GetFullPath(path));
        _composition.Clock.Persist(() =>
        {
            if (_ticket is { State: SaveState.Pending })
            {
                ticket.Fail("save.busy", "Another save is pending.");
            }
            else if (_composition.Clock.Fault is not null)
            {
                ticket.Fail("save.faulted", "The world has a fault that was not acknowledged.");
            }
            else if (!Directory.Exists(System.IO.Path.GetDirectoryName(ticket.Path)))
            {
                ticket.Fail("file.write", $"The directory of '{ticket.Path}' does not exist.");
            }
            else
            {
                // A pass thrown away before this save was asked for must not fail it.
                NoticeDiscard();
                _ticket = _waiting = ticket;
                _budget = 0;
                Step();
            }
        });
        return ticket;
    }

    /// <summary>
    /// Drives a pending save to its end, for "save and quit". False when the time is up, or at once while the
    /// instant is not settled; the save then stays pending.
    /// </summary>
    public bool Finish(SaveTicket ticket, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ObjectDisposedException.ThrowIf(_disposed && ticket.State == SaveState.Pending, this);
        var started = Stopwatch.GetTimestamp();
        while (ticket.State == SaveState.Pending)
        {
            var unsettled = false;
            _composition.Clock.Persist(() =>
            {
                _budget = 0;
                Step();
                unsettled = _waiting is not null && !_composition.Clock.IsHeld && !_composition.Clock.IsSettled;
            });
            if (ticket.State != SaveState.Pending)
            {
                break;
            }

            if (unsettled || Stopwatch.GetElapsedTime(started) >= timeout)
            {
                return false;
            }

            lock (_writer.Gate)
            {
                Monitor.Wait(_writer.Gate, 2);
            }
        }

        return true;
    }

    /// <summary>The orderly end: abandons the running pass and removes the recovery file.</summary>
    public void End() => Close(delete: true);

    /// <summary>Without <see cref="End"/> the recovery file stays, as after a crash.</summary>
    public void Dispose() => Close(delete: false);

    private static WorkingFile Create(Composition composition, PersistenceOptions options)
    {
        Directory.CreateDirectory(options.RecoveryDirectory);
        var file = new WorkingFile(System.IO.Path.Combine(
            System.IO.Path.GetFullPath(options.RecoveryDirectory), $"{Guid.NewGuid():N}.recovery"));
        file.Begin();
        Meta("format", Format.Version);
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
        return file;

        void Meta(string key, object value) =>
            Sqlite.Execute(file.Connection, "INSERT INTO meta (key, value) VALUES ($key, $value)", ("$key", key), ("$value", value));
    }

    private void Close(bool delete)
    {
        if (_disposed)
        {
            return;
        }

        _composition.Clock.Persist(() =>
        {
            _composition.Clock.IsHeld = false;
            _waiting = null;
            foreach (var part in _composition.Parts)
            {
                if (part.Store is null)
                {
                    _composition.World.Entities.Dirty = null;
                }
                else
                {
                    part.Store.Untrack();
                }
            }

            _composition.World.Persisted = null;
            _disposed = true;
        });
        _writer.Stop();
        _ticket?.Fail("save.cancelled", "The session ended before the save was complete.");
        _file.Dispose();
        if (delete)
        {
            WorkingFile.Delete(_file.Path);
        }
    }

    private StreamStatus Status()
    {
        long remaining = 0;
        foreach (var part in _composition.Parts)
        {
            if (DirtyOf(part) is { } dirty)
            {
                var flagged = dirty.Length - dirty.AsSpan().Count((byte)0);
                remaining += (long)flagged * Format.EncodedRowSize(part.Shape) << part.Shift;
            }
        }

        lock (_writer.Gate)
        {
            SimulationInstant? point = _writer.CommittedPoint == 0 ? null : new SimulationInstant(_writer.CommittedNow);
            var lag = _composition.Clock.Now - (point ?? _attached);
            return new(_copied, remaining, point, lag, _composition.Clock.IsHeld, _writer.Error ?? _scratch);
        }
    }

    private byte[]? DirtyOf(Part part) =>
        part.Store is null ? _composition.World.Entities.Dirty : part.Scratch ? null : part.Store.Dirty;

    // One step of saving, under the coordinator's lock with nothing else admitted.
    private void Step()
    {
        _copied = 0;
        var clock = _composition.Clock;
        NoticeDiscard();
        long committed, committedAt;
        bool failing;
        lock (_writer.Gate)
        {
            (committed, committedAt, failing) = (_writer.CommittedPoint, _writer.CommittedAt, _writer.Failing);
        }

        if (_waiting is not null && clock.Fault is not null)
        {
            _waiting.Fail("save.faulted", "The world faulted while the save was waiting.");
            _waiting = null;
        }

        // A hold must not depend on a broken disk: the pass stays open and the game goes on.
        if (failing)
        {
            clock.IsHeld = false;
            _waiting?.Fail("file.write", "The disk refused a write; the save was not made.");
            _waiting = null;
            if (_phase == Phase.Closing)
            {
                _phase = Phase.Streaming;
            }
        }

        var inFlight = _closedPoint > committed;
        switch (_phase)
        {
            case Phase.Closing:
                CopyRest();
                return;
            case Phase.Idle:
                if (inFlight)
                {
                    // A save shows the moment the player chose, so the clock waits for the point before.
                    if (_waiting is not null && clock.IsSettled)
                    {
                        clock.IsHeld = true;
                    }

                    return;
                }

                if (_waiting is not null)
                {
                    if (clock.IsSettled)
                    {
                        clock.IsHeld = false;
                        BeginClose();
                    }

                    return;
                }

                var due = committed == 0 || (AnyFlagged() && Stopwatch.GetElapsedTime(committedAt) >= _options.PassPause);
                if (_budget == 0 || !due)
                {
                    return;
                }

                _phase = Phase.Streaming;
                (_part, _block, _lastRound, _noSmaller) = (0, 0, int.MaxValue, false);
                goto case Phase.Streaming;
            case Phase.Streaming:
                if (_waiting is not null)
                {
                    if (clock.IsSettled)
                    {
                        BeginClose();
                    }

                    return;
                }

                if (_budget == 0)
                {
                    return;
                }

                CopyRound();
                if (clock.IsSettled && (Fits() || (_noSmaller && !failing)))
                {
                    BeginClose();
                }

                return;
        }
    }

    // What is submitted from here on was copied after every discard seen here.
    private void NoticeDiscard()
    {
        long committed;
        int discarded;
        PersistenceIssue? error;
        lock (_writer.Gate)
        {
            (committed, discarded, error) = (_writer.CommittedPoint, _writer.Discarded, _writer.Error);
        }

        if (discarded != _discarded)
        {
            _discarded = discarded;
            Abandon(committed, error);
        }
    }

    // The writer threw the pass away: every block counts as changed again.
    private void Abandon(long committed, PersistenceIssue? error)
    {
        _composition.Clock.IsHeld = false;
        _phase = Phase.Idle;
        _closedPoint = committed;
        _namesWritten.Clear();
        _waiting?.Fail(error?.Code ?? "file.write", error?.Message ?? "The pass was thrown away.");
        _waiting = null;
        foreach (var part in _composition.Parts)
        {
            DirtyOf(part)?.AsSpan().Fill(1);
        }
    }

    private bool AnyFlagged()
    {
        foreach (var part in _composition.Parts)
        {
            if (DirtyOf(part) is { } dirty && dirty.AsSpan().ContainsAnyExcept((byte)0))
            {
                return true;
            }
        }

        return false;
    }

    private int Flagged()
    {
        var count = 0;
        foreach (var part in _composition.Parts)
        {
            if (DirtyOf(part) is { } dirty)
            {
                count += dirty.Length - dirty.AsSpan().Count((byte)0);
            }
        }

        return count;
    }

    private int Measure(Part part, int block, out int rows)
    {
        var first = block << part.Shift;
        var end = (int)Math.Min(int.MaxValue, ((long)block + 1) << part.Shift);
        return part.Store is null
            ? _composition.World.Entities.MeasureBlock(first, end, out rows)
            : part.Store.MeasureBlock(first, end, out rows);
    }

    /// <summary>Whether everything that is flagged fits into the free buffers.</summary>
    private bool Fits()
    {
        var capacity = _writer.Capacity(null);
        long size = 0;
        foreach (var part in _composition.Parts)
        {
            if (DirtyOf(part) is not { } dirty)
            {
                continue;
            }

            for (var block = 0; block < dirty.Length; block++)
            {
                if (dirty[block] != 0 && (size += Measure(part, block, out _)) > capacity)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private Batch NewBatch()
    {
        var batch = _writer.Take();
        batch.Point = _closedPoint + 1;
        return batch;
    }

    private bool TryCopy(Batch batch, Part part, int block, int size, int rows)
    {
        if (!_writer.TryReserve(batch, size))
        {
            return false;
        }

        var first = block << part.Shift;
        var end = (int)Math.Min(int.MaxValue, ((long)block + 1) << part.Shift);
        if (part.Store is null)
        {
            _composition.World.Entities.CopyBlock(first, end, batch);
        }
        else
        {
            part.Store.CopyBlock(first, end, batch);
        }

        batch.Records.Add(new(part, block, rows, size));
        DirtyOf(part)![block] = 0;
        _copied += size;
        return true;
    }

    private void Submit(Batch batch)
    {
        if (batch.Records.Count != 0 || batch.Closes)
        {
            BeforeSubmit?.Invoke();
            _writer.Submit(batch, _discarded);
        }
        else
        {
            _writer.Return(batch);
        }
    }

    // Streaming: flagged blocks in order, round after round, up to the budget.
    private void CopyRound()
    {
        var batch = NewBatch();
        var parts = _composition.Parts;
        var wrapped = false;
        while (true)
        {
            if (_part == parts.Length)
            {
                var flagged = Flagged();
                _noSmaller |= flagged >= _lastRound;
                _lastRound = flagged;
                (_part, _block) = (0, 0);

                // A round that ends twice in one call found everything it can take.
                if (flagged == 0 || wrapped)
                {
                    break;
                }

                wrapped = true;
                continue;
            }

            var part = parts[_part];
            var dirty = DirtyOf(part);
            if (dirty is null || _block >= dirty.Length)
            {
                (_part, _block) = (_part + 1, 0);
                continue;
            }

            if (dirty[_block] == 0)
            {
                _block++;
                continue;
            }

            var size = Measure(part, _block, out var rows);
            if ((_copied > 0 && _copied + size > _budget) || !TryCopy(batch, part, _block, size, rows))
            {
                break;
            }

            _block++;
        }

        Submit(batch);
    }

    private void BeginClose()
    {
        foreach (var part in _composition.Parts)
        {
            if (part.Scratch && !part.Store!.IsEmpty)
            {
                _scratch = new("store.scratch", $"Scratch store '{part.Name}' is not empty at a settled instant.", part.Name);
                _waiting?.Fail(_scratch.Code, _scratch.Message);
                _waiting = null;
                return;
            }
        }

        _scratch = null;
        _phase = Phase.Closing;
        _waiting?.Fix(_composition.Clock.Now);
        CopyRest();
    }

    // The closing copy: limited by the free buffers, not by a budget. Nothing changes while it runs.
    private void CopyRest()
    {
        var clock = _composition.Clock;

        // A save asked for during the hold of an ordinary pass shows this same instant.
        _waiting?.Fix(clock.Now);
        var batch = NewBatch();
        foreach (var part in _composition.Parts)
        {
            if (DirtyOf(part) is not { } dirty)
            {
                continue;
            }

            for (var block = 0; block < dirty.Length; block++)
            {
                if (dirty[block] == 0)
                {
                    continue;
                }

                var size = Measure(part, block, out var rows);
                if (!TryCopy(batch, part, block, size, rows))
                {
                    Submit(batch);
                    clock.IsHeld = true;
                    return;
                }
            }
        }

        batch.Closes = true;
        batch.Now = clock.Now.Ticks;
        Schedules(batch);
        NewNames(batch);
        batch.Save = _waiting;
        _waiting = null;
        _closedPoint = batch.Point;
        _phase = Phase.Idle;
        clock.IsHeld = false;
        Submit(batch);
    }

    // The count, then for each system: length and name, next due, last success, exhausted.
    private void Schedules(Batch batch)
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

        if (batch.Periodic.Length < length)
        {
            batch.Periodic = new byte[length];
        }

        var into = batch.Periodic.AsSpan(0, length);
        batch.PeriodicLength = length;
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

    // Lists only grow while a game runs, so the entries after those already written are new.
    private void NewNames(Batch batch)
    {
        foreach (var (list, names) in _composition.Save.Lists)
        {
            _namesWritten.TryGetValue(list, out var written);
            if (written == names.Names.Count)
            {
                continue;
            }

            for (var i = written; i < names.Names.Count; i++)
            {
                var number = names.First + i;
                batch.Names.Add(new(list, number, names.Names[i], _composition.Fact(list, number)));
            }

            _namesWritten[list] = names.Names.Count;
        }
    }
}
