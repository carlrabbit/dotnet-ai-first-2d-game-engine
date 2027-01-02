using Engine.Gameplay.Examples;

namespace Engine.Persistence.Tests;

public class IdentityTests
{
    private static string Saved(Folder folder, string name) => folder.File(name);

    [Test]
    public async Task Every_kind_of_store_is_identical_after_a_load()
    {
        using var folder = new Folder();
        var original = new Depot().Populate();
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new Depot());

        await Assert.That(loaded.Describe()).IsEqualTo(original.Describe());
        await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");

        // Requests arrive in the same order, and the schedules go on.
        original.Advance(2_000);
        loaded.Advance(2_000);
        await Assert.That(loaded.Describe()).IsEqualTo(original.Describe());
    }

    [Test]
    public async Task A_load_in_another_process_translates_identities_and_names()
    {
        using var folder = new Folder();
        ChildProcess.Run("save-depot", folder.Root);
        var expected = await File.ReadAllTextAsync(Saved(folder, "expected.txt"));

        // Other catalogs and worlds come first here, and every list has another order.
        _ = new Depot();
        _ = new Depot(Build.Reordered);
        var loaded = Saves.Loaded(Saved(folder, "depot.save"), () => new Depot(Build.Reordered));

        await Assert.That(loaded.Describe()).IsEqualTo(expected);
    }

    [Test]
    public async Task A_settlement_saved_in_one_process_continues_in_another()
    {
        using var folder = new Folder();
        ChildProcess.Run("save-village", folder.Root);
        var expected = await File.ReadAllTextAsync(folder.File("expected.txt"));
        var loaded = Saves.Loaded(folder.File("village.save"), () => new DecisionWorld(new DecisionOptions { Claims = true }));
        loaded.Run(40);

        await Assert.That(Dumps.Differences(expected, WorldDump.Of(loaded.Clock, RoundTripTests.Recalculated))).IsEqualTo("");
    }

    [Test]
    public async Task An_id_beyond_the_issued_generations_rejects_the_file()
    {
        using var folder = new Folder();
        var path = new Depot().Populate().SaveOnce(folder);

        // The first friend gets a generation that was never issued; the checksum is made right again.
        Tamper.Record(path, "holdings", data =>
        {
            data[4 + 12 + 4] = 99;
            return data;
        });
        var result = SavedGame.Load(path, () => new Depot());

        await Assert.That(result.Game).IsNull();
        await Assert.That(result.Issues.Select(i => i.Code)).Contains("file.damaged");
    }
}
