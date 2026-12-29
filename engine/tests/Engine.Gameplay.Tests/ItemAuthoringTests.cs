using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>Additive authoring, content validation and atomic composed creation.</summary>
public sealed class ItemAuthoringTests
{
    private static IEnumerable<GoodsDefinition> Rivets() =>
        [new("rivet", GoodsCategory.Material, 3) { Stockable = true, Stackable = true }];

    [Test]
    public async Task AnAddedModuleUsesTheExistingMechanics()
    {
        var world = new GoodsWorld([.. GoodsModules.Standard, Rivets]);
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        var results = new List<(bool, long, long)>();

        // The added definition and both standard variants run through one set of operations.
        foreach (var name in new[] { "nail", "screw", "rivet" })
        {
            world.Fill(shelf, name, 10);
            var moved = world.Run(world.Goods.Transfer, new(shelf, person, world.Id(name), 4, person));
            var pile = world.Clock.Execute(world.Goods.Materialize, new(person, world.Id(name), 4, person, person));
            results.Add((moved.IsCommitted && pile.Result.IsCommitted, world.Stock(shelf, name), world.Collection(pile.Id).Quantity));
        }

        await Assert.That(results.SequenceEqual([(true, 6L, 4L), (true, 6L, 4L), (true, 6L, 4L)])).IsTrue();
        await Assert.That(world.Carried(person)).IsEqualTo((4 * 5) + (4 * 8) + (4 * 3));
        // A headless definition needs no physical definition or light capability.
        await Assert.That((world.Catalog[world.Id("rivet")].Physical, world.Catalog[world.Id("rivet")].Light)).IsEqualTo(((string?)null, (LightSpec?)null));
    }

    [Test]
    public async Task InvalidContentIsRefusedBeforeAWorldExists()
    {
        static IEnumerable<GoodsDefinition> Broken() =>
        [
            new("lamp", GoodsCategory.Gear, -1) { Light = new("sun", 0) },
            new("bag", GoodsCategory.Gear, 1) { Stockable = true, Container = new(GoodsCategory.All), Physical = "nowhere" },
            new("nail", 0, 1),
        ];

        var refused = await Assert.That(() => new GoodsWorld([.. GoodsModules.Standard, Broken])).Throws<DefinitionException>();
        // A heavy item is balancing, not invalid content.
        var heavy = new GoodsWorld([() => [new("anvil", GoodsCategory.Material, long.MaxValue / 2)]]);

        await Assert.That(refused!.Findings.Order(StringComparer.Ordinal).SequenceEqual(
            new[]
            {
                "'bag': physical definition 'nowhere' is not in the catalog",
                "'bag': stock keeps no contents or individual state",
                "'lamp': light 'sun' is not defined",
                "'lamp': the battery capacity is positive",
                "'lamp': the mass is not negative",
                "'nail' is defined twice",
                "'nail': it has a category",
            }.Order(StringComparer.Ordinal))).IsTrue();
        await Assert.That(heavy.Catalog.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ALateInitializationRefusalLeavesNothing()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0, carryLimit: 500);
        var before = world.Snapshot(person);
        (int, int, int, int) Population() => world.Probe(c =>
        {
            int items = 0, weights = 0, lights = 0, batteries = 0;
            foreach (var _ in c.Read(world.Items.Items))
            {
                items++;
            }

            foreach (var _ in c.Read(world.Mass.Weights))
            {
                weights++;
            }

            foreach (var _ in c.Read(world.Light.Flashlights))
            {
                lights++;
            }

            foreach (var _ in c.Read(world.Light.Battery))
            {
                batteries++;
            }

            return (items, weights, lights, batteries);
        });
        var population = Population();

        // Refused by the last part, after the item and its light were staged; by the light part; and by an unknown id.
        var tooHeavy = world.Clock.Execute(world.Spawn, new SpawnGoods(world.Id("backpack"), Into: person));
        var overfull = world.Clock.Execute(world.Spawn, new SpawnGoods(world.Id("torch"), Charge: 2_000));
        var unknown = world.Clock.Execute(world.Spawn, new SpawnGoods(default));
        var unstackable = world.Clock.Execute(world.Spawn, new SpawnGoods(world.Id("torch"), Quantity: 3));

        await Assert.That((tooHeavy.Result.Reason, overfull.Result.Reason, unknown.Result.Reason, unstackable.Result.Reason))
            .IsEqualTo((MassRejection.Capacity, Reservoir.BoundsRule, GoodsRejection.UnknownDefinition, InventoryRejection.NotConvertible));
        await Assert.That(new[] { tooHeavy.Id, overfull.Id, unknown.Id, unstackable.Id }.All(id => id.IsNone)).IsTrue();
        await Assert.That(Population()).IsEqualTo(population);
        // Consumed entity identities are not reused by the refused scopes, so only the key bound may differ.
        await Assert.That(world.Snapshot(person).Split('\n')[1]).IsEqualTo(before.Split('\n')[1]);
    }

    [Test]
    public async Task PartDependenciesAreValidatedWhenComposed()
    {
        static InitializationPart<int> Part(string name, params string[] requires) => new(name, AccessSet.None, static (_, _, _) => null, requires);

        await Assert.That(() => Spawning.Define("a", Part("second", "first"), Part("first"))).Throws<ArgumentException>();
        await Assert.That(() => Spawning.Define("b", Part("first"), Part("first"))).Throws<ArgumentException>();
        await Assert.That(Spawning.Define("c", Part("first"), Part("second", "first")).Access.IsExclusive).IsTrue();
    }
}
