using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>
/// Capture, ownership of changes and the writer. The oracle is a dump of the whole live state taken when a
/// capture is made, compared with what loads from the recovery database once that capture is committed.
/// </summary>
public class PipelineTests
{
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(10);

    // What loads from the committed point, read from a copy while the session goes on.
    private static string Committed<TGame>(PersistenceSession session, Folder folder, Func<TGame> compose)
        where TGame : class, IPersistentGame
    {
        var path = folder.File($"copy-{session.Status.Point}.save");
        File.Delete(path);
        var ticket = session.Save(path);
        if (!session.Finish(ticket, TimeSpan.FromSeconds(30)) || ticket.State != SaveState.Saved)
        {
            throw new InvalidOperationException($"{ticket.State}: {ticket.Error}");
        }

        return WorldDump.Of(Saves.Loaded(path, compose).Clock);
    }

    private static string Difference(Field game, PersistenceSession session, Folder folder) =>
        Dumps.Differences(WorldDump.Of(game.Clock), Committed(session, folder, () => new Field()));

    [Test]
    public async Task Only_changed_records_are_captured_whatever_the_size_of_the_world()
    {
        using var folder = new Folder();
        var captured = new List<(int, long)>();
        foreach (var size in (int[])[10_000, 100_000])
        {
            var game = new Field().Add(size);
            using var session = PersistenceSession.Attach(game, folder.Options());
            var baseline = session.Settle();
            for (var i = 0; i < 200; i++)
            {
                game.Change(i * (size / 200), -i - 1);
                game.Change(i * (size / 200), -i - 2);
            }

            var status = session.Pump();
            await Assert.That(baseline.CapturedRecords).IsGreaterThan(0);
            captured.Add((status.CapturedRecords, status.CapturedBytes));
            await Assert.That(Difference(game, session, folder)).IsEqualTo("");
            session.End();
        }

        // Key, length, generation and an 8 byte value for each of the 200 changed records.
        await Assert.That(captured).IsEquivalentTo(new[] { (200, 4_000L), (200, 4_000L) });
    }

    [Test]
    public async Task Nothing_is_written_while_nothing_changes_and_the_clock_alone_is_a_change()
    {
        using var folder = new Folder();
        var writes = 0;
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options(s => writes += s == "write" ? 1 : 0));
        var first = session.Settle();
        for (var i = 0; i < 50; i++)
        {
            session.Pump();
        }

        await Assert.That(session.Status.Point).IsEqualTo(first.Point);
        await Assert.That(writes).IsEqualTo(1);

        game.Clock.AdvanceBy(Step);
        var next = session.Settle();
        await Assert.That((next.Point, next.Instant, next.CapturedRecords)).IsEqualTo((first.Point + 1, (SimulationInstant?)game.Clock.Now, 0));
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    public async Task A_capture_waits_for_the_interval_but_the_first_and_a_save_do_not()
    {
        using var folder = new Folder();
        var game = new Field().Add(100);
        var options = folder.Options() with { CaptureInterval = TimeSpan.FromHours(1) };
        using var session = PersistenceSession.Attach(game, options);
        await Assert.That(session.Status.Recoverable).IsFalse();
        session.PumpUntil(s => s is { Recoverable: true, Writer: WriterState.Idle });

        game.Change(0, -1);
        game.Clock.AdvanceBy(Step);
        for (var i = 0; i < 20; i++)
        {
            session.Pump();
            Thread.Sleep(1);
        }

        var status = session.Status;
        await Assert.That((status.Point, status.Lag, status.Writer)).IsEqualTo((1L, Step, WriterState.Idle));
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
        await Assert.That(session.Status.Point).IsEqualTo(2L);
    }

