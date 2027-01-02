using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Named saves: what they hold, when the host is paused for one, and what a failure leaves.</summary>
public class SaveTests
{
    private static Field Small(int count = 2_000) => new Field().Add(count);

    private static string Differences(string expected, string path) =>
        Dumps.Differences(expected, WorldDump.Of(Saves.Loaded(path, () => new Field()).Clock));

    private static string Differences(Field expected, string path) => Differences(WorldDump.Of(expected.Clock), path);

    // Holds the writer at one step until released.
    private sealed class Stall(string step) : IDisposable
    {
        private readonly ManualResetEventSlim _release = new(false);
        private readonly ManualResetEventSlim _reached = new(false);

        public bool Armed { get; set; } = true;

        public void Probe(string reached)
        {
            if (Armed && reached == step)
            {
                _reached.Set();
                _release.Wait(TimeSpan.FromSeconds(60));
            }
        }

        public bool Reached() => _reached.Wait(TimeSpan.FromSeconds(30));

        public void Release()
        {
            Armed = false;
            _release.Set();
        }

        public void Dispose() => Release();
    }

    [Test]
    [Arguments("vacuum", "file.write")]
    [Arguments("verify", "save.check")]
    [Arguments("swap", "save.swap")]
    public async Task A_failure_at_any_step_of_publication_leaves_the_previous_save(string step, string code)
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
        await Assert.That(Directory.GetFiles(folder.Root, "*.tmp")).IsEmpty();
        await Assert.That(Directory.GetFiles(folder.Root, "*.lock")).IsEmpty();

