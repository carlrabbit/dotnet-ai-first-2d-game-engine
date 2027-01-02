using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Terrain that is composed in another order, with other geometry, or without a context a save uses.</summary>
public class TerrainChangeTests
{
    private static NavigationProfile[] Walkers => [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }];

    private static Manifest Before() => new Manifest().Context("roof")
        .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
        .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
        .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional: true);

    // Another context comes first, so the roof gets another number; so does the connection. The ground has a
    // new obstacle across the straight way to the connection.
    private static Manifest After() => new Manifest().Context("cellar").Context("roof")
        .Domain("under", "cellar", Manifest.Box(0, 0, 1000, 1000))
        .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000), Manifest.Box(450, 300, 500, 700))
        .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
        .Connect("hatch", "ground", (900, 900), "cellar", (900, 900), bidirectional: true)
        .Connect("up", "ground", (600, 500), "roof", (200, 500), bidirectional: true);

    private static string Codes(IEnumerable<PersistenceIssue> issues) =>
        string.Join(' ', issues.Select(i => i.Code).Distinct().Order(StringComparer.Ordinal));

    // A walker part way to a goal on the roof.
    private static string Saved(Folder folder)
    {
        var game = new NavGame(Before(), Walkers);
        var actor = game.World.Actor(100, 500);
        game.World.Go(actor, game.World.At(800, 800, "roof"));
        game.World.Run(2);
        return game.SaveOnce(folder);
    }

    [Test]
    public async Task Reordered_and_added_contexts_and_changed_geometry_load_and_the_walk_goes_on()
    {
        using var folder = new Folder();
        var loaded = Saves.Loaded(Saved(folder), () => new NavGame(After(), Walkers));
        var mover = loaded.OnlyMover();

        await Assert.That(loaded.OnlyContext()).IsEqualTo("ground");
        var receipt = loaded.World.Current(mover);
        await Assert.That(loaded.World.Movement is not null).IsTrue();
        for (var i = 0; i < 100 && loaded.World.Inspect(receipt).Status != MovementStatus.AwaitingTransition; i++)
        {
            loaded.World.Run(1);
        }

        var state = loaded.World.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        await Assert.That(loaded.World.Content.Connections[loaded.World.Mover(mover).Connection].Id).IsEqualTo("up");
        var completed = loaded.Clock.Execute(
            loaded.World.Movement!.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(completed.IsCommitted).IsTrue();
        for (var i = 0; i < 100 && loaded.World.Inspect(receipt).Status != MovementStatus.Arrived; i++)
        {
            loaded.World.Run(1);
        }

        await Assert.That(loaded.OnlyContext()).IsEqualTo("roof");
        await Assert.That(loaded.World.Position(mover)).IsEqualTo((800, 800));
    }

    [Test]
    public async Task A_context_the_save_uses_must_still_exist()
    {
        using var folder = new Folder();
        var without = new Manifest()
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "ground", Manifest.Box(2000, 0, 3000, 1000));
        var result = SavedGame.Load(Saved(folder), () => new NavGame(without, [NavWorld.Walker() with { Domains = ["land", "top"] }]));

        await Assert.That(result.Game).IsNull();
        await Assert.That(result.Issues.Any(i => i.Code == "content.name" && i.Name == "roof")).IsTrue();
        await Assert.That(Codes(result.Issues)).DoesNotContain("content.map");
    }
}
