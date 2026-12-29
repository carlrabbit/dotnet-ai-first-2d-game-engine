using Engine.Gameplay;
using Engine.Gameplay.Examples;
using Engine.Gameplay.Items;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The representative inventory workload over the composed goods world, shared by the BenchmarkDotNet cases,
/// the direct characterization and the allocation test. Two people trade stock and a bag that sits
/// <c>depth</c> holders deep and holds <c>descendants</c> things; <c>definitions</c> filler definitions sit in
/// the catalog and <c>entries</c> unrelated stock entries are populated at other holders. Every measured
/// operation returns the world to its starting amounts, so the live population is bounded.
/// </summary>
public sealed class InventoryWorkload
{
    /// <summary>Entries the unrelated holders have each, at most.</summary>
    private const int PerHolder = 16;

    /// <summary>Semantic operations of one <see cref="Step"/> and one <see cref="Convert"/>.</summary>
    public const int StepOperations = 9;

    public const int ConvertOperations = 4;

    private readonly Operation<int, long> _lookup;
    private readonly DefinitionId<GoodsDefinition> _nail;
    private readonly DefinitionId<GoodsDefinition> _screw;
    private readonly EntityId _first;
    private readonly EntityId _second;
    private readonly EntityId _limited;
    private readonly EntityId _firstBottom;
    private readonly EntityId _secondBottom;
    private readonly EntityId _pile;

    public InventoryWorkload(int definitions = 100, int entries = 1_000, int depth = 1, int descendants = 0)
    {
        IEnumerable<GoodsDefinition> Fillers()
        {
            yield return new("sack", GoodsCategory.Gear, 1) { Container = new(GoodsCategory.All) };
            for (var i = 0; i < definitions; i++)
            {
                yield return new($"filler-{i}", GoodsCategory.Material, 1) { Stockable = true };
            }
        }

        World = new GoodsWorld([.. GoodsModules.Standard, Fillers]);
        _nail = World.Id("nail");
        _screw = World.Id("screw");
        var sack = World.Id("sack");

        _first = World.SpawnPerson(0, 0, long.MaxValue);
        _second = World.SpawnPerson(0, 0, long.MaxValue);
        _limited = World.SpawnPerson(0, 0, 0);
        Produce(_first, _nail, 1_000);
        Produce(_first, _screw, 1_000);
        Produce(_second, _nail, 1_000);

        var holder = default(EntityId);
        var fillers = new DefinitionId<GoodsDefinition>[Math.Min(PerHolder, definitions)];
        for (var i = 0; i < fillers.Length; i++)
        {
            fillers[i] = World.Id($"filler-{i}");
        }

        for (var i = 0; i < entries; i++)
        {
            if (i % fillers.Length == 0)
            {
                holder = World.Make(new SpawnGoods(sack));
            }

            Produce(holder, fillers[i % fillers.Length], 1);
        }

        _firstBottom = Chain(_first, sack, depth);
        _secondBottom = Chain(_second, sack, depth);
        Bag = World.Make(new SpawnGoods(sack, Into: _firstBottom));
        for (var i = 0; i < descendants; i++)
        {
            World.Make(new SpawnGoods(sack, Into: Bag));
        }

        _pile = World.Make(new SpawnGoods(_nail, 100, _first));

        var holders = new[] { _first, _second };
        _lookup = Operation.Define<int, long>("bench.inventory.lookup", AccessSet.Of(Access.Read(World.Goods.Stock)), (context, seed) =>
            World.Goods.Amount(context, holders[seed & 1], _nail));
    }

    public GoodsWorld World { get; }

    /// <summary>The bag that moves.</summary>
    public EntityId Bag { get; }

    public SimulationWorld Simulation => World.Clock.World;

    /// <summary>One amount of one definition at one holder.</summary>
    public long Lookup(int seed) => Verified(World.Clock.Execute(_lookup, seed), 1_000);

