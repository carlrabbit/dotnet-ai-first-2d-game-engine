using Engine.Gameplay.Examples;
namespace Engine.Persistence.Tests;

/// <summary>What a child process of these tests does; nothing in a normal run.</summary>
public class ChildEntry
{
    private static void SaveAVillage(string directory)
    {
        var village = RoundTripTests.Village(new DecisionOptions { Claims = true }, out _);
        village.Run(5.5);
        using (var session = PersistenceSession.Attach(village, new() { RecoveryDirectory = directory, Build = "child" }))
        {
            session.Save(Path.Combine(directory, "village.save"), expectSaved: true);
            session.End();
        }

        village.Run(40);
        File.WriteAllText(Path.Combine(directory, "expected.txt"), WorldDump.Of(village.Clock, RoundTripTests.Recalculated));
    }

    private static (Field Game, PersistenceSession Session) Start(string directory, Action<string> probe)
    {
        var game = new Field().Add(60_000);
        var session = PersistenceSession.Attach(game, new()
        {
            RecoveryDirectory = directory,
            Build = "child",
            Settings = "child settings",
            PassPause = TimeSpan.Zero,
            Buffers = 8,
            Probe = probe,
        });
        session.Save(Path.Combine(directory, "game.save"), expectSaved: true);
        File.WriteAllText(Path.Combine(directory, "expected.txt"), WorldDump.Of(game.Clock));
        return (game, session);
    }

    private static void ChangeMuch(Field game)
    {
        for (var i = 0; i < 100; i++)
        {
            game.Change(i * 500, -i - 1);
        }

        game.Append(1, 5);
        game.Add(100);
    }

    // Blocks of the next pass are committed as pending and the pass is left open.
    private static void CrashWithPendingBlocks(string directory)
    {
        var commits = 0;
        var (game, session) = Start(directory, step => commits += step == "commit" ? 1 : 0);
        ChangeMuch(game);
        var before = commits;
        session.Stream(1);
        SpinWait.SpinUntil(() => Volatile.Read(ref commits) > before, TimeSpan.FromSeconds(30));
        Thread.Sleep(200);
        ChildProcess.Ready(directory);
    }

    // The process stops with everything of the closing transaction written and not committed.
    private static void CrashInsideTheClosingTransaction(string directory)
    {
        var armed = false;
        var closing = false;
        var (game, session) = Start(directory, step =>
        {
            closing |= armed && step == "close";
            if (closing && step == "commit")
            {
                ChildProcess.Ready(directory);
            }
        });
        ChangeMuch(game);
        armed = true;
        while (true)
        {
            session.Stream(64 * 1024);
            Thread.Sleep(1);
        }
    }

    private static void CrashWhileSaving(string directory)
    {
        var armed = false;
        var (game, session) = Start(directory, step =>
        {
            if (armed && step == "verify")
            {
                ChildProcess.Ready(directory);
            }
        });
        ChangeMuch(game);
        armed = true;
        session.Finish(session.Save(Path.Combine(directory, "game.save")), TimeSpan.FromSeconds(80));
    }

    [Test]
    public void Run_the_scenario_of_the_environment()
    {
        if (Environment.GetEnvironmentVariable(ChildProcess.Scenario) is not { } scenario)
        {
            return;
        }

        var directory = Environment.GetEnvironmentVariable(ChildProcess.Directory)!;
        switch (scenario)
        {
            case "save-depot":
                var depot = new Depot().Populate();
                File.WriteAllText(Path.Combine(directory, "expected.txt"), depot.Describe());
                using (var session = PersistenceSession.Attach(depot, new() { RecoveryDirectory = directory, Build = "child" }))
                {
                    session.Save(Path.Combine(directory, "depot.save"), expectSaved: true);
                    session.End();
                }

                break;
            case "save-village":
                SaveAVillage(directory);
                break;
            case "crash-pending":
                CrashWithPendingBlocks(directory);
                break;
            case "crash-closing":
                CrashInsideTheClosingTransaction(directory);
                break;
            case "crash-saving":
                CrashWhileSaving(directory);
                break;
            default:
                throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }
    }
}
