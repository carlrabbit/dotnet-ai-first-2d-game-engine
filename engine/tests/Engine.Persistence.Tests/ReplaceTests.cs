using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Only an abandoned recovery file is superseded. A named save is never deleted by a session.</summary>
public class ReplaceTests
{
    private static async Task Refused(Folder folder, string path, string code)
    {
        var before = await File.ReadAllBytesAsync(path);
        var game = Saves.Loaded(path, () => new Field());
        var expected = WorldDump.Of(game.Clock);
        var files = Directory.GetFiles(folder.Root, "*", SearchOption.AllDirectories).Order().ToArray();

        var refused = Assert.Throws<PersistenceException>(
            () => PersistenceSession.Attach(game, folder.Options(), replaces: SavedFile.Inspect(path)));

        await Assert.That(refused.Issues.Single().Code).IsEqualTo(code);
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(before);
        await Assert.That(Directory.GetFiles(folder.Root, "*", SearchOption.AllDirectories).Order().ToArray()).IsEquivalentTo(files);

        // Nothing is tracked, the game goes on, and it can be attached as it is.
        await Assert.That(game.Clock.World.Persisted).IsNull();
        await Assert.That(game.Clock.World.Entities.Dirty).IsNull();
        await Assert.That(WorldDump.Of(game.Clock)).IsEqualTo(expected);
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(50)).Status).IsEqualTo(AdvanceStatus.Reached);
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Settle();
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(before);
        session.End();
    }

    [Test]
    public async Task A_named_save_is_refused_as_the_file_to_replace()
    {
        using var folder = new Folder();
        var path = new Field().Add(100).SaveOnce(folder);

        await Refused(folder, path, "file.replace");
    }

    [Test]
    [Arguments("copy.recovery")]
    [Arguments("00000000000000000000000000000000.recovery")]
    public async Task A_save_or_recovery_under_another_name_is_refused(string name)
    {
        using var folder = new Folder();
        var save = new Field().Add(100).SaveOnce(folder);
        File.Copy(save, folder.File(name));

        await Refused(folder, folder.File(name), "file.replace");
    }

    [Test]
    public async Task A_recovery_file_with_a_second_hard_link_is_refused()
    {
        using var folder = new Folder();
        var first = PersistenceSession.Attach(new Field().Add(10), folder.Options());
        first.Settle();
        first.Dispose();
        var path = SavedFile.FindRecovery(folder.Recovery).Single().Path;
        CreateHardLink(folder.File("other-name"), path);

        await Refused(folder, path, "file.replace");
    }

    [Test]
    public async Task A_recovery_file_in_another_directory_is_replaced()
    {
        using var folder = new Folder();
        var first = PersistenceSession.Attach(new Field().Add(10), folder.Options());
        first.Settle();
        first.Dispose();
        var found = SavedFile.FindRecovery(folder.Recovery).Single();
        var game = Saves.Loaded(found.Path, () => new Field());

        var options = folder.Options() with { RecoveryDirectory = folder.File("moved") };
        using var session = PersistenceSession.Attach(game, options, replaces: found);
        session.Settle();
        session.PumpUntil(_ => !File.Exists(found.Path));

        await Assert.That(SavedFile.FindRecovery(folder.Recovery)).IsEmpty();
        session.End();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true, EntryPoint = "CreateHardLinkW")]
    private static extern bool CreateHardLink(string name, string existing, nint security = 0);
}
