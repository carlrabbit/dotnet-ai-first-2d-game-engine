using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>What a conversion may not do: duplicate state, bypass access, or take what lies in the world.</summary>
public sealed class ConversionGuardTests
{
    /// <summary>An amount held by the collection as a whole, such as grams of pigment in a batch.</summary>
    private readonly record struct Load(long Total);

    private class Unpartitioned : ItemRules<GoodsDefinition, Load>
    {
        public override Item Traits(GoodsDefinition definition) => new(definition.Categories);
    }

    private class Partitioned : Unpartitioned
    {
        public override bool TrySplit(
            GoodsDefinition definition, in Load source, long separated, long total, out Load remaining, out Load part)
        {
            part = new((long)((Int128)source.Total * separated / total));
            remaining = new(source.Total - part.Total);
            return true;
        }

        public override bool TryConsume(GoodsDefinition definition, in Load source, long consumed, long total, out Load remaining) =>
            TrySplit(definition, source, consumed, total, out remaining, out _);
    }

    private sealed class Conserving : Partitioned
    {
        public override bool TryMerge(
            GoodsDefinition definition, in Load survivor, long survivorQuantity, in Load other, long otherQuantity, out Load merged)
        {
            merged = new(checked(survivor.Total + other.Total));
            return true;
        }
    }

    private sealed class Stateless : ItemRules<GoodsDefinition, NoState>
    {
        public override Item Traits(GoodsDefinition definition) => new(definition.Categories);
    }

    private sealed class Batches
    {
        public Batches(ItemRules<GoodsDefinition, Load> rules)
        {
            var catalog = new DefinitionCatalog<GoodsDefinition>([new("batch", GoodsCategory.Material, 1)]);
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            var inventory = _inventory = new Inventory(world);
            Kind = new ItemKind<GoodsDefinition, Load>(inventory, "batch", catalog, rules);
            (Shelf, Pile) = Clock.Setup(context =>
            {
                var shelf = context.CreateEntity();
                inventory.Initialize(context, shelf, container: new Container(GoodsCategory.All));
                var pile = context.CreateEntity();
                _ = Kind.InitializeStack(context, pile, catalog.IdOf("batch"), 10, new Load(1_000));
                _ = inventory.Move.Invoke(context, new(pile, default, shelf));
                return (shelf, pile);
            });
        }

        private readonly Inventory _inventory;

        public SimulationCoordinator Clock { get; }

        public ItemKind<GoodsDefinition, Load> Kind { get; }

        public EntityId Shelf { get; }

        public EntityId Pile { get; }

