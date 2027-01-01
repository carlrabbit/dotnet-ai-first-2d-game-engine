using System.Globalization;
using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>The host of docs/greenfield/persistence.md on the decision world, with the public interface only.</summary>
public class HostTests
{
    // The game's own text: what it needs to compose the same stores again.
    private static string Settings(DecisionOptions options) =>
        $"{options.Staged};{options.Leases.ToString(CultureInfo.InvariantCulture)};{options.Claims}";

    private static DecisionWorld Compose(string settings)
    {
        var parts = settings.Split(';');
        return new DecisionWorld(new DecisionOptions
        {
            Staged = bool.Parse(parts[0]),
            Leases = int.Parse(parts[1], CultureInfo.InvariantCulture),
            Claims = bool.Parse(parts[2]),
        });
    }

    private static void Populate(DecisionWorld game)
    {
        var settlement = game.SpawnSettlement();
        var kitchen = game.SpawnPlace(2000, 2000, kitchen: true);
        var pantry = game.SpawnPlace(2600, 2000);
        game.Put(pantry, "grain", 20);
        game.Report(settlement, pantry, "grain", 20);
        game.SpawnClone(2200, 2200, settlement, kitchen, pantry, hunger: 60);
    }

    private static void Frame(DecisionWorld game, PersistenceSession session)
    {
        game.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(100));
        session.Stream(256 * 1024);
    }

    [Test]
    public async Task A_game_is_started_saved_loaded_continued_and_recovered()
    {
        using var folder = new Folder();
        var settings = Settings(new DecisionOptions { Staged = true, Leases = 2, Claims = true });
        var options = new PersistenceOptions
        {
            RecoveryDirectory = folder.Recovery,
            Build = "1.0",
            Settings = settings,
            PassPause = TimeSpan.Zero,
        };
        var savePath = folder.File("game.save");

        // A new game.
        await Assert.That(SavedFile.FindRecovery(options.RecoveryDirectory)).IsEmpty();
        var game = Compose(settings);
        Populate(game);
        var session = PersistenceSession.Attach(game, options);

        // It runs and is saved while it runs.
        SaveTicket? saving = null;
        for (var frame = 0; frame < 100 || saving!.State == SaveState.Pending; frame++)
        {
            Frame(game, session);
            saving ??= frame == 50 ? session.Save(savePath) : null;
        }

        await Assert.That(saving.State).IsEqualTo(SaveState.Saved);

        // Load it and go on; the old game is ended only once the new one is there.
        var header = SavedFile.Inspect(savePath);
        var loaded = SavedGame.Load(savePath, () => Compose(header.Settings));
        await Assert.That(loaded.Issues).IsEmpty();
        session.End();
        session.Dispose();
        game = loaded.Game!;
        await Assert.That(game.Clock.Now).IsEqualTo(saving.Instant!.Value);
        session = PersistenceSession.Attach(game, options);
        for (var frame = 0; frame < 60; frame++)
        {
            Frame(game, session);
        }

        // Crash: the session is dropped without an end.
        session.Finish(session.Save(savePath), TimeSpan.FromSeconds(30));
        var crashedAt = game.Clock.Now;
        var state = WorldDump.Of(game.Clock, RoundTripTests.Recalculated);
        session.Dispose();

        var recovery = SavedFile.FindRecovery(options.RecoveryDirectory).Single();
        await Assert.That(recovery.Problem).IsNull();
        await Assert.That(recovery.Instant).IsEqualTo(crashedAt);
        var recovered = SavedGame.Load(recovery.Path, () => Compose(recovery.Settings));
        await Assert.That(recovered.Issues).IsEmpty();
        game = recovered.Game!;
        await Assert.That(Dumps.Differences(state, WorldDump.Of(game.Clock, RoundTripTests.Recalculated))).IsEqualTo("");

        session = PersistenceSession.Attach(game, options, replaces: recovery);
        for (var frame = 0; frame < 300; frame++)
        {
            Frame(game, session);
        }

        // Save and quit.
        await Assert.That(session.Finish(session.Save(savePath), TimeSpan.FromSeconds(30))).IsTrue();
        session.End();
        session.Dispose();
        await Assert.That(Directory.GetFiles(folder.Recovery)).IsEmpty();
        await Assert.That(SavedFile.Inspect(savePath).Instant).IsEqualTo(game.Clock.Now);
    }
}
