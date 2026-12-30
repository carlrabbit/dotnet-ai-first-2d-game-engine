namespace Engine.Gameplay.Tests;

public sealed class CreationTests
{
    /// <summary>Live entities and members of every store the reference helpers create into.</summary>
    private static (int Entities, int Components) Population(ReferenceGame game) =>
        (game.Clock.World.EntityCount, game.Probe(c =>
            Count(c, game.Synthesis.Energy) + Count(c, game.Synthesis.Material) + Count(c, game.Synthesis.Product) +
            Count(c, game.Synthesis.Synthesizers) + Count(c, game.Light.Flashlights) + Count(c, game.Light.Battery)));

    private static int Count<T>(SimContext context, ComponentStore<T> store)
        where T : unmanaged
    {
        var count = 0;
        foreach (var _ in context.Read(store))
        {
            count++;
        }

        return count;
    }

    [Test]
    public async Task ASuccessfulCreationPublishesTheWholeEntity()
    {
        var game = new ReferenceGame();

        var machine = game.SpawnMachine(100, 30);
        var torch = game.SpawnTorch(50);

        await Assert.That(Population(game)).IsEqualTo((2, 6));
        await Assert.That(game.Clock.Execute(game.Synthesis.Applicable, machine)).IsTrue();
        await Assert.That(game.Stock(machine)).IsEqualTo((100L, 30L, 0L));
        await Assert.That(game.Probe(c => (c.Read(game.Light.Battery).Get(torch).Amount, c.Read(game.Light.Flashlights).Has(torch))))
            .IsEqualTo((50L, true));
    }

    [Test]
    [Arguments("negative energy", "quantity.bounds")]
    [Arguments("material over capacity", "quantity.bounds")]
    [Arguments("negative charge", "quantity.bounds")]
    [Arguments("charge over capacity", "quantity.bounds")]
    [Arguments("refused attachment", SynthesisRejection.UnknownRecipe)]
    public async Task ARefusedCreationLeavesNothing(string fault, string reason)
    {
        var game = new ReferenceGame();
        var foreign = new ReferenceGame().Synthesis.Recipes.IdOf("fertilizer");
        var before = Population(game);
        using var evidence = game.Clock.World.Subscribe(new MutationFilter { Outcomes = true });

        var error = await Assert.That(() => fault switch
        {
            "negative energy" => game.SpawnMachine(-1, 30),
            "material over capacity" => game.SpawnMachine(1, 11, capacity: 10),
            "negative charge" => game.SpawnTorch(-1),
            "charge over capacity" => game.SpawnTorch(11, capacity: 10),
            _ => game.SpawnMachine(1, 1, recipe: foreign),
        }).Throws<SimulationException>();
        var published = evidence.Drain().Where(r => r.CommitId != 0).ToArray();

        await Assert.That(error!.Code).IsEqualTo("setup.rejected");
        await Assert.That(error.Message).Contains(reason);
        await Assert.That(published).IsEmpty();
        await Assert.That(Population(game)).IsEqualTo(before);
    }
}
