namespace Engine.Gameplay.Tests;

public sealed class DefinitionTests
{
    [Test]
    public async Task IdsNameDefinitionsOfTheirOwnCatalogOnly()
    {
        var authored = new List<ResourceDefinition> { new("charge", "mWh"), new("water", "ml") };
        var catalog = new DefinitionCatalog<ResourceDefinition>(authored);
        var twin = new DefinitionCatalog<ResourceDefinition>(authored);
        authored[0] = new("changed", "x");
        authored.Add(new("late", "x"));
        var id = catalog.IdOf("charge");

        await Assert.That((catalog.Count, catalog[id].Name, catalog[id].Unit)).IsEqualTo((2, "charge", "mWh"));
        await Assert.That(twin.IdOf("charge")).IsNotEqualTo(id);
        await Assert.That((twin.Contains(id), twin.TryGet(id, out _), catalog.TryGet(default, out _))).IsEqualTo((false, false, false));
        await Assert.That(() => twin[id]).Throws<ArgumentException>();
        await Assert.That(() => catalog[default]).Throws<ArgumentException>();
        await Assert.That(() => catalog.IdOf("changed")).Throws<KeyNotFoundException>();
    }

    [Test]
    public async Task EveryMissingDependencyIsReportedBeforeAnyDefinitionExists()
    {
        var resources = new DefinitionCatalog<ResourceDefinition>([new("charge", "mWh")]);
        var foreign = new DefinitionCatalog<ResourceDefinition>([new("charge", "mWh")]).IdOf("charge");
        var broken = new RecipeDefinition("broken", foreign, -1, default, 1, resources.IdOf("charge"), 1, default);

        var error = await Assert.That(() => new DefinitionCatalog<RecipeDefinition>(
            [broken, broken], r => RecipeDefinition.Validate(r, resources))).Throws<DefinitionException>();

        await Assert.That(error!.Findings.Length).IsEqualTo(9);
        await Assert.That(error.Findings).Contains("'broken' is defined twice");
        await Assert.That(error.Findings).Contains("'broken': energy is not a known resource");
    }
}
