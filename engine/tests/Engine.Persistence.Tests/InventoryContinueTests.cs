using Engine.Gameplay.Examples;
using Engine.Gameplay.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

public class InventoryContinueTests
{
    [Test]
    public async Task Inventory_carries_on_after_a_load()
    {
        using var folder = new Folder();
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var bag = world.Item("backpack", person);
        var cupboard = world.Item("cupboard");
        world.Fill(person, "nail", 40);
        world.Fill(bag, "nail", 7);
        var pile = world.Pile("nail", 3, person);
        var ids = new[] { person, bag, cupboard, pile };
        var loaded = Saves.Loaded(world.SaveOnce(folder), () => new GoodsWorld());

        // The same entities, found by what they are.
        var nail = loaded.Id("nail");
        var found = loaded.Clock.Setup(context =>
        {
            var weights = new List<EntityId>();
            foreach (var id in context.Read(loaded.Mass.Weights))
            {
                weights.Add(id);
            }

            return weights;
        });
        var before = world.Clock.Setup(context =>
        {
            var weights = new List<EntityId>();
            foreach (var id in context.Read(world.Mass.Weights))
            {
                weights.Add(id);
            }

            return weights;
        });
        var now = ids.Select(id => found[before.IndexOf(id)]).ToArray();

        await Assert.That((loaded.Stock(now[0], "nail"), loaded.Stock(now[1], "nail"), loaded.Carried(now[0])))
            .IsEqualTo((world.Stock(person, "nail"), world.Stock(bag, "nail"), world.Carried(person)));
        await Assert.That(loaded.Holder(now[1])).IsEqualTo(now[0]);
        await Assert.That(loaded.Holder(now[3])).IsEqualTo(now[0]);
        await Assert.That(loaded.Recount(now)).IsEmpty();

        // The same commands give the same results on both.
        foreach (var (game, e) in new[] { (world, ids), (loaded, now) })
        {
            game.Run(game.Goods.Transfer, new(e[0], e[1], game.Id("nail"), 10, e[0]));
            game.Run(game.Items.Move, new(e[1], e[0], e[2], 0, e[0]));
        }

        await Assert.That(loaded.Recount(now)).IsEmpty();
        await Assert.That((loaded.Stock(now[1], "nail"), loaded.Holder(now[1]) == now[2], loaded.Carried(now[0])))
            .IsEqualTo((world.Stock(bag, "nail"), world.Holder(bag) == cupboard, world.Carried(person)));
        await Assert.That(Dumps.Differences(WorldDump.Of(world.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
        await Assert.That(nail.IsNone).IsFalse();
    }
}
