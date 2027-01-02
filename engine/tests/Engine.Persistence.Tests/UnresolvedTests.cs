using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Values, a name list that grows and a periodic system: records and both kinds of metadata.</summary>
internal sealed class Journal : IPersistentGame
{
    internal readonly record struct Tag(int Label, long Value);

    private readonly ComponentStore<Tag> _tags;
    private readonly List<EntityId> _ids = [];

    public Journal(IEnumerable<string> labels)
    {
        Labels = [.. labels];
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _tags = world.RegisterComponent<Tag>("tags");
        Clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>(
                "tick", AccessSet.Of(), static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit)),
            SimulationDuration.FromMilliseconds(30),
            SimulationInstant.Zero + SimulationDuration.FromMilliseconds(30));
    }

    public SimulationCoordinator Clock { get; }

    public List<string> Labels { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_tags);
        save.Names("labels", Labels);
        save.Reference(_tags, nameof(Tag.Label), "labels");
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Journal Add(int count)
    {
        Clock.Setup(context =>
        {
            for (var i = 0; i < count; i++)
            {
                _ids.Add(context.CreateEntity());
                context.Write(_tags).Add(_ids[^1], new(0, i));
            }

            return 0;
        });
        return this;
    }

    public void Write(int entity, string label, long value)
    {
        if (!Labels.Contains(label))
        {
            Labels.Add(label);
        }

        Clock.Setup(context =>
        {
            context.Write(_tags).Set(_ids[entity], new(Labels.IndexOf(label), value));
            return 0;
        });
    }

    public void Remove(int entity) => Clock.Setup(context => context.DestroyEntity(_ids[entity]));
}

/// <summary>A commit whose outcome cannot be read, for a while or for good.</summary>
public class UnresolvedTests
{
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(10);

    // Fails one commit on one side of COMMIT, then every read of its outcome while told to.
    private sealed class Outage
    {
        private int _writes;
        private int _reads;
        private int _reopens;

        public volatile string? FailCommit;
        public volatile bool Unreadable;
        public ManualResetEventSlim? HoldWrite;

        public int Writes => Volatile.Read(ref _writes);

        public int Reads => Volatile.Read(ref _reads);

        public int Reopens => Volatile.Read(ref _reopens);

        public void Probe(string step)
        {
            if (step == "write")
            {
                Interlocked.Increment(ref _writes);
                HoldWrite?.Wait(TimeSpan.FromSeconds(60));
            }
            else if (step == FailCommit)
            {
                FailCommit = null;
                throw new IOException("the answer to COMMIT is lost");
            }
            else if (step == "resolve-reopen")
            {
                Interlocked.Increment(ref _reopens);
            }
            else if (step == "resolve-read")
            {
                Interlocked.Increment(ref _reads);
                if (Unreadable)
                {
                    throw new IOException("the file cannot be read");
                }
            }
        }
    }

    private static string Loaded(Journal game, string path) =>
        WorldDump.Of(Saves.Loaded(path, () => new Journal(game.Labels)).Clock);