        /// <summary>Another collection on the shelf, and everything observable of it and the first.</summary>
        public EntityId Add(long quantity, long load) => Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            _ = Kind.InitializeStack(context, id, Kind.Catalog.IdOf("batch"), quantity, new Load(load));
            _ = _inventory.Move.Invoke(context, new(id, default, Shelf));
            return id;
        });

        public (bool Alive, long Quantity, long Load, EntityId Holder) Observe(EntityId id) => Clock.Setup(context =>
        {
            if (!context.IsAlive(id))
            {
                return default;
            }

            var stack = context.Read(Kind.Stacks).Get(id);
            return (true, stack.Quantity, stack.State.Total, _inventory.ParentOf(context, id));
        });

        public (long Quantity, long Load) Of(EntityId id) => Clock.Setup(context =>
        {
            var stack = context.Read(Kind.Stacks).Get(id);
            return (stack.Quantity, stack.State.Total);
        });
    }

    [Test]
    public async Task AStatefulCollectionWithoutAPartitionRefusesToBeDivided()
    {
        var batches = new Batches(new Unpartitioned());

        var split = batches.Clock.Execute(batches.Kind.Split, new(batches.Pile, 3, batches.Shelf));
        var consumed = batches.Clock.Execute(batches.Kind.ConsumeFromStack, new(batches.Pile, 3)).Reason;
        var after = batches.Of(batches.Pile);
        var whole = batches.Clock.Execute(batches.Kind.Split, new(batches.Pile, 10, batches.Shelf));
        var all = batches.Clock.Execute(batches.Kind.ConsumeFromStack, new(batches.Pile, 10));

        await Assert.That((split.Result.Reason, split.Id.IsNone, consumed))
            .IsEqualTo((InventoryRejection.UnmatchedState, true, InventoryRejection.UnmatchedState));
        await Assert.That(after).IsEqualTo((10L, 1_000L));
        await Assert.That((whole.Id == batches.Pile, all.IsCommitted)).IsEqualTo((true, true));
    }

    [Test]
    public async Task AnAuthoredPartitionConservesExtensiveState()
    {
        var batches = new Batches(new Partitioned());

        var part = batches.Clock.Execute(batches.Kind.Split, new(batches.Pile, 3, batches.Shelf));
        var parts = (batches.Of(batches.Pile), batches.Of(part.Id));
        var consumed = batches.Clock.Execute(batches.Kind.ConsumeFromStack, new(batches.Pile, 2));

        await Assert.That((part.Result.IsCommitted, consumed.IsCommitted)).IsEqualTo((true, true));
        await Assert.That(parts).IsEqualTo(((7L, 700L), (3L, 300L)));
        await Assert.That(batches.Of(batches.Pile)).IsEqualTo((5L, 500L));
    }

    [Test]
    public async Task EqualStatesDoNotMergeWithoutAnAuthoredPolicy()
    {
        var batches = new Batches(new Unpartitioned());
        var first = batches.Add(4, 100);
        var second = batches.Add(6, 100);
        var before = (batches.Observe(first), batches.Observe(second));

        var refused = batches.Clock.Execute(batches.Kind.Merge, new(first, second)).Reason;
        var self = batches.Clock.Execute(batches.Kind.Merge, new(first, first));

        await Assert.That((refused, self.Status)).IsEqualTo((InventoryRejection.UnmatchedState, CommitStatus.NoChange));
        await Assert.That((batches.Observe(first), batches.Observe(second))).IsEqualTo(before);
        await Assert.That(before).IsEqualTo(((true, 4L, 100L, batches.Shelf), (true, 6L, 100L, batches.Shelf)));
    }

    [Test]
    public async Task AnAuthoredConservativeMergeAddsBothAmounts()
    {
        var batches = new Batches(new Conserving());
        var survivor = batches.Add(4, 100);
        var other = batches.Add(6, 100);

        var merged = batches.Clock.Execute(batches.Kind.Merge, new(survivor, other));

        await Assert.That(merged.IsCommitted).IsTrue();
        await Assert.That(batches.Observe(survivor)).IsEqualTo((true, 10L, 200L, batches.Shelf));
        await Assert.That(batches.Observe(other).Alive).IsFalse();
    }

    [Test]
    public async Task AKindWithoutStateMergesByDefault()
    {
        var catalog = new DefinitionCatalog<GoodsDefinition>([new("batch", GoodsCategory.Material, 1)]);
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var kind = new ItemKind<GoodsDefinition, NoState>(new Inventory(world), "batch", catalog, new Stateless());
        var (survivor, other) = clock.Setup(context =>
        {
            var (first, second) = (context.CreateEntity(), context.CreateEntity());
            _ = kind.InitializeStack(context, first, catalog.IdOf("batch"), 4, default);
            _ = kind.InitializeStack(context, second, catalog.IdOf("batch"), 6, default);
            return (first, second);
        });

        var merged = clock.Execute(kind.Merge, new(survivor, other));
        var after = clock.Setup(context => (context.Read(kind.Stacks).Get(survivor).Quantity, context.IsAlive(other)));

        await Assert.That(merged.IsCommitted).IsTrue();
        await Assert.That(after).IsEqualTo((10L, false));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConversionsAuthorizeTheCollectionsAndTheirHolders(bool protectHolder)
    {
        var world = new GoodsWorld();
        var (owner, other) = (world.SpawnPerson(0, 0), world.SpawnPerson(0, 0));
        var shelf = world.Item("cupboard");
        var guarded = world.Item("cupboard");
        var box = world.Item("cupboard", guarded);
        var pile = world.Pile("nail", 10, protectHolder ? box : shelf);
        var open = world.Pile("nail", 5, shelf);
        world.Probe(c => c.Write(world.Owners.Owners).Add(protectHolder ? guarded : pile, new Owned(owner)));
        var before = world.Snapshot(shelf, guarded, box, pile, open);

        string?[] Attempt(EntityId actor) =>
        [
            world.Clock.Execute(world.Goods.Split, new(pile, 2, shelf, actor)).Result.Reason,
            world.Clock.Execute(world.Goods.Split, new(pile, 10, shelf, actor)).Result.Reason,
            world.Run(world.Goods.Merge, new(pile, open, actor)).Reason,
            world.Run(world.Goods.Merge, new(open, pile, actor)).Reason,
            world.Run(world.Goods.Merge, new(pile, pile, actor)).Reason,
            world.Run(world.Goods.Aggregate, new(pile, shelf, actor)).Reason,
            world.Run(world.Goods.ConsumeFromStack, new(pile, 1, actor)).Reason,
            world.Run(world.Goods.ConsumeFromStack, new(pile, 10, actor)).Reason,
        ];

        var refused = Attempt(other);
        var unchanged = world.Snapshot(shelf, guarded, box, pile, open);
        var allowed = new[]
        {
            world.Clock.Execute(world.Goods.Split, new(pile, 2, shelf, owner)).Result.Reason,
            world.Run(world.Goods.Merge, new(open, pile, owner)).Reason,
            world.Run(world.Goods.ConsumeFromStack, new(open, 1, owner)).Reason,
            world.Run(world.Goods.Aggregate, new(open, shelf, owner)).Reason,
        };

        await Assert.That(refused.All(r => r == InventoryRejection.Denied)).IsTrue();
        await Assert.That(unchanged).IsEqualTo(before);
        await Assert.That(allowed.All(r => r is null)).IsTrue();
        await Assert.That((world.Alive(pile), world.Alive(open), world.Stock(shelf, "nail"))).IsEqualTo((false, false, 12L));
    }

    [Test]
    public async Task AFullSplitOfAProtectedCollectionByItsOwnerMovesIt()
    {
        var world = new GoodsWorld();
        var owner = world.SpawnPerson(0, 0);
        var shelf = world.Item("cupboard");
        var pile = world.Pile("nail", 10, shelf);
        world.Probe(c => c.Write(world.Owners.Owners).Add(pile, new Owned(owner)));

        var moved = world.Clock.Execute(world.Goods.Split, new(pile, 10, owner, owner));

        await Assert.That((moved.Result.IsCommitted, moved.Id == pile, world.Holder(pile))).IsEqualTo((true, true, owner));
    }

    [Test]
    public async Task ACollectionInTheWorldIsPickedUpBeforeItIsConsumed()
    {
        var world = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        var pile = world.OnGround("nail", 0, 0, 10);
        var before = world.Snapshot(person, pile);

        var partial = world.Run(world.Goods.ConsumeFromStack, new(pile, 4, person)).Reason;
        var full = world.Run(world.Goods.ConsumeFromStack, new(pile, 10, person)).Reason;
        var unchanged = world.Snapshot(person, pile);
        var taken = world.Run(world.World.PickUp, new(pile, person, Actor: person));
        var some = world.Run(world.Goods.ConsumeFromStack, new(pile, 4, person));
        var carried = world.Carried(person);
        var rest = world.Run(world.Goods.ConsumeFromStack, new(pile, 6, person));

        await Assert.That((partial, full)).IsEqualTo((InventoryRejection.Placed, InventoryRejection.Placed));
        await Assert.That(unchanged).IsEqualTo(before);
        await Assert.That((taken.IsCommitted, some.IsCommitted, rest.IsCommitted)).IsEqualTo((true, true, true));
        await Assert.That((carried, world.Carried(person), world.Alive(pile))).IsEqualTo((30L, 0L, false));
    }
}
