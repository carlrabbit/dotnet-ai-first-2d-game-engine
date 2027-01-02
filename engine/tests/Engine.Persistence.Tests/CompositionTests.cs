using Engine.Gameplay.Examples;
using Engine.Simulation;
using Microsoft.Data.Sqlite;

namespace Engine.Persistence.Tests;

public class CompositionTests
{
    private static IEnumerable<(string Name, Func<IPersistentGame> Compose)> Examples() =>
    [
        ("reference", () => new ReferenceGame()),
        ("activity", () => new ActivityWorld()),
        ("goods", () => new GoodsWorld()),
        ("farm", () => new FarmHomestead(new GoodsWorld())),
        ("needs", () => new NeedsWorld()),
        ("perception", () => new PerceptionWorld()),
        ("decision", () => new DecisionWorld()),
        ("staged", () => new DecisionWorld(new DecisionOptions { Staged = true, Claims = true, Leases = 2 })),
    ];

    [Test]
    public async Task Composing_an_example_creates_no_entity()
    {
        foreach (var (name, compose) in Examples())
        {
            var game = compose();
            var entities = game.Clock.Setup(context => context.EntityKeyBound);
            await Assert.That((name, entities)).IsEqualTo((name, 0));
        }
    }

    [Test]
    public async Task Saved_names_carry_no_version_of_an_assembly()
    {
        using var folder = new Folder();
        foreach (var (name, compose) in Examples())
        {
            var game = compose();
            game.Clock.AdvanceBy(SimulationDuration.Zero);
            var path = game.SaveOnce(folder, name + ".save");
            using var connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name || ' ' || layout FROM store UNION ALL SELECT list || ' ' || name || ' ' || fact FROM name";
            using var reader = command.ExecuteReader();
            var rows = 0;
            while (reader.Read())
            {
                rows++;
                var text = reader.GetString(0);
                await Assert.That(text).DoesNotContain("Version=");
                await Assert.That(text).DoesNotContain("PublicKeyToken");
            }

            await Assert.That(rows).IsGreaterThan(0);
        }
    }

    [Test]
    public async Task Only_the_handoff_stores_of_the_examples_are_scratch()
    {
        using var folder = new Folder();
        var game = new DecisionWorld(new DecisionOptions { Staged = true, Leases = 2 });
        game.Clock.AdvanceBy(SimulationDuration.Zero);
        var path = game.SaveOnce(folder);
        using var connection = Sqlite.Open(path, SqliteOpenMode.ReadOnly);
        var saved = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM store WHERE id > 0";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                saved.Add(reader.GetString(0));
            }
        }

        var scratch = game.Clock.World.Stores.Select(s => s.Name).Except(saved).ToArray();
        await Assert.That(scratch.Where(n =>
            !(n.StartsWith("decision.produce.", StringComparison.Ordinal) || n == "decision.commit" || n.StartsWith("decision.lane.", StringComparison.Ordinal))))
            .IsEmpty();
        await Assert.That(scratch).IsNotEmpty();
    }

    [Test]
    public async Task Two_periodic_systems_cannot_share_a_name()
    {
        var clock = new SimulationWorld().Coordinate();
        var tick = Operation.Define<PeriodicTick, CommitResult>(
            "tick", AccessSet.Of(), (context, _) => context.Atomic(0, static (_, _) => Decision.Commit));
        clock.AddFixedStep(tick, SimulationDuration.FromSeconds(1), SimulationInstant.Zero);
        var refused = Assert.Throws<SimulationException>(
            () => clock.AddFixedStep(tick, SimulationDuration.FromSeconds(2), SimulationInstant.Zero));

        await Assert.That(refused.Code).IsEqualTo("time.duplicate");
    }
}
