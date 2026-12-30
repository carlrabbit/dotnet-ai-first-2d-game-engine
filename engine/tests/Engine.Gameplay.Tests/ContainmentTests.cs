using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>One location per item, cycles, roles, explicit destruction and the optional policies.</summary>
public sealed class ContainmentTests
{
    private static string? Move(GoodsWorld world, EntityId item, EntityId to, int role = 0, EntityId actor = default) =>
        world.Run(world.Items.Move, new(item, world.Holder(item), to, role, actor)).Reason;

    [Test]
    public async Task ContainmentIsSingleAndAcyclicAlsoWithStagedMoves()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(300, 400);
        var bag = world.Item("backpack", person);
        var pouch = world.Item("pouch", bag);
        var other = world.Item("pouch");

        var cycles = (Move(world, bag, bag), Move(world, bag, pouch));
        var stale = world.Run(world.Items.Move, new(pouch, person, other)).Reason;
        var same = world.Run(world.Items.Move, new(pouch, bag, bag)).Status;
        var spare = world.Item("pouch");
        var staged = Operation.Define<int, CommitResult>("test.staged-cycle", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                world.Items.Move.Invoke(scope, new(spare, default, other));
                var back = world.Items.Move.Invoke(scope, new(other, default, spare));
                return back.Succeeded() ? Decision.Commit : Decision.Reject(back.Reason!);
            }));
        var composed = world.Clock.Execute(staged, 0).Reason;
        var position = world.Probe(c => world.Items.TryGetPosition(c, world.Bodies, pouch, out var at) ? at : default);

        await Assert.That(cycles).IsEqualTo((InventoryRejection.Cycle, InventoryRejection.Cycle));
        await Assert.That((stale, same, composed)).IsEqualTo((InventoryRejection.StaleSource, CommitStatus.NoChange, InventoryRejection.Cycle));
        await Assert.That((world.Holder(spare).IsNone, position)).IsEqualTo((true, new WorldPosition(300, 0, 400)));
        await Assert.That(world.Probe(c => (world.Items.IsWithin(c, pouch, person), world.Items.Contents(c, person).Count))).IsEqualTo((true, 1));
    }

    [Test]
    public async Task RolesAreOccupiedOnceAndMustFit()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var bag = world.Item("backpack");
        var second = world.Item("backpack");
        var torch = world.Item("torch");

        var worn = Move(world, bag, person, GoodsRole.Back);
        var occupied = Move(world, second, person, GoodsRole.Back);
        var unfit = (Move(world, torch, person, GoodsRole.Back), Move(world, torch, person, 33), Move(world, bag, second, GoodsRole.Back));
        var stowed = Move(world, bag, person);
        var free = Move(world, second, person, GoodsRole.Back);
        var held = world.Probe(c => (
            world.Items.TryGetAttached(c, person, GoodsRole.Back, out var item) ? item : default,
            world.Items.Contents(c, person).Count,
            c.Read(world.Items.Attachments).To(person).Count));

        await Assert.That((worn, occupied, stowed, free)).IsEqualTo(((string?)null, InventoryRejection.Occupied, (string?)null, (string?)null));
        await Assert.That(unfit).IsEqualTo((InventoryRejection.NoRole, InventoryRejection.NoRole, InventoryRejection.NoRole));
        await Assert.That(held).IsEqualTo((second, 2, 1));
    }

    [Test]
    public async Task MovingABagWritesNoDescendant()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        var bag = world.Item("backpack", shelf);
        var pouch = world.Item("pouch", bag);
        var things = Enumerable.Range(0, 50).Select(_ => world.Pile("nail", 1, pouch)).ToArray();
        using var writes = world.Clock.World.Subscribe(new MutationFilter());

        var moved = world.Run(world.Items.Move, new(bag, shelf, person, 0, person));
        var records = writes.Drain();

        await Assert.That(moved.IsCommitted).IsTrue();
        await Assert.That(records.Any(r => things.Contains(r.Subject) || r.Subject == pouch)).IsFalse();
        // The bag's location and the two holders' totals.
        await Assert.That(records.Length).IsLessThanOrEqualTo(8);
        await Assert.That((world.Carried(person), world.Carried(shelf))).IsEqualTo((900L + 100 + 250, 0L));
    }

    [Test]
    public async Task NetMassIsJudgedPerHolder()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0, carryLimit: 3_000);
        var bag = world.Item("backpack", person);
        var left = world.Item("pouch", bag);
        var right = world.Item("pouch", bag);
        var pile = world.Pile("nail", 200, left);
        var ids = new[] { person, bag, left, right };
        // The person is at 900 + 100 + 100 + 1000 = 2100 grams; fill up to the limit.
        world.Fill(person, "nail", 180);
        var limits = (world.Carried(person), world.Run(world.Goods.Produce, new(right, world.Id("nail"), 1, person)).Reason);

        var across = world.Run(world.Items.Move, new(pile, left, right, 0, person));
        var after = (world.Carried(left), world.Carried(right), world.Carried(bag), world.Carried(person));
        // The pouch limit of 2500 g refuses although every holder above it has room.
        world.Probe(c => c.Write(world.Mass.Weights).Set(person, c.Read(world.Mass.Weights).Get(person) with { Limit = 100_000 }));
        var local = world.Run(world.Goods.Produce, new(right, world.Id("nail"), 301, person)).Reason;
        var exact = world.Run(world.Goods.Produce, new(right, world.Id("nail"), 300, person)).IsCommitted;

        await Assert.That(limits).IsEqualTo((3_000L, MassRejection.Capacity));
        await Assert.That((across.IsCommitted, after)).IsEqualTo((true, (0L, 1_000L, 1_200L, 3_000L)));
        await Assert.That((local, exact)).IsEqualTo((MassRejection.Capacity, true));
        await Assert.That(world.Recount(ids)).IsEmpty();
    }

    [Test]
    public async Task RemovalStaysPossibleOverTheLimitAndOverflowIsRefused()
    {
        var world = new GoodsWorld();
        var shelf = world.Item("cupboard");
        var other = world.Item("cupboard");
        world.Fill(shelf, "nail", 10);
        world.Probe(c => c.Write(world.Mass.Weights).Set(shelf, c.Read(world.Mass.Weights).Get(shelf) with { Limit = 10 }));

        var out_ = world.Run(world.Goods.Transfer, new(shelf, other, world.Id("nail"), 1));
        var in_ = world.Run(world.Goods.Transfer, new(other, shelf, world.Id("nail"), 1)).Reason;
        var huge = world.Run(world.Goods.Produce, new(other, world.Id("nail"), long.MaxValue / 4)).Reason;

        await Assert.That((out_.IsCommitted, in_, huge)).IsEqualTo((true, MassRejection.Capacity, MassRejection.Overflow));
    }

    [Test]
    public async Task AccessIsRefusedDespiteRoom()
    {
        var world = new GoodsWorld();
        var owner = world.SpawnPerson(0, 0);
        var thief = world.SpawnPerson(0, 0);
        var chest = world.Item("cupboard");
        var bag = world.Item("backpack", chest);
        world.Fill(bag, "nail", 5);
        world.Probe(c => c.Write(world.Owners.Owners).Add(chest, new Owned(owner)));
        var nail = world.Id("nail");

        // The restriction of an outer holder covers everything inside it.
        var denied = new[]
        {
            world.Run(world.Goods.Transfer, new(bag, thief, nail, 1, thief)).Reason,
            world.Run(world.Goods.Transfer, new(bag, thief, nail, 1)).Reason,
            world.Run(world.Items.Move, new(bag, chest, thief, 0, thief)).Reason,
            world.Run(world.Items.Destroy, new(bag, ContentsDisposition.DestroyContents, Actor: thief)).Reason,
        };
        var allowed = world.Run(world.Goods.Transfer, new(bag, owner, nail, 1, owner));

        await Assert.That(denied.All(r => r == InventoryRejection.Denied)).IsTrue();
        await Assert.That((allowed.IsCommitted, world.Stock(bag, "nail"))).IsEqualTo((true, 4L));
    }

    [Test]
    public async Task DestructionDisposesOfContentsExplicitly()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        var bag = world.Item("backpack");
        await Assert.That(Move(world, bag, person, GoodsRole.Back)).IsNull();
        var pouch = world.Item("pouch", bag);
        var pile = world.Pile("nail", 4, pouch);
        world.Fill(bag, "screw", 3);
        world.Fill(pouch, "nail", 2);

        var refused = world.Run(world.Items.Destroy, new(bag, ContentsDisposition.Refuse, Actor: person)).Reason;
        var inside = world.Run(world.Items.Destroy, new(bag, ContentsDisposition.Transfer, pouch, person)).Reason;
        var moved = world.Run(world.Items.Destroy, new(bag, ContentsDisposition.Transfer, shelf, person));
        var transferred = (world.Alive(bag), world.Holder(pouch), world.Stock(shelf, "screw"), world.Carried(person), world.Carried(shelf));
        var destroyed = world.Run(world.Items.Destroy, new(pouch, ContentsDisposition.DestroyContents));

        await Assert.That((refused, inside)).IsEqualTo((InventoryRejection.NotEmpty, InventoryRejection.Cycle));
        await Assert.That((moved.IsCommitted, transferred)).IsEqualTo((true, (false, shelf, 3L, 0L, 100L + 20 + 10 + 24)));
        await Assert.That((destroyed.IsCommitted, world.Alive(pouch), world.Alive(pile), world.Carried(shelf))).IsEqualTo((true, false, false, 24L));
        await Assert.That(world.Probe(c => c.Read(world.Goods.Stock).Count)).IsEqualTo(1);
    }

    [Test]
    public async Task ALateFailureRestoresADestroyedTree()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var bag = world.Item("backpack");
        Move(world, bag, person, GoodsRole.Back);
        var torch = world.Item("torch", bag);
        var pile = world.Pile("nail", 4, bag);
        world.Fill(bag, "screw", 3);
        var shelf = world.OnGround("cupboard", 100, 0);
        world.Fill(shelf, "nail", 1);
        var ids = new[] { person, bag, torch, pile, shelf };
        var before = world.Snapshot(ids);

        var refused = Operation.Define<int, CommitResult>("test.destroy-late", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                world.Items.Destroy.Invoke(scope, new(bag, ContentsDisposition.DestroyContents));
                world.Items.Destroy.Invoke(scope, new(shelf, ContentsDisposition.DestroyContents));
                return Decision.Reject("test.late");
            }));
        var outcome = world.Clock.Execute(refused, 0).Reason;
        var found = world.Probe(c =>
        {
            var results = new SpatialResults(4);
            c.Spatial(world.Bodies).QueryRadius(new WorldPosition(100, 0, 0), 10, results);
            return results.Count;
        });

        await Assert.That(outcome).IsEqualTo("test.late");
        await Assert.That(world.Snapshot(ids)).IsEqualTo(before);
        await Assert.That(found).IsGreaterThan(0);
    }

    [Test]
    public async Task ADeepChainIsDestroyedWithoutRecursion()
    {
        var world = new GoodsWorld();
        var top = world.Item("cupboard");
        const int Depth = 4_000;
        var chain = world.Probe(c =>
        {
            var ids = new List<EntityId> { top };
            for (var i = 0; i < Depth; i++)
            {
                var id = c.CreateEntity();
                world.Items.Initialize(c, id, new Item(GoodsCategory.Gear), new Container(GoodsCategory.All));
                if (!world.Items.Move.Invoke(c, new(id, default, ids[^1])).Succeeded())
                {
                    throw new InvalidOperationException("The chain was refused.");
                }

                ids.Add(id);
            }

            return ids;
        });

        var destroyed = world.Run(world.Items.Destroy, new(top, ContentsDisposition.DestroyContents));

        await Assert.That(destroyed.IsCommitted).IsTrue();
        await Assert.That(chain.Any(world.Alive)).IsFalse();
        await Assert.That(world.Probe(c => c.Read(world.Items.Locations).Count)).IsEqualTo(0);
    }
}