    [Test]
    [Arguments("committed", true)]
    [Arguments("committing", false)]
    public async Task An_outcome_that_stays_unreadable_is_retried_with_backoff_and_then_reconciled(string side, bool committed)
    {
        using var folder = new Folder();
        using var hold = new ManualResetEventSlim(true);
        var outage = new Outage { HoldWrite = hold };
        var game = new Journal(["none"]).Add(20);
        var session = PersistenceSession.Attach(game, folder.Options(outage.Probe));
        var point = session.Settle().Point;

        (outage.FailCommit, outage.Unreadable) = (side, true);
        game.Write(0, "first", 1);
        game.Write(1, "first", 2);
        game.Write(2, "first", 3);
        session.Pump();
        var status = session.PumpUntil(s => s.Issue?.Code == "file.unresolved");
        await Assert.That((status.Writer, status.Point, status.Paused)).IsEqualTo((WriterState.Retrying, point, false));

        // The same and other keys change, one goes, a name and the schedule are new; nothing is written meanwhile.
        var writes = outage.Writes;
        var started = System.Diagnostics.Stopwatch.StartNew();
        game.Write(0, "second", 10);
        game.Remove(1);
        game.Write(3, "third", 30);
        for (var i = 0; i < 60; i++)
        {
            await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
            game.Write(4, "third", i);
            session.Pump();
            Thread.Sleep(10);
        }

        // Waits of 20 ms that double: far fewer attempts than a loop would make.
        var most = 3 + (int)Math.Log2((started.Elapsed.TotalMilliseconds / 20) + 1);
        await Assert.That(outage.Reads).IsBetween(2, 2 * most);
        await Assert.That(outage.Reopens).IsBetween(1, most);
        await Assert.That(outage.Writes).IsEqualTo(writes);
        await Assert.That((session.Status.Point, session.Status.Issue!.Code)).IsEqualTo((point, "file.unresolved"));

        // The next write is held, so that what was acknowledged by the resolution alone can be seen.
        hold.Reset();
        outage.Unreadable = false;
        var resolved = session.PumpUntil(s => outage.Writes == writes + 1);
        await Assert.That(resolved.Point).IsEqualTo(committed ? point + 1 : point);
        hold.Set();

        var done = session.PumpUntil(s => s is { Issue: null, Writer: WriterState.Idle, Lag.Microseconds: 0 });
        await Assert.That(done.Point).IsEqualTo(committed ? point + 2 : point + 1);
        var expected = WorldDump.Of(game.Clock);
        var path = session.RecoveryPath;
        session.Dispose();
        await Assert.That(Dumps.Differences(expected, Loaded(game, path))).IsEqualTo("");
    }

    [Test]
    [Arguments(false, "committed")]
    [Arguments(true, "committed")]
    [Arguments(false, "committing")]
    public async Task The_session_ends_while_the_outcome_cannot_be_read(bool end, string side)
    {
        using var folder = new Folder();
        var outage = new Outage();
        var game = new Journal(["none"]).Add(20);

        // A wait far longer than the test: only the end of the session cuts it short.
        var options = folder.Options(outage.Probe) with { FirstRetry = TimeSpan.FromMinutes(5) };
        var session = PersistenceSession.Attach(game, options);
        var point = session.Settle().Point;
        var path = session.RecoveryPath;
        (outage.FailCommit, outage.Unreadable) = (side, true);
        game.Write(0, "first", 1);
        var ticket = session.Save(folder.File("game.save"));
        session.PumpUntil(s => s.Issue?.Code == "file.unresolved");
        await Assert.That((ticket.State, ticket.Captured, session.Status.Point)).IsEqualTo((SaveState.Pending, true, point));
        game.Write(0, "second", 2);
        await Assert.That(session.Finish(ticket, TimeSpan.FromMilliseconds(50))).IsFalse();

        var started = System.Diagnostics.Stopwatch.StartNew();
        if (end)
        {
            session.End();
        }

        session.Dispose();

        await Assert.That(started.Elapsed).IsLessThan(TimeSpan.FromSeconds(10));
        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(File.Exists(folder.File("game.save"))).IsFalse();
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That(game.Clock.World.Persisted).IsNull();
        if (end)
        {
            await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
        }
        else
        {
            // Released: the file is offered, and holds one whole point.
            var found = SavedFile.FindRecovery(folder.Recovery).Single();
            await Assert.That(found.Path).IsEqualTo(path);
            await Assert.That(found.Problem).IsNull();
            Saves.Loaded(found.Path, () => new Journal(game.Labels));
        }
    }

    [Test]
    public async Task A_save_that_waits_behind_an_unreadable_outcome_keeps_its_pause_until_the_end()
    {
        using var folder = new Folder();
        var outage = new Outage();
        var game = new Journal(["none"]).Add(20);
        var session = PersistenceSession.Attach(game, folder.Options(outage.Probe));
        session.Settle();
        (outage.FailCommit, outage.Unreadable) = ("committed", true);
        game.Write(0, "first", 1);
        session.Pump();
        session.PumpUntil(s => s.Issue?.Code == "file.unresolved");

        var ticket = session.Save(folder.File("game.save"));
        await Assert.That(session.Finish(ticket, TimeSpan.FromMilliseconds(100))).IsFalse();
        await Assert.That(session.Status.Paused).IsTrue();
        session.Dispose();

        await Assert.That((ticket.State, ticket.Error!.Code)).IsEqualTo((SaveState.Failed, "save.cancelled"));
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
    }
}
