using Engine.Simulation;
using Microsoft.Data.Sqlite;

namespace Engine.Persistence.Tests;

public class CompatibilityTests
{
    private static string Codes(IEnumerable<PersistenceIssue> issues) =>
        string.Join(' ', issues.Select(i => i.Code).Distinct().Order(StringComparer.Ordinal));

    /// <summary>The codes a load into the build reports; empty when it loads.</summary>
    private static string Load(Build build, Action<Depot>? loaded = null, bool notes = true, string thing = "brick")
    {
        using var folder = new Folder();
        var path = new Depot().Populate(notes, thing).SaveOnce(folder);
        var result = SavedGame.Load(path, () => new Depot(build));
        if (result.Game is { } game)
        {
            loaded?.Invoke(game);
        }

        return Codes(result.Issues);
    }

    [Test]
    public async Task Added_content_of_every_kind_keeps_a_save_loading()
    {
        string? state = null;
        await Assert.That(Load(new() { Things = ["zinc", "apple", "brick", "coal"] })).IsEqualTo("");
        await Assert.That(Load(new() { Colours = ["red", "green", "blue", "grey"] })).IsEqualTo("");
        await Assert.That(Load(new() { Moods = MoodKind.More })).IsEqualTo("");
        await Assert.That(Load(new() { ExtraStore = true })).IsEqualTo("");

        // A new system first runs at its next regular instant: 70 ms steps from 250 ms are 280, 350, ...
        await Assert.That(Load(new() { ExtraSystem = true }, game =>
        {
            game.Advance(29);
            state = game.Describe();
            game.Advance(1);
            state += "|" + game.Describe();
        })).IsEqualTo("");
        var ledger = state!.Split('|').Select(s => s.Split('\n')[^1].Split(' ')[9]).ToArray();
        await Assert.That(ledger).IsEquivalentTo(new[] { "0", "1" });
    }

    [Test]
    public async Task A_removed_or_renamed_thing_rejects_only_a_save_that_uses_it()
    {
        await Assert.That(Load(new() { WithoutNotes = true }, notes: false)).IsEqualTo("");
        await Assert.That(Load(new() { WithoutNotes = true })).IsEqualTo("content.store");
        await Assert.That(Load(new() { Things = ["apple", "brick"] })).IsEqualTo("content.name");
        await Assert.That(Load(new() { Things = ["apple", "brick", "coke"] })).IsEqualTo("content.name");

        // The only holder of an apple was destroyed, so nothing of the save names one.
        await Assert.That(Load(new() { Things = ["brick", "coal"] })).IsEqualTo("");

        // No body of the save holds a brick here.
        await Assert.That(Load(new() { Things = ["apple", "coal"] }, thing: "apple")).IsEqualTo("");
        await Assert.That(Load(new() { Colours = ["red", "green", "navy"] })).IsEqualTo("content.name");
    }

    [Test]
    public async Task Changed_fields_and_enum_members_are_rejected()
    {
        await Assert.That(Load(new() { LongerNotes = true })).IsEqualTo("content.layout");
        await Assert.That(Load(new() { LongerNotes = true }, notes: false)).IsEqualTo("");
        await Assert.That(Load(new() { Moods = MoodKind.Renumbered })).IsEqualTo("content.layout");
    }

    [Test]
    public async Task A_changed_map_or_fact_is_rejected_and_a_changed_interval_loads()
    {
        await Assert.That(Load(new() { MapHash = "map-2" })).IsEqualTo("content.map");
        await Assert.That(Load(new() { Weight = "2" })).IsEqualTo("content.fact");
        await Assert.That(Load(new() { TickMilliseconds = 40 })).IsEqualTo("");
    }

    [Test]
    public async Task All_differences_are_reported_together()
    {
        using var folder = new Folder();
        var path = new Depot().Populate().SaveOnce(folder);
        var result = SavedGame.Load(path, () => new Depot(new() { WithoutNotes = true, MapHash = "map-2", Things = ["apple", "brick"] }));

        await Assert.That(result.Game).IsNull();
        await Assert.That(Codes(result.Issues)).IsEqualTo("content.map content.name content.store");
        await Assert.That(result.Issues.Single(i => i.Code == "content.store").Store).IsEqualTo("notes");
        await Assert.That(result.Issues.Single(i => i.Code == "content.name").Name).IsEqualTo("coal");
    }

