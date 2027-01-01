using Engine.Gameplay.Activities;
using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

internal enum Routine
{
    /// <summary>The build that saves: one wait of five seconds.</summary>
    Saved,

    /// <summary>The same name with another graph.</summary>
    Changed,

    /// <summary>A second activity beside it.</summary>
    Added,

    /// <summary>The activity under another name.</summary>
    Renamed,
}

internal sealed class Lab : IPersistentGame
{
    private readonly ComponentStore<int> _people;
    private readonly ActivityRuntime _runtime;
    private readonly Activity<int> _job;

    public Lab(Routine routine)
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _people = world.RegisterComponent<int>("people");
        _runtime = new ActivityRuntime(Clock);
        var group = _runtime.AddGroup("work");
        static SimulationDuration Seconds(EntityId actor, int job) => SimulationDuration.FromSeconds(5);
        if (routine == Routine.Added)
        {
            group.Add(Activity.Define<int>("rest", body => body.Wait(Seconds)));
        }

        _job = group.Add(Activity.Define<int>(
            routine == Routine.Renamed ? "labour" : "job",
            body =>
            {
                body.Wait(Seconds);
                if (routine == Routine.Changed)
                {
                    body.Wait(Seconds);
                }
            }));
        _runtime.Seal();
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_people);
        _runtime.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Lab Populate()
    {
        var actor = Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_people).Add(id, 1);
            return id;
        });
        Clock.Execute(_job.Start, new ActivityStart<int>(actor, 0));
        Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        return this;
    }

    private EntityId Actor => Clock.Setup(context =>
    {
        EntityId found = default;
        foreach (var id in context.Read(_people))
        {
            found = id;
        }

        return found;
    });

    public ActivityStatus Status => Clock.Execute(_runtime.Status, Actor);

    public bool StartAgain() => Clock.Execute(_job.Start, new ActivityStart<int>(Actor, 0)).IsCommitted;
}

public class ContentChangeTests
{
    private static string Codes(IEnumerable<PersistenceIssue> issues) =>
        string.Join(' ', issues.Select(i => i.Code).Distinct().Order(StringComparer.Ordinal));

    [Test]
    public async Task A_changed_graph_rejects_a_run_in_progress_and_loads_an_ended_one()
    {
        using var folder = new Folder();
        var running = new Lab(Routine.Saved).Populate().SaveOnce(folder, "running.save");
        var over = new Lab(Routine.Saved).Populate();
        over.Clock.AdvanceBy(SimulationDuration.FromSeconds(10));
        await Assert.That(over.Status).IsEqualTo(ActivityStatus.Completed);
        var ended = over.SaveOnce(folder, "ended.save");

        await Assert.That(Codes(SavedGame.Load(running, () => new Lab(Routine.Changed)).Issues)).IsEqualTo("content.graph");
        await Assert.That(Codes(SavedGame.Load(running, () => new Lab(Routine.Added)).Issues)).IsEqualTo("");

        var loaded = SavedGame.Load(ended, () => new Lab(Routine.Changed));
        await Assert.That(loaded.Issues).IsEmpty();
        await Assert.That(loaded.Game!.Status).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(loaded.Game.StartAgain()).IsTrue();
        loaded.Game.Clock.AdvanceBy(SimulationDuration.FromSeconds(11));
        await Assert.That(loaded.Game.Status).IsEqualTo(ActivityStatus.Completed);

        // The last activity an actor ran is still used by its save.
        await Assert.That(Codes(SavedGame.Load(ended, () => new Lab(Routine.Renamed)).Issues)).IsEqualTo("content.name");
    }

    private static GoodsModule[] Heavier(string name) =>
        [.. GoodsModules.Standard.Select(module => (GoodsModule)(() => module().Select(g => g.Name == name ? g with { UnitMass = g.UnitMass + 1 } : g)))];

    [Test]
    public async Task A_changed_unit_mass_rejects_only_a_save_that_uses_it()
    {
        using var folder = new Folder();
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        world.Clock.Setup(context => world.Goods.Produce.Invoke(context, new(person, world.Id("nail"), 3, person)));
        var path = world.SaveOnce(folder);

        await Assert.That(Codes(SavedGame.Load(path, () => new GoodsWorld(Heavier("nail"))).Issues)).IsEqualTo("content.fact");
        await Assert.That(Codes(SavedGame.Load(path, () => new GoodsWorld(Heavier("backpack"))).Issues)).IsEqualTo("");
    }
}
