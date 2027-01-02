using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>What a child process of these tests does; nothing in a normal run.</summary>
public class ChildEntry
{
    private static void SaveAVillage(string directory)
    {
        var village = RoundTripTests.Village(new DecisionOptions { Claims = true }, out _);
        village.Run(5.5);
        using (var session = PersistenceSession.Attach(village, new() { RecoveryDirectory = Path.Combine(directory, "recovery"), Build = "child" }))
        {
            session.Save(Path.Combine(directory, "village.save"), expectSaved: true);
            session.End();
        }

        village.Run(40);
        File.WriteAllText(Path.Combine(directory, "expected.txt"), WorldDump.Of(village.Clock, RoundTripTests.Recalculated));
    }

    private static (Field Game, PersistenceSession Session) Start(string directory, Action<string> probe)
    {
        var game = new Field().Add(20_000);
        var session = PersistenceSession.Attach(game, new()
        {
            RecoveryDirectory = Path.Combine(directory, "recovery"),
            Build = "child",
            Settings = "child settings",
            CaptureInterval = TimeSpan.Zero,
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
            game.Change(i * 150, -i - 1);
        }

        game.Append(1, 5);
        game.Add(100);
        game.Destroy(7);
        game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
    }

    // The process stops at one step of the writer, for the second time it is reached.
    private static void CrashAt(string directory, string step, int count)
    {
        var armed = false;
        var seen = 0;
        var (game, session) = Start(directory, reached =>
        {
            if (armed && reached == step && ++seen == count)
            {
                ChildProcess.Ready(directory);
            }
        });
        ChangeMuch(game);

        // A point that is durable although nothing has acknowledged it is what must come back.
        if (step == "committed")
        {
            File.WriteAllText(Path.Combine(directory, "expected.txt"), WorldDump.Of(game.Clock));
        }

        armed = true;
        while (true)
        {
            session.Pump();
            Thread.Sleep(1);
        }
    }

    // The process stops while an explicit save of the changed state is copied, checked or just renamed.
    private static void CrashWhileSaving(string directory, string step)
    {
        var armed = false;
        var (game, session) = Start(directory, reached =>
        {
            if (armed && reached == step)
            {
                ChildProcess.Ready(directory);
            }
        });
        ChangeMuch(game);
        File.WriteAllText(Path.Combine(directory, "changed.txt"), WorldDump.Of(game.Clock));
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
                using (var session = PersistenceSession.Attach(depot, new() { RecoveryDirectory = Path.Combine(directory, "recovery"), Build = "child" }))
                {
                    session.Save(Path.Combine(directory, "depot.save"), expectSaved: true);
                    session.End();
                }

                break;
            case "save-village":
                SaveAVillage(directory);
                break;
            case "crash-before":
                CrashAt(directory, "write", 1);
                break;
            case "crash-rows":
                CrashAt(directory, "record", 150);
                break;
            case "crash-commit":
                CrashAt(directory, "commit", 1);
                break;
            case "crash-committed":
                CrashAt(directory, "committed", 1);
                break;
            case "crash-copy":
                CrashWhileSaving(directory, "vacuum");
                break;
            case "crash-check":
                CrashWhileSaving(directory, "verify");
                break;
            case "crash-swap":
                CrashWhileSaving(directory, "swap");
                break;
            case "crash-swapped":
                CrashWhileSaving(directory, "swapped");
                break;
            default:
                throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }
    }
}