    [Test]
    public async Task A_stalled_writer_never_holds_the_game_and_later_changes_coalesce()
    {
        using var folder = new Folder();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim(true);
        var game = new Field().Add(1_000);
        using var session = PersistenceSession.Attach(game, folder.Options(s =>
        {
            if (s == "write")
            {
                reached.Set();
                release.Wait(TimeSpan.FromSeconds(60));
            }
        }));
        session.Settle();
        var point = session.Status.Point;
        release.Reset();
        reached.Reset();
        game.Change(0, -1);
        session.Pump();
        await Assert.That(reached.Wait(TimeSpan.FromSeconds(30))).IsTrue();

        for (var frame = 0; frame < 20; frame++)
        {
            game.Change(1, frame);
            await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
            var status = session.Pump();
            await Assert.That((status.Writer, status.Point, status.Paused)).IsEqualTo((WriterState.Writing, point, false));
        }

        await Assert.That(session.Status.Lag).IsEqualTo(SimulationDuration.FromMilliseconds(200));
        release.Set();
        var caught = session.Settle();
        await Assert.That(caught.CapturedRecords).IsEqualTo(1);
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    [Arguments("write")]
    [Arguments("record")]
    [Arguments("commit")]
    public async Task A_failed_write_keeps_its_changes_beside_newer_ones(string step)
    {
        using var folder = new Folder();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim(true);
        var failing = false;
        var game = new Field().Add(1_000);
        using var session = PersistenceSession.Attach(game, folder.Options(s =>
        {
            if (failing && s == step)
            {
                reached.Set();
                release.Wait(TimeSpan.FromSeconds(60));
                throw new IOException("injected");
            }
        }));
        session.Settle();
        var point = session.Status.Point;

        failing = true;
        release.Reset();
        game.Change(0, -1);
        game.Change(1, -2);
        game.Change(2, -3);
        game.AppendMany(5, 50);
        session.Pump();
        await Assert.That(reached.Wait(TimeSpan.FromSeconds(30))).IsTrue();

        // Newer changes on the same and on other keys, deletions and new keys, while that capture is outstanding.
        game.Change(0, -10);
        game.Destroy(1);
        game.Change(3, -4);
        game.Add(5);
        release.Set();
        var failed = session.PumpUntil(s => s.Issue is not null && s.Writer != WriterState.Writing);

        await Assert.That(failed.Issue!.Code).IsEqualTo("file.write");
        await Assert.That((failed.Point, failed.Writer)).IsEqualTo((point, WriterState.Retrying));
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);

        failing = false;
        var good = session.PumpUntil(s => s is { Issue: null, Writer: WriterState.Idle, Lag.Microseconds: 0 });
        await Assert.That(good.Point).IsEqualTo(point + 1);
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    public async Task A_save_behind_a_write_that_fails_is_failed_and_its_pause_ends()
    {
        using var folder = new Folder();
        using var reached = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim(false);
        var failing = false;
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options(s =>
        {
            if (failing && s == "write")
            {
                reached.Set();
                release.Wait(TimeSpan.FromSeconds(60));
                throw new IOException("injected");
            }
        }));
        session.Settle();
        failing = true;
        game.Change(0, -1);
        session.Pump();
        await Assert.That(reached.Wait(TimeSpan.FromSeconds(30))).IsTrue();
        var ticket = session.Save(folder.File("game.save"));
        await Assert.That(session.Status.Paused).IsTrue();

        release.Set();
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That((ticket.State, ticket.Error!.Code)).IsEqualTo((SaveState.Failed, "file.write"));
        await Assert.That(session.Status.Paused).IsFalse();
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
    }

    [Test]
    public async Task A_commit_whose_outcome_is_unknown_is_read_back()
    {
        using var folder = new Folder();
        var failing = false;
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options(s =>
        {
            if (failing && s == "committed")
            {
                failing = false;
                throw new IOException("the answer to COMMIT is lost");
            }
        }));
        var point = session.Settle().Point;
        failing = true;
        game.Change(0, -1);
        var status = session.Settle();

        await Assert.That((status.Point, status.Issue)).IsEqualTo((point + 1, (PersistenceIssue?)null));
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_capture_that_fails_on_either_side_of_the_clear_loses_no_change(bool afterClear)
    {
        using var folder = new Folder();
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options());
        var point = session.Settle().Point;
        var fail = true;
        void Throw()
        {
            if (fail)
            {
                fail = false;
                throw new OutOfMemoryException("injected");
            }
        }

        _ = afterClear ? session.BeforePublish = Throw : session.BeforeClear = Throw;
        game.Change(0, -1);
        game.Append(3, 9);
        var failed = session.Pump();

        await Assert.That((failed.Issue!.Code, failed.Point)).IsEqualTo(("capture.failed", point));
        session.PumpUntil(s => s.Point == point + 1 && s.Writer == WriterState.Idle);
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_save_whose_capture_fails_ends_its_pause_and_loses_no_change(bool afterClear)
    {
        using var folder = new Folder();
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Settle();
        var fail = true;
        void Throw()
        {
            if (fail)
            {
                fail = false;
                throw new IOException("injected");
            }
        }

        _ = afterClear ? session.BeforePublish = Throw : session.BeforeClear = Throw;
        game.Change(0, -1);
        var ticket = session.Save(folder.File("game.save"));

        await Assert.That((ticket.State, ticket.Error!.Code)).IsEqualTo((SaveState.Failed, "capture.failed"));
        await Assert.That(session.Status.Paused).IsFalse();
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
        session.PumpUntil(s => s is { Issue: null, Writer: WriterState.Idle, Lag.Microseconds: 0 });
        await Assert.That(Difference(game, session, folder)).IsEqualTo("");
    }

    [Test]
    public async Task The_writer_sees_a_capture_only_after_the_flags_are_clear()
    {
        using var folder = new Folder();
        var writes = 0;
        var seen = -1;
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options(s => writes += s == "write" ? 1 : 0));
        session.Settle();
        session.BeforePublish = () =>
        {
            Thread.Sleep(50);
            seen = writes;
        };
        game.Change(0, -1);
        session.Settle();

        await Assert.That((seen, writes)).IsEqualTo((1, 2));
    }

    [Test]
    public async Task Every_kind_of_change_of_a_record_reaches_the_next_point()
    {
        using var folder = new Folder();
        var game = new Kinds();
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Settle();

        for (var step = 0; step < Kinds.Steps; step++)
        {
            game.Step(step);
            var expected = WorldDump.Of(game.Clock);
            var loaded = Committed(session, folder, () => new Kinds());

            await Assert.That((step, Dumps.Differences(expected, loaded))).IsEqualTo((step, ""));
        }
    }
}
