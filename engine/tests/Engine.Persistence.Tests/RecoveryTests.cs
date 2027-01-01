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
    [Arguments("crash-pending")]
    [Arguments("crash-closing")]
    public async Task A_killed_session_leaves_its_last_point(string scenario)
    {
        using var folder = new Folder();
        ChildProcess.RunAndKill(scenario, folder.Root);

        var found = SavedFile.FindRecovery(folder.Root).Single();
        await Assert.That(found.Problem).IsNull();
        await Assert.That(found.Build).IsEqualTo("child");
        await Assert.That(found.Settings).IsEqualTo("child settings");
        await LoadsTheExpected(folder, found.Path);

        // A second crash before the new session has a point still finds the old file.
        var game = Saves.Loaded(found.Path, () => new Field());
        using var gate = new ManualResetEventSlim(false);
        var options = new PersistenceOptions { RecoveryDirectory = folder.Root, Build = "next", Probe = _ => gate.Wait() };
        var session = PersistenceSession.Attach(game, options, replaces: found);
        session.Stream(64 * 1024);
        await Assert.That(File.Exists(found.Path)).IsTrue();

        gate.Set();
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (File.Exists(found.Path))
        {
            await Assert.That(started.Elapsed).IsLessThan(TimeSpan.FromSeconds(30));
            session.Stream(64 * 1024);
            Thread.Sleep(1);
        }

        await Assert.That(SavedFile.FindRecovery(folder.Root)).IsEmpty();
        session.End();
        await Assert.That(Directory.GetFiles(folder.Root, "*.recovery*")).IsEmpty();
    }

    [Test]
    public async Task A_kill_during_an_explicit_save_leaves_the_previous_save()
    {
        using var folder = new Folder();
        ChildProcess.RunAndKill("crash-saving", folder.Root);

        await LoadsTheExpected(folder, folder.File("game.save"));
        await Assert.That(SavedFile.FindRecovery(folder.Root).Single().Problem).IsNull();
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
    public async Task A_left_file_is_kept_until_it_is_declined_and_one_without_a_point_is_removed()
    {
        using var folder = new Folder();
        var game = new Field().Add(10);
        var session = PersistenceSession.Attach(game, folder.Options());
        session.Save(folder.File("game.save"), expectSaved: true);
        session.Dispose();
        using (var gate = new ManualResetEventSlim(false))
        {
            var empty = PersistenceSession.Attach(new Field().Add(10), folder.Options(probe: _ => gate.Wait()));
            _ = Task.Delay(50).ContinueWith(_ => gate.Set(), TaskScheduler.Default);
            empty.Dispose();
        }

        await File.WriteAllTextAsync(Path.Combine(folder.Recovery, "broken.recovery"), new string('x', 2_000));

        var found = SavedFile.FindRecovery(folder.Recovery);
        await Assert.That(found.Select(f => f.Problem?.Code)).IsEquivalentTo(new string?[] { null, "file.format" });
        await Assert.That(SavedFile.FindRecovery(folder.Recovery).Count).IsEqualTo(2);
        foreach (var file in found)
        {
            file.Delete();
        }

        await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
    }
}
