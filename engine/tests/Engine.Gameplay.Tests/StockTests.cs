using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>Sparse stock, collections and conversions between them.</summary>
public sealed class StockTests
{
    [Test]
    public async Task StockIsConservedCheckedAndSparse()
    {
        var world = new GoodsWorld();
        var nail = world.Id("nail");
        var a = world.Item("cupboard");
        var b = world.Item("cupboard");
        var lone = world.Item("torch");
        var foreign = new GoodsWorld().Id("nail");
        var stranger = new GoodsWorld().SpawnPerson(0, 0);
        world.Fill(a, "nail", 10);
        string? Move(EntityId from, EntityId to, DefinitionId<GoodsDefinition> what, long amount) =>
            world.Run(world.Goods.Transfer, new(from, to, what, amount)).Reason;
        var before = world.Snapshot(a, b, lone);

        var refusals = new[]
        {
            Move(a, b, default, 1), Move(a, b, foreign, 1), Move(a, b, nail, -1), Move(a, b, nail, 11),
            Move(a, stranger, nail, 1), Move(default, b, nail, 1), Move(a, default, nail, 1),
            Move(a, lone, nail, 1), Move(a, b, world.Id("torch"), 1),
        };
        var self = world.Run(world.Goods.Transfer, new(a, a, nail, 10));
        var zero = world.Run(world.Goods.Transfer, new(a, b, nail, 0));
        var feasible = world.Clock.Execute(world.Goods.CanTransfer, new(a, b, nail, 10));
        var unchanged = world.Snapshot(a, b, lone);
        var all = world.Run(world.Goods.Transfer, new(a, b, nail, 10));
        var entries = world.Probe(c => (world.Goods.StockOf(c, a).Count, world.Goods.StockOf(c, b).Count));
        var tooMany = world.Run(world.Goods.Produce, new(b, nail, long.MaxValue)).Reason;
        var consumed = world.Run(world.Goods.Consume, new(b, nail, 10));

        await Assert.That(refusals.SequenceEqual(
        [
            InventoryRejection.UnknownDefinition, InventoryRejection.UnknownDefinition, InventoryRejection.Amount,
            InventoryRejection.Insufficient, InventoryRejection.Gone, InventoryRejection.Gone, InventoryRejection.Gone,
            InventoryRejection.NoContainer, InventoryRejection.NotConvertible,
        ])).IsTrue();
        await Assert.That((self.Status, zero.Status, feasible)).IsEqualTo((CommitStatus.NoChange, CommitStatus.NoChange, (string?)null));
        await Assert.That(unchanged).IsEqualTo(before);
        await Assert.That((all.IsCommitted, entries, tooMany)).IsEqualTo((true, (0, 1), InventoryRejection.Overflow));
        await Assert.That((consumed.IsCommitted, world.Stock(b, "nail"), world.Carried(b))).IsEqualTo((true, 0L, 0L));
    }

    [Test]
    public async Task CompetingTransfersNeverOverdrawOrDuplicate()
    {
        var world = new GoodsWorld();
        var nail = world.Id("nail");
        var source = world.Item("cupboard");
        var targets = Enumerable.Range(0, 8).Select(_ => world.Item("cupboard")).ToArray();
        for (var round = 0; round < 20; round++)
        {
            world.Fill(source, "nail", 10);
            var accepted = 0;
            Parallel.For(0, 32, i =>
            {
                if (world.Run(world.Goods.Transfer, new(source, targets[i % targets.Length], nail, 3)).IsCommitted)
                {
                    Interlocked.Increment(ref accepted);
                }
            });
            await Assert.That((accepted, world.Stock(source, "nail"))).IsEqualTo((3, 1L));
            world.Run(world.Goods.Consume, new(source, nail, 1));
        }

        await Assert.That(targets.Sum(t => world.Stock(t, "nail"))).IsEqualTo(20 * 9);
    }

    [Test]
    public async Task SplitKeepsTheSourceAndAFullSplitMovesIt()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        var pile = world.Pile("ration", 10, shelf);

        var part = world.Clock.Execute(world.Goods.Split, new(pile, 4, person, person));
        var rest = world.Clock.Execute(world.Goods.Split, new(pile, 6, person, person));
        var states = (world.Collection(pile), world.Collection(part.Id));

        await Assert.That((part.Result.IsCommitted, part.Id == pile, rest.Result.IsCommitted, rest.Id == pile)).IsEqualTo((true, false, true, true));
        await Assert.That((states.Item1.Quantity, states.Item2.Quantity, states.Item1.State, states.Item2.State))
            .IsEqualTo((6L, 4L, new Condition(5), new Condition(5)));
        await Assert.That((world.Holder(pile), world.Holder(part.Id), world.Carried(person), world.Carried(shelf))).IsEqualTo((person, person, 3_000L, 0L));

