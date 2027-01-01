using Engine.Simulation;

namespace Engine.Persistence.Tests;

public class SaveTests
{
    private static Field Small(int count = 2_000) => new Field().Add(count);

    private static void Drive(PersistenceSession session, Func<bool> done)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (started.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new InvalidOperationException("Not reached.");
            }

            session.Stream(64 * 1024);
            Thread.Sleep(1);
        }
    }

    private static string Differences(Field expected, string path) =>
        Dumps.Differences(WorldDump.Of(expected.Clock), WorldDump.Of(Saves.Loaded(path, () => new Field()).Clock));

    [Test]
    [Arguments("vacuum", "file.write")]
    [Arguments("verify", "save.check")]
    [Arguments("swap", "save.swap")]
    public async Task A_failure_at_any_step_leaves_the_previous_save(string step, string code)
    {
        using var folder = new Folder();
        var fail = false;
        var game = Small();
        using var session = PersistenceSession.Attach(game, folder.Options(probe: s =>
        {
            if (fail && s == step)
            {
                throw new IOException("injected");
            }
        }));
        var path = folder.File("game.save");
        session.Save(path, expectSaved: true);
        var before = await File.ReadAllBytesAsync(path);

        game.Change(0, -1);
        fail = true;
        var ticket = session.Save(path);
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();

        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(ticket.Error!.Code).IsEqualTo(code);
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(before);
        await Assert.That(File.Exists(path + ".new")).IsFalse();

        fail = false;
        session.Save(path, expectSaved: true);
        await Assert.That(Differences(game, path)).IsEqualTo("");
    }

    [Test]
    public async Task A_save_held_open_by_another_is_replaced_once_it_is_released()
    {
        using var folder = new Folder();
        using var swapping = new ManualResetEventSlim();
        var game = Small();
        using var session = PersistenceSession.Attach(game, folder.Options(probe: s =>
        {
            if (s == "swap")
            {
                swapping.Set();
            }
        }));
        var path = folder.File("game.save");
        session.Save(path, expectSaved: true);
        game.Change(0, -1);
        swapping.Reset();

        SaveTicket ticket;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            ticket = session.Save(path);
            await Assert.That(swapping.Wait(TimeSpan.FromSeconds(30))).IsTrue();
            await Assert.That(session.Finish(ticket, TimeSpan.FromMilliseconds(200))).IsFalse();
            await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);
        }

        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(ticket.State).IsEqualTo(SaveState.Saved);
        await Assert.That(Differences(game, path)).IsEqualTo("");
    }

    [Test]
    [Arguments("write")]
    [Arguments("close")]
    [Arguments("commit")]
    public async Task A_failed_write_keeps_the_previous_point_and_a_retry_gives_a_correct_one(string step)
    {
        using var folder = new Folder();
        var failing = false;
        var game = Small(60_000);
        var session = PersistenceSession.Attach(game, folder.Options(buffers: 8, probe: s =>
        {
            if (failing && s == step)
            {
                throw new IOException("injected");
            }
        }));
        Drive(session, () => session.Stream(0) is { Point: not null, Held: false });
        var point = session.Stream(0).Point;
        var first = folder.File("first.save");
        session.Save(first, expectSaved: true);
        var expected = WorldDump.Of(game.Clock);

        failing = true;
        for (var i = 0; i < 100; i++)
        {
            game.Change(i * 500, -i - 1);
        }

        game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        Drive(session, () => session.Stream(64 * 1024).Error is not null);
        var status = session.Stream(64 * 1024);
        await Assert.That(status.Error!.Code).IsEqualTo("file.write");
        await Assert.That(status.Held).IsFalse();
        await Assert.That(status.Point).IsEqualTo(point);
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);

        var refused = session.Save(folder.File("refused.save"));
        await Assert.That(refused.State).IsEqualTo(SaveState.Failed);
        await Assert.That(refused.Error!.Code).IsEqualTo("file.write");
        await Assert.That(File.Exists(folder.File("refused.save"))).IsFalse();

        // What is on the disk now is still the first point.
        session.Dispose();
        var recovery = SavedFile.FindRecovery(folder.Recovery).Single();
        await Assert.That(Dumps.Differences(expected, WorldDump.Of(Saves.Loaded(recovery.Path, () => new Field()).Clock)))
            .IsEqualTo("");
        recovery.Delete();

        failing = false;
        session = PersistenceSession.Attach(game, folder.Options(buffers: 8, probe: s =>
        {
            if (failing && s == step)
            {
                throw new IOException("injected");
            }
        }));
        Drive(session, () => session.Stream(0) is { Point: not null, Held: false });
        failing = true;
        game.Change(1, -7);
        Drive(session, () => session.Stream(64 * 1024).Error is not null);
        failing = false;
        game.Change(2, -8);
        game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        Drive(session, () => session.Stream(64 * 1024) is { Error: null, Remaining: 0, Held: false } s && s.Lag == default);
        session.Dispose();
        await Assert.That(Differences(game, SavedFile.FindRecovery(folder.Recovery).Single().Path)).IsEqualTo("");
    }

    [Test]
    public async Task A_write_that_fails_while_the_clock_is_held_ends_the_hold()
    {
        using var folder = new Folder();
        var failing = true;
        var game = Small(100_000);
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 4, probe: s =>
        {
            if (failing && s == "write")
            {
                throw new IOException("injected");
            }
        }));
        var ticket = session.Save(folder.File("game.save"));
        Drive(session, () => session.Stream(0) is { Held: false, Error: not null });

        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(ticket.Error!.Code).IsEqualTo("file.write");
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);

        failing = false;
        Drive(session, () => session.Stream(64 * 1024).Error is null);
        session.Save(folder.File("game.save"), expectSaved: true);
        await Assert.That(Differences(game, folder.File("game.save"))).IsEqualTo("");
    }

    [Test]
    public async Task A_save_of_a_large_world_holds_the_instant_and_keeps_the_buffers()
    {
        using var folder = new Folder();
        using var gate = new ManualResetEventSlim(false);
        var path = Small(200_000).SaveOnce(folder, "large.save");
        var game = Saves.Loaded(path, () => new Field());
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 4, probe: _ => gate.Wait()));
        var expected = WorldDump.Of(game.Clock);

        var ticket = session.Save(folder.File("held.save"));
        var instant = game.Clock.Now;
        await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);
        await Assert.That(session.Stream(0).Held).IsTrue();
        await Assert.That(ticket.Instant).IsEqualTo(instant);
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Held);
        var refused = Assert.Throws<SimulationException>(() => game.Change(0, -1));
        await Assert.That(refused.Code).IsEqualTo("time.held");
        await Assert.That(WorldDump.Of(game.Clock)).IsEqualTo(expected);

        var second = session.Save(folder.File("other.save"));
        await Assert.That(second.Error!.Code).IsEqualTo("save.busy");

        gate.Set();
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(60))).IsTrue();
        await Assert.That(ticket.State).IsEqualTo(SaveState.Saved);
        await Assert.That(session.Buffers).IsEqualTo(4);
        await Assert.That(session.Stream(0).Held).IsFalse();
        await Assert.That(Dumps.Differences(expected, WorldDump.Of(Saves.Loaded(folder.File("held.save"), () => new Field()).Clock)))
            .IsEqualTo("");
    }

    [Test]
    public async Task Ending_a_session_cancels_a_pending_save_and_releases_the_world()
    {
        using var folder = new Folder();
        using var gate = new ManualResetEventSlim(false);
        var game = Small(100_000);
        var session = PersistenceSession.Attach(game, folder.Options(buffers: 4, probe: _ => gate.Wait()));
        var ticket = session.Save(folder.File("game.save"));
        _ = Task.Delay(100).ContinueWith(_ => gate.Set(), TaskScheduler.Default);
        session.End();
        session.End();
        session.Dispose();

        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(ticket.Error!.Code).IsEqualTo("save.cancelled");
        await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);
        game.Clock.World.RegisterComponent<int>("later");
    }

    [Test]
    public async Task A_save_needs_an_existing_directory()
    {
        using var folder = new Folder();
        using var session = PersistenceSession.Attach(Small(), folder.Options());
        var ticket = session.Save(Path.Combine(folder.Root, "nowhere", "game.save"));

        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(ticket.Error!.Code).IsEqualTo("file.write");
    }
}
