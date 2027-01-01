namespace Engine.Persistence.Tests;

/// <summary>What a child process of these tests does; nothing in a normal run.</summary>
public class ChildEntry
{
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
            default:
                throw new InvalidOperationException($"Unknown scenario '{scenario}'.");
        }
    }
}
