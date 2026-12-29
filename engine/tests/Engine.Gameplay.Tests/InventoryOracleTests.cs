using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>
/// A long random mix of every mutation, also refused and late failed ones, checked against a plain traversal
/// that does not use the incremental totals.
/// </summary>
public sealed class InventoryOracleTests
{
    [Test]
    [Arguments(1)]
    [Arguments(7)]
    public async Task TotalsAndQuantitiesAgreeWithARecount(int seed)
    {
        var world = new GoodsWorld();
        var random = new Random(seed);
        var names = new[] { "nail", "screw", "ration" };
        var holders = new List<EntityId>
        {
            world.SpawnPerson(0, 0, 6_000), world.SpawnPerson(0, 0, 4_000), world.Item("cupboard"), world.Item("cupboard"),
        };
        for (var i = 0; i < 3; i++)
        {
            holders.Add(world.Item("backpack", holders[i]));
            holders.Add(world.Item("pouch", holders[^1]));
        }

        var items = holders.Skip(4).ToList();
        foreach (var name in names)
        {
            world.Fill(holders[2], name, 30);
            items.Add(world.Pile(name, 10, holders[3]));
        }

        long Total(string name) => world.Probe(c =>
        {
            var id = world.Id(name);
            long total = 0;
            foreach (var entry in c.Read(world.Goods.Stock))
            {
                total += entry.Target == id ? entry.Value : 0;
            }

            foreach (var stack in c.Read(world.Goods.Stacks))
            {
                var value = c.Read(world.Goods.Stacks).Get(stack);
                total += value.Definition == id ? value.Quantity : 0;
            }

            return total;
        });
        var expected = names.ToDictionary(n => n, Total);
        var accepted = new int[7];
        var refused = 0;

        for (var step = 0; step < 3_000; step++)
        {
            EntityId Any(List<EntityId> from) => from[random.Next(from.Count)];
            var holder = Any(holders);
            var target = Any(holders);
            var item = Any(items);
            var name = names[random.Next(names.Length)];
            var kind = random.Next(7);
            var checkedIds = new[] { holder, target, item };
            var before = step % 50 == 0 ? world.Snapshot([.. holders, .. items]) : null;
            var result = kind switch
            {
                0 => world.Run(world.Items.Move, new(item, world.Alive(item) ? world.Holder(item) : default, target)),
                1 => world.Run(world.Goods.Transfer, new(holder, target, world.Id(name), random.Next(8))),
                2 => Made(world.Clock.Execute(world.Goods.Split, new(item, random.Next(1, 6), target)), items),
                3 => world.Run(world.Goods.Merge, new(item, Any(items))),
                4 => world.Run(world.Goods.Aggregate, new(item, target)),
                5 => Made(world.Clock.Execute(world.Goods.Materialize, new(holder, world.Id(name), random.Next(1, 6), target)), items),
                _ => world.Run(world.Items.Move, new(item, world.Alive(item) ? world.Holder(item) : default, holder, GoodsRole.Back)),
            };

            if (result.Succeeded())
            {
                accepted[kind]++;
            }
            else
            {
                refused++;
                if (before is not null)
                {
                    await Assert.That(world.Snapshot([.. holders, .. items])).IsEqualTo(before);
                }
            }

            items.RemoveAll(id => !world.Alive(id) && items.Count > 6);
            if (step % 100 == 99)
            {
                await Assert.That(world.Recount([.. holders, .. items])).IsEmpty();
                await Assert.That(names.All(n => Total(n) == expected[n])).IsTrue();
            }
        }

        // The mix really exercised every kind of change, and refusals.
        await Assert.That(accepted.All(count => count > 10)).IsTrue().Because(string.Join(",", accepted));
        await Assert.That(refused).IsGreaterThan(100);
    }

    private static CommitResult Made(Created created, List<EntityId> items)
    {
        if (!created.Id.IsNone && !items.Contains(created.Id))
        {
            items.Add(created.Id);
        }

        return created.Result;
    }
}