        var merged = world.Run(world.Goods.Merge, new(pile, part.Id, person));
        await Assert.That((merged.IsCommitted, world.Alive(part.Id), world.Collection(pile).Quantity, world.Carried(person)))
            .IsEqualTo((true, false, 10L, 3_000L));
        var again = world.Run(world.Goods.Merge, new(pile, pile, person));
        await Assert.That(again.Status).IsEqualTo(CommitStatus.NoChange);
    }

    [Test]
    public async Task UnequalStateIsRefusedOrCombinedByAuthoredPolicy()
    {
        var world = new GoodsWorld();
        var shelf = world.Item("cupboard");
        EntityId Aged(string name, int freshness)
        {
            var id = world.Pile(name, 2, shelf);
            world.Probe(c => c.Write(world.Goods.Stacks).Set(id, c.Read(world.Goods.Stacks).Get(id) with { State = new(freshness) }));
            return id;
        }

        var (freshRation, oldRation) = (Aged("ration", 5), Aged("ration", 1));
        var (freshSeed, oldSeed) = (Aged("seed-potato", 10), Aged("seed-potato", 4));
        var before = world.Snapshot(shelf, freshRation, oldRation);

        var rations = world.Run(world.Goods.Merge, new(freshRation, oldRation, default)).Reason;
        var aggregated = world.Run(world.Goods.Aggregate, new(oldRation, shelf)).Reason;
        var mixed = world.Run(world.Goods.Merge, new(freshRation, freshSeed, default)).Reason;
        var unchanged = world.Snapshot(shelf, freshRation, oldRation);
        var seeds = world.Run(world.Goods.Merge, new(freshSeed, oldSeed, default));

        await Assert.That((rations, aggregated, mixed))
            .IsEqualTo((InventoryRejection.UnmatchedState, InventoryRejection.UnmatchedState, InventoryRejection.Incompatible));
        await Assert.That(unchanged).IsEqualTo(before);
        await Assert.That((seeds.IsCommitted, world.Collection(freshSeed).Quantity, world.Collection(freshSeed).State))
            .IsEqualTo((true, 4L, new Condition(4)));
    }

    [Test]
    public async Task MaterializingAndAggregatingConserveQuantityAndMass()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        world.Fill(shelf, "nail", 100);

        var made = world.Clock.Execute(world.Goods.Materialize, new(shelf, world.Id("nail"), 30, person, person));
        var middle = (world.Stock(shelf, "nail"), world.Collection(made.Id).Quantity, world.Carried(person), world.Carried(shelf));
        var used = world.Run(world.Goods.ConsumeFromStack, new(made.Id, 10, person));
        var tooMany = world.Run(world.Goods.ConsumeFromStack, new(made.Id, 21, person)).Reason;
        var back = world.Run(world.Goods.Aggregate, new(made.Id, shelf, person));

        await Assert.That(middle).IsEqualTo((70L, 30L, 150L, 350L));
        await Assert.That((used.IsCommitted, tooMany, back.IsCommitted)).IsEqualTo((true, InventoryRejection.Insufficient, true));
        await Assert.That((world.Alive(made.Id), world.Stock(shelf, "nail"), world.Carried(person), world.Carried(shelf))).IsEqualTo((false, 90L, 0L, 450L));
    }

    [Test]
    public async Task ALateFailureRestoresIdentitiesAndQuantities()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        world.Fill(shelf, "nail", 8);
        var pile = world.Pile("nail", 5, shelf);
        var other = world.Pile("nail", 2, shelf);
        var before = world.Snapshot(person, shelf, pile, other);
        var made = new List<EntityId>();

        // Every conversion succeeds, staged, and then the composed scope refuses.
        var refused = Operation.Define<int, CommitResult>("test.late", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                made.Add(world.Goods.Split.Invoke(scope, new(pile, 2, person, person)).Id);
                made.Add(world.Goods.Materialize.Invoke(scope, new(shelf, world.Id("nail"), 8, person, person)).Id);
                world.Goods.Merge.Invoke(scope, new(pile, other, person));
                world.Goods.Aggregate.Invoke(scope, new(pile, person, person));
                return Decision.Reject("test.late");
            }));
        var outcome = world.Clock.Execute(refused, 0);
        var after = world.Snapshot(person, shelf, pile, other);

        await Assert.That(outcome.Reason).IsEqualTo("test.late");
        await Assert.That(after.Split('\n').Skip(1).SequenceEqual(before.Split('\n').Skip(1))).IsTrue();
        await Assert.That(made.All(id => !id.IsNone && !world.Alive(id))).IsTrue();
    }

    [Test]
    public async Task WhatACollectionStateCannotDescribeIsNeverDropped()
    {
        var world = new GoodsWorld();
        var shelf = world.Item("cupboard");
        var pile = world.Pile("nail", 5, shelf);
        world.Probe(c => c.Write(world.Light.Battery).Add(pile, new Reservoir(world.Resources.IdOf("charge"), 1, 1)));

        var split = world.Clock.Execute(world.Goods.Split, new(pile, 2, shelf)).Result.Reason;
        var aggregate = world.Run(world.Goods.Aggregate, new(pile, shelf)).Reason;
        var holding = world.Pile("nail", 5, shelf);
        world.Probe(c => c.Write(world.Items.Containers).Add(holding, new Container(GoodsCategory.All)));
        world.Fill(holding, "nail", 1);
        var full = world.Run(world.Goods.Aggregate, new(holding, shelf)).Reason;

        await Assert.That((split, aggregate, full))
            .IsEqualTo((InventoryRejection.UnmatchedState, InventoryRejection.UnmatchedState, InventoryRejection.NotEmpty));
    }
}