    /// <summary>One unit there and back between entries that stay.</summary>
    public void Transfer()
    {
        Move(_first, _second, _nail, 1);
        Move(_second, _first, _nail, 1);
    }

    /// <summary>A whole entry there and back: one removed and one added each way.</summary>
    public void Churn()
    {
        Move(_first, _second, _screw, 1_000);
        Move(_second, _first, _screw, 1_000);
    }

    /// <summary>The bag to the bottom of the other chain and back; net mass changes on both chains.</summary>
    public void Carry()
    {
        Require(World.Clock.Execute(World.Items.Move, new MoveItem(Bag, _firstBottom, _secondBottom)));
        Require(World.Clock.Execute(World.Items.Move, new MoveItem(Bag, _secondBottom, _firstBottom)));
    }

    /// <summary>A transfer a carry limit refuses.</summary>
    public void Refuse()
    {
        var result = World.Clock.Execute(World.Goods.Transfer, new(_first, _limited, _nail, 1));
        Verify(result.Reason == MassRejection.Capacity, "the limit refused");
    }

    public void Feasible() => Verify(
        World.Clock.Execute(World.Goods.CanTransfer, new(_first, _second, _nail, 1)) is null, "the transfer is possible");

    /// <summary>All unobserved operations on existing entities.</summary>
    public void Step(int step)
    {
        Lookup(step);
        Feasible();
        Transfer();
        Churn();
        Carry();
        Refuse();
    }

    /// <summary>Split and merge a collection, then stock into a collection and back. Creates and destroys.</summary>
    public void Convert()
    {
        var split = World.Clock.Execute(World.Goods.Split, new SplitStack(_pile, 10, _second));
        Require(split.Result);
        Require(World.Clock.Execute(World.Goods.Merge, new MergeStacks(_pile, split.Id)));

        var made = World.Clock.Execute(World.Goods.Materialize, new(_first, _nail, 5, _first));
        Require(made.Result);
        Require(World.Clock.Execute(World.Goods.Aggregate, new AggregateStack(made.Id, _first)));
    }

    public InventoryStorage Storage() => World.Clock.Setup(context => new InventoryStorage(
        context.EntityKeyBound,
        context.Read(World.Goods.Stock).Storage,
        context.Read(World.Items.Locations).Storage,
        context.Read(World.Items.Attachments).Storage));

    /// <summary>The traded amounts and the carried totals are what they started as.</summary>
    public (long First, long Second) Carried() => World.Clock.Setup(context =>
    {
        var weights = context.Read(World.Mass.Weights);
        return (weights.Get(_first).Carried, weights.Get(_second).Carried);
    });

    private EntityId Chain(EntityId top, DefinitionId<GoodsDefinition> sack, int depth)
    {
        for (var i = 1; i < depth; i++)
        {
            top = World.Make(new SpawnGoods(sack, Into: top));
        }

        return top;
    }

    private void Produce(EntityId holder, DefinitionId<GoodsDefinition> definition, long amount) => World.Clock.Setup(context =>
    {
        Verify(World.Goods.Produce.Invoke(context, new(holder, definition, amount)).Succeeded(), "the stock was produced");
        return 0;
    });

    private void Move(EntityId from, EntityId to, DefinitionId<GoodsDefinition> definition, long amount) =>
        Require(World.Clock.Execute(World.Goods.Transfer, new(from, to, definition, amount)));

    private static void Verify(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException("The inventory workload did not behave as described: " + what);
        }
    }

    private static long Verified(long value, long expected)
    {
        Verify(value == expected, "the amount is as described");
        return value;
    }

    private static void Require(CommitResult result) => Verify(result.IsCommitted, "the command committed: " + result.Reason);
}

/// <summary>Entity slots and the live and reserved sizes of the relationship stores.</summary>
public readonly record struct InventoryStorage(
    int EntityKeys, RelationshipStorage Stock, RelationshipStorage Locations, RelationshipStorage Attachments);
