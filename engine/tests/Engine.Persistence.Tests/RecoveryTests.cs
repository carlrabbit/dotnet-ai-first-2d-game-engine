using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Crashes are real: the process that was writing is killed.</summary>
public class RecoveryTests
{
    private static async Task LoadsTheExpected(Folder folder, string path)
    {
        var expected = await File.ReadAllTextAsync(folder.File("expected.txt"));
        var loaded = Saves.Loaded(path, () => new Field());
        await Assert.That(Dumps.Differences(expected, WorldDump.Of(loaded.Clock))).IsEqualTo("");
    }

    [Test]
    [Arguments("crash-before")]
    [Arguments("crash-rows")]
    [Arguments("crash-commit")]
    [Arguments("crash-committed")]
    public async Task A_killed_session_leaves_its_last_point(string scenario)
    {
        using var folder = new Folder();
        ChildProcess.RunAndKill(scenario, folder.Root);

        var found = SavedFile.FindRecovery(folder.Recovery).Single();
        await Assert.That(found.Problem).IsNull();
        await Assert.That(found.Build).IsEqualTo("child");
        await Assert.That(found.Settings).IsEqualTo("child settings");
        await LoadsTheExpected(folder, found.Path);

        // A second crash before the new session has a point still finds the old file.
        var game = Saves.Loaded(found.Path, () => new Field());
        using var gate = new ManualResetEventSlim(false);
        var options = new PersistenceOptions { RecoveryDirectory = folder.Recovery, Build = "next", Probe = _ => gate.Wait() };
        var session = PersistenceSession.Attach(game, options, replaces: found);
        session.Pump();
        await Assert.That(File.Exists(found.Path)).IsTrue();

        gate.Set();
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (File.Exists(found.Path))
        {
            await Assert.That(started.Elapsed).IsLessThan(TimeSpan.FromSeconds(30));
            session.Pump();
            Thread.Sleep(1);
        }

        await Assert.That(SavedFile.FindRecovery(folder.Recovery)).IsEmpty();
        session.End();
        await Assert.That(Directory.GetFiles(folder.Recovery, "*.recovery*")).IsEmpty();
    }

    [Test]
    [Arguments("crash-copy", false)]
    [Arguments("crash-check", false)]
    [Arguments("crash-swap", false)]
    [Arguments("crash-swapped", true)]
    public async Task A_kill_during_an_explicit_save_leaves_a_whole_save(string scenario, bool replaced)
    {
        using var folder = new Folder();
        ChildProcess.RunAndKill(scenario, folder.Root);

        if (replaced)
        {
            File.Copy(folder.File("changed.txt"), folder.File("expected.txt"), overwrite: true);
        }

        await LoadsTheExpected(folder, folder.File("game.save"));

        // The recovery file holds the point the save was made from, whether or not the rename happened.
        File.Copy(folder.File("changed.txt"), folder.File("expected.txt"), overwrite: true);
        await LoadsTheExpected(folder, SavedFile.FindRecovery(folder.Recovery).Single().Path);
    }

    [Test]
    public async Task A_running_session_is_not_offered()
    {
        using var folder = new Folder();
        using var session = PersistenceSession.Attach(new Field().Add(10), folder.Options());
        session.Save(folder.File("game.save"), expectSaved: true);

        await Assert.That(SavedFile.FindRecovery(folder.Recovery)).IsEmpty();
        await Assert.That(Directory.GetFiles(folder.Recovery, "*.recovery")).HasSingleItem();

        var path = Directory.GetFiles(folder.Recovery, "*.recovery").Single();
        await Assert.That(SavedFile.Inspect(path).Problem!.Code).IsEqualTo("file.locked");
        await Assert.That(SavedGame.Load(path, () => new Field()).Issues.Single().Code).IsEqualTo("file.locked");
    }

    [Test]
    public async Task A_left_file_is_kept_until_it_is_declined_and_one_without_a_point_is_listed_only_on_request()
    {
        using var folder = new Folder();
        var game = new Field().Add(10);
        var session = PersistenceSession.Attach(game, folder.Options());
        session.Save(folder.File("game.save"), expectSaved: true);
        session.Dispose();

        // A session that ends before its first capture leaves a file without a point.
        PersistenceSession.Attach(new Field().Add(10), folder.Options()).Dispose();
        await File.WriteAllTextAsync(Path.Combine(folder.Recovery, "broken.recovery"), new string('x', 2_000));

        var found = SavedFile.FindRecovery(folder.Recovery);
        await Assert.That(found.Select(f => f.Problem?.Code)).IsEquivalentTo(new string?[] { null, "file.format" });
        var all = SavedFile.FindRecovery(folder.Recovery, includeIncomplete: true);
        await Assert.That(all.Select(f => f.Problem?.Code))
            .IsEquivalentTo(new string?[] { null, "file.format", "file.incomplete" });
        foreach (var file in all)
        {
            file.Delete();
        }

        await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
    }

    [Test]
    public async Task A_running_session_cannot_be_deleted_or_replaced_and_a_changed_file_is_refused()
    {
        using var folder = new Folder();
        var game = new Field().Add(10);
        var session = PersistenceSession.Attach(game, folder.Options());
        session.Settle();
        var path = session.RecoveryPath;
        var running = SavedFile.Inspect(path);

        var refused = Assert.Throws<PersistenceException>(running.Delete);
        await Assert.That(refused.Issues.Single().Code).IsEqualTo("file.locked");
        await Assert.That(File.Exists(path)).IsTrue();

        session.Dispose();
        var seen = SavedFile.FindRecovery(folder.Recovery).Single();
        await Assert.That(SavedFile.FindRecovery(folder.Recovery).Count).IsEqualTo(1);

        // Another point is written into the file after it was looked at.
        Tamper.Execute(path, "UPDATE meta SET value = value + 1 WHERE key = 'point'");
        await Assert.That(Assert.Throws<PersistenceException>(seen.Delete).Issues.Single().Code).IsEqualTo("file.changed");
        var attach = Assert.Throws<PersistenceException>(
            () => PersistenceSession.Attach(new Field().Add(10), folder.Options(), replaces: seen));
        await Assert.That(attach.Issues.Single().Code).IsEqualTo("file.changed");
        await Assert.That(File.Exists(path)).IsTrue();
        await Assert.That(Directory.GetFiles(folder.Recovery, "*.recovery")).HasSingleItem();
    }
}