        // Publication failed, not the point: the change is recoverable and the game runs.
        await Assert.That(session.Status.Issue).IsNull();
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);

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
    public async Task A_save_behind_a_stalled_write_pauses_until_its_instant_is_captured()
    {
        using var folder = new Folder();
        using var stall = new Stall("write") { Armed = false };
        var game = Small();
        using var session = PersistenceSession.Attach(game, folder.Options(stall.Probe));
        session.Settle();
        stall.Armed = true;
        game.Change(0, -1);
        session.Pump();
        await Assert.That(stall.Reached()).IsTrue();

        game.Change(1, -2);
        var expected = WorldDump.Of(game.Clock);
        var instant = game.Clock.Now;
        var ticket = session.Save(folder.File("game.save"));

        await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);
        await Assert.That(ticket.Captured).IsFalse();
        await Assert.That(ticket.Instant).IsEqualTo(instant);
        await Assert.That(session.Status.Paused).IsTrue();
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Held);
        await Assert.That(Assert.Throws<SimulationException>(() => game.Change(0, -3)).Code).IsEqualTo("time.held");
        await Assert.That(WorldDump.Of(game.Clock)).IsEqualTo(expected);
        await Assert.That(session.Save(folder.File("other.save")).Error!.Code).IsEqualTo("save.busy");

        stall.Release();
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(ticket.State).IsEqualTo(SaveState.Saved);
        await Assert.That(session.Status.Paused).IsFalse();
        await Assert.That(Differences(expected, folder.File("game.save"))).IsEqualTo("");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task After_the_capture_the_game_goes_on_while_the_file_is_published(bool unchanged)
    {
        using var folder = new Folder();
        using var stall = new Stall("vacuum") { Armed = false };
        var game = Small();
        using var session = PersistenceSession.Attach(game, folder.Options(stall.Probe));
        session.Settle();
        var point = session.Status.Point;
        stall.Armed = true;
        if (!unchanged)
        {
            game.Change(0, -1);
        }

        var expected = WorldDump.Of(game.Clock);
        var ticket = session.Save(folder.File("game.save"));
        await Assert.That(ticket.Captured).IsTrue();
        await Assert.That(stall.Reached()).IsTrue();

        // No pause, and no later capture overtakes the point that is being published.
        game.Change(0, -100);
        game.Change(1, -101);
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);
        var status = session.Pump();
        await Assert.That(status.Writer).IsEqualTo(WriterState.Publishing);
        await Assert.That(status.Paused).IsFalse();
        await Assert.That(status.Point).IsEqualTo(unchanged ? point : point + 1);
        await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);

        stall.Release();
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(ticket.State).IsEqualTo(SaveState.Saved);
        await Assert.That(Differences(expected, folder.File("game.save"))).IsEqualTo("");

        session.Settle();
        var path = session.RecoveryPath;
        session.Dispose();
        await Assert.That(Differences(game, path)).IsEqualTo("");
    }

    [Test]
    public async Task An_unsettled_instant_is_saved_once_it_is_settled()
    {
        using var folder = new Folder();
        var game = new Ledger().Populate();
        using var session = PersistenceSession.Attach(game, folder.Options());
        game.Unsettle();
        var ticket = session.Save(folder.File("game.save"));

        await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);
        await Assert.That(ticket.Instant).IsNull();
        await Assert.That(session.Status.Paused).IsFalse();
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(5))).IsFalse();

        game.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(1));
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That(ticket.State).IsEqualTo(SaveState.Saved);
        await Assert.That(ticket.Instant).IsEqualTo(game.Clock.Now);
    }

    [Test]
    public async Task Ending_a_session_cancels_a_pending_save_and_releases_the_world()
    {
        using var folder = new Folder();
        using var stall = new Stall("write");
        var game = Small();
        var session = PersistenceSession.Attach(game, folder.Options(stall.Probe));
        var ticket = session.Save(folder.File("game.save"));
        await Assert.That(stall.Reached()).IsTrue();
        _ = Task.Delay(100).ContinueWith(_ => stall.Release(), TaskScheduler.Default);
        session.End();
        session.End();
        session.Dispose();

        await Assert.That(ticket.State).IsEqualTo(SaveState.Failed);
        await Assert.That(ticket.Error!.Code).IsEqualTo("save.cancelled");
        await Assert.That(File.Exists(folder.File("game.save"))).IsFalse();
        await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);
        game.Clock.World.RegisterComponent<int>("later");
    }

    [Test]
    public async Task Paths_that_could_alias_another_file_are_refused()
    {
        using var folder = new Folder();
        using var session = PersistenceSession.Attach(Small(), folder.Options());
        session.Settle();
        var target = folder.File("target.save");
        session.Save(target, expectSaved: true);
        var linked = folder.File("linked.save");
        CreateHardLink(linked, target);
        var junction = folder.File("junction");
        var inside = folder.File("inside");
        Directory.CreateDirectory(inside);
        using (var link = System.Diagnostics.Process.Start("cmd", ["/c", "mklink", "/J", junction, inside]))
        {
            await link.WaitForExitAsync();
        }

        string[] refused =
        [
            session.RecoveryPath,
            Path.Combine(folder.Recovery, "mine.save"),
            folder.File("old.recovery"),
            folder.File("game.save-wal"),
            folder.File("game.save.lock"),
            folder.File("game.save:stream"),
            folder.File("game.save."),
            folder.File("NUL"),
            folder.File("GAMESA~1.SAV"),
            @"\\localhost\c$\game.save",
            @"\\?\" + folder.File("game.save"),
            linked,
            Path.Combine(junction, "game.save"),
            folder.Root,
        ];
        foreach (var path in refused)
        {
            var ticket = session.Save(path);
            await Assert.That((path, ticket.Error?.Code)).IsEqualTo((path, "file.path"));
        }

        await Assert.That(session.Save(Path.Combine(folder.Root, "nowhere", "game.save")).Error!.Code).IsEqualTo("file.write");
        await Assert.That(session.Status.Paused).IsFalse();
        Directory.Delete(junction);
    }

    [Test]
    public async Task A_destination_another_publisher_holds_is_refused_and_kept()
    {
        using var folder = new Folder();
        var path = folder.File("game.save");
        var game = Small();
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Save(path, expectSaved: true);
        var before = await File.ReadAllBytesAsync(path);
        game.Change(0, -1);
        using (new FileStream(path + ".lock", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var ticket = session.Save(path);
            await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
            await Assert.That(ticket.Error!.Code).IsEqualTo("file.locked");
        }

        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(before);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, EntryPoint = "CreateHardLinkW")]
    private static extern bool CreateHardLink(string name, string existing, nint security = 0);
}