    [Test]
    public async Task Damaged_truncated_and_foreign_files_are_rejected()
    {
        using var folder = new Folder();
        var path = new Depot().Populate().SaveOnce(folder);
        var bytes = await File.ReadAllBytesAsync(path);

        string Try(string file) => Codes(SavedGame.Load(file, () => new Depot()).Issues);

        var truncated = folder.File("truncated.save");
        await File.WriteAllBytesAsync(truncated, bytes[..(bytes.Length / 2)]);
        var text = folder.File("text.save");
        await File.WriteAllTextAsync(text, new string('x', 4_000));
        var other = folder.File("other.save");
        using (var connection = Sqlite.Open(other, SqliteOpenMode.ReadWriteCreate))
        {
            Sqlite.Execute(connection, "CREATE TABLE meta (key TEXT PRIMARY KEY, value)");
        }

        var changed = folder.File("changed.save");
        File.Copy(path, changed);
        Tamper.Record(changed, "ledger", data => { data[3] ^= 1; return data; }, keepChecksum: true);

        await Assert.That(Try(truncated)).IsEqualTo("file.damaged");
        await Assert.That(Try(text)).IsEqualTo("file.format");
        await Assert.That(Try(other)).IsEqualTo("file.format");
        await Assert.That(Try(changed)).IsEqualTo("file.damaged");
        await Assert.That(Try(folder.File("none.save"))).IsEqualTo("file.missing");
        await Assert.That(SavedFile.Inspect(text).Problem!.Code).IsEqualTo("file.format");
    }

    [Test]
    public async Task A_failed_load_leaves_the_running_game_and_the_files_untouched()
    {
        using var folder = new Folder();
        var running = new Depot().Populate();
        var path = folder.File("game.save");
        using var session = PersistenceSession.Attach(running, folder.Options());
        session.Save(path, expectSaved: true);
        var before = running.Describe();
        var bytes = await File.ReadAllBytesAsync(path);
        var files = Directory.GetFiles(folder.Root, "*", SearchOption.AllDirectories).Order().ToArray();

        var result = SavedGame.Load(path, () => new Depot(new() { MapHash = "map-2" }));

        await Assert.That(result.Game).IsNull();
        await Assert.That(running.Describe()).IsEqualTo(before);
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(bytes);
        await Assert.That(Directory.GetFiles(folder.Root, "*", SearchOption.AllDirectories).Order().ToArray()).IsEquivalentTo(files);
    }

    [Test]
    public async Task Attach_names_every_undeclared_store_and_leaves_the_world_as_it_was()
    {
        using var folder = new Folder();
        var game = new Depot(new() { ForgetsStores = true });
        var refused = Assert.Throws<PersistenceException>(() => PersistenceSession.Attach(game, folder.Options()));

        await Assert.That(refused.Issues.Select(i => (i.Code, i.Store)))
            .IsEquivalentTo(new (string, string?)[] { ("store.undeclared", "trail"), ("store.undeclared", "ledger") });
        await Assert.That(Directory.Exists(folder.Recovery)).IsFalse();
        game.Clock.World.RegisterComponent<int>("later");
    }

    [Test]
    public async Task A_composition_with_state_or_a_second_session_is_refused()
    {
        using var folder = new Folder();
        var path = new Depot().Populate().SaveOnce(folder);

        await Assert.That(Codes(SavedGame.Load(path, () => new Depot().Populate()).Issues)).IsEqualTo("world.populated");

        var game = new Depot();
        using var session = PersistenceSession.Attach(game, folder.Options());
        var second = Assert.Throws<PersistenceException>(() => PersistenceSession.Attach(game, folder.Options()));
        await Assert.That(second.Issues[0].Code).IsEqualTo("session.attached");
        var late = Assert.Throws<SimulationException>(() => game.Clock.World.RegisterComponent<int>("later"));
        await Assert.That(late.Code).IsEqualTo("store.attached");
    }
}
