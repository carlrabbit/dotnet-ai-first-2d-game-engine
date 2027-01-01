using Engine.Gameplay.Examples;
using Engine.Planning;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

public class RoundTripTests
{
    // Routes are calculated again after a load.
    internal static readonly string[] Recalculated =
    [
        "movement.movers/Route", "movement.movers/Leg", "movement.movers/Waypoint",
        "movement.movers/Maneuver.", "movement.movers/Progress.Basis",
    ];

    internal static DecisionWorld Village(DecisionOptions options, out EntityId settlement)
    {
        var world = new DecisionWorld(options);
        settlement = world.SpawnSettlement();
        var kitchen = world.SpawnPlace(2000, 2000, kitchen: true);
        var pantry = world.SpawnPlace(2600, 2000);
        var well = world.SpawnPlace(2000, 2600);
        foreach (var (place, good) in new[] { (pantry, "grain"), (well, "water") })
        {
            world.Put(place, good, 20);
            world.Report(settlement, place, good, 20);
        }

        for (var i = 0; i < 3; i++)
        {
            world.SpawnClone(2200 + (i * 150), 2200, settlement, kitchen, pantry, hunger: 55 + i);
        }

        world.SpawnZombie(5000, 5000);
        return world;
    }

    [Test]
    [Arguments(false, false, false)]
    [Arguments(true, false, false)]
    [Arguments(false, false, true)]
    [Arguments(false, true, true)]
    public async Task A_village_continues_after_a_load_as_it_would_have_without(bool staged, bool bound, bool claims)
    {
        var options = new DecisionOptions { Staged = staged, Bound = bound, Claims = claims };
        var seen = new HashSet<string>();

        // Several moments, so that actors are caught walking, taking, cooking and eating.
        foreach (var seconds in new[] { 0.3, 2.0, 5.5, 11.0, 23.0 })
        {
            using var folder = new Folder();
            var original = Village(options, out _);
            original.Run(seconds);
            var path = original.SaveOnce(folder);
            foreach (var line in WorldDump.Of(original.Clock).Split('\n'))
            {
                seen.Add(line.Split(':')[0]);
            }
            var loaded = Saves.Loaded(path, () => new DecisionWorld(options));

            await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock, Recalculated), WorldDump.Of(loaded.Clock, Recalculated))).IsEqualTo("");

            original.Run(40);
            loaded.Run(40);
            await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock, Recalculated), WorldDump.Of(loaded.Clock, Recalculated))).IsEqualTo("");
        }

        // The moments did catch claims, knowledge, memberships and plans in the middle of their work.
        var stores = string.Join(' ', seen.Where(s => s.Contains("claims") || s.Contains("knows") || s.Contains("member") || s.Contains("plan")).Order());
        Console.WriteLine(stores);
        await Assert.That(stores).Contains("knows");
        await Assert.That(stores).Contains("plan");
        await Assert.That(!claims || stores.Contains("claims")).IsTrue();
    }

    [Test]
    public async Task Needs_and_activities_survive_a_load()
    {
        using var folder = new Folder();
        var original = new NeedsWorld();
        original.SpawnCharacter(hunger: 60, food: 5);
        original.SpawnCharacter(hunger: 10, exercise: 80);
        original.Clock.AdvanceBy(SimulationDuration.FromSeconds(30));
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new NeedsWorld());

        await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
        original.Clock.AdvanceBy(SimulationDuration.FromSeconds(600));
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(600));
        await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
    }

    [Test]
    public async Task A_perception_settlement_survives_a_load()
    {
        using var folder = new Folder();
        var original = new PerceptionWorld().Populate();
        original.Advance(SimulationDuration.FromSeconds(3));
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new PerceptionWorld());

        await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
        original.Advance(SimulationDuration.FromSeconds(5));
        loaded.Advance(SimulationDuration.FromSeconds(5));
        await Assert.That(Dumps.Differences(WorldDump.Of(original.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
    }

    [Test]
    public async Task An_empty_composition_of_every_example_saves_and_loads()
    {
        using var folder = new Folder();
        await Empty(() => new ReferenceGame(), folder);
        await Empty(() => new ActivityWorld(), folder);
        await Empty(() => new GoodsWorld(), folder);
        await Empty(() => new FarmHomestead(new GoodsWorld()), folder);
        await Empty(() => new DecisionWorld(new DecisionOptions { Staged = true, Bound = true, Leases = 2 }), folder);
    }

    private static async Task Empty<TGame>(Func<TGame> compose, Folder folder)
        where TGame : class, IPersistentGame
    {
        var game = compose();
        game.Clock.AdvanceBy(SimulationDuration.Zero);
        var result = SavedGame.Load(game.SaveOnce(folder, typeof(TGame).Name + ".save"), compose);
        await Assert.That(string.Join('\n', result.Issues)).IsEqualTo("");
    }
}
