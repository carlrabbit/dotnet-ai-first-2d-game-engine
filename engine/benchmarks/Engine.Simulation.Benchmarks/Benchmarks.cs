using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>Periodic update of every entity through immediate writes, by observation policy. Op = one tick.</summary>
[MemoryDiagnoser]
public class MetabolismBenchmarks
{
    private SimulationWorld _world = null!;
    private ComponentStore<Metabolism> _store = null!;
    private EntityId[] _ids = null!;
    private Operation<int, int> _tick = null!;
    private MutationSubscription? _evidence;
    private int _ticks;

    [Params(1_000, 10_000, 100_000)]
    public int Entities { get; set; }

    [Params("None", "OneSubject", "EveryEnergyChange")]
    public string Observed { get; set; } = "None";

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        (_store, _ids) = Workload.Populate(_world, Entities);
        _tick = Workload.Metabolize(_store, KeyRange.All);
        _evidence = Workload.Observe(_world, _store, _ids, Enum.Parse<Observation>(Observed));
    }

    [Benchmark]
    public int Tick()
    {
        var changed = _world.Execute(_tick, 0);
        _ticks++;

        // Retention policy: the consumer drains nothing and discards after every tick, reusing buffers.
        _evidence?.Clear();
        return changed;
    }

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(Workload.TicksOf(_world, _store, _ids[^1]) == _ticks, "every tick reached the last entity");
}

/// <summary>Read-only evaluation: the full population, and the 1-in-16 sparse join.</summary>
[MemoryDiagnoser]
public class QueryBenchmarks
{
    private SimulationWorld _world = null!;
    private Operation<Unit, long> _scan = null!;
    private Operation<Unit, long> _sparse = null!;

    [Params(1_000, 10_000, 100_000)]
    public int Entities { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        var (store, ids) = Workload.Populate(_world, Entities);
        var wounds = _world.RegisterComponent<Wound>("wound");
        _world.Setup(context =>
        {
            for (var i = 0; i < ids.Length; i += Workload.WoundedEvery)
            {
                context.Write(wounds).Add(ids[i], new Wound(1));
            }

            return 0;
        });
        _scan = Operation.Define<Unit, long>("scan", AccessSet.Of(Access.Read(store)), (context, _) =>
        {
            var reader = context.Read(store);
            var sum = 0L;
            foreach (var id in reader)
            {
                sum += (long)reader.Get(id).Energy;
            }

            return sum;
        });
        _sparse = Operation.Define<Unit, long>("wounded", AccessSet.Of(Access.Read(store), Access.Read(wounds)), (context, _) =>
        {
            var wounded = context.Read(wounds);
            var states = context.Read(store);
            var sum = 0L;
            foreach (var id in wounded)
            {
                sum += (long)states.Get(id).Energy * wounded.Get(id).Severity;
            }

            return sum;
        });
        Workload.Verify(_world.Execute(_scan, default) == 100L * Entities, "scan visits everything");
        Workload.Verify(_world.Execute(_sparse, default) == 100L * ((Entities + Workload.WoundedEvery - 1) / Workload.WoundedEvery), "join visits the wounded");
    }

    [Benchmark]
    public long Scan() => _world.Execute(_scan, default);

    [Benchmark]
    public long SparseJoin() => _world.Execute(_sparse, default);
}

/// <summary>Create entities with two components and destroy them again, in one atomic operation each way.</summary>
[MemoryDiagnoser]
public class LifecycleBenchmarks
{
    private SimulationWorld _world = null!;
    private Operation<EntityId[], Unit> _spawn = null!;
    private Operation<EntityId[], Unit> _despawn = null!;
    private EntityId[] _ids = null!;

    [Params(100, 1_000, 10_000)]
    public int Churn { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        var (store, _) = Workload.Populate(_world, 10_000);
        var wounds = _world.RegisterComponent<Wound>("wound");
        _ids = new EntityId[Churn];
        _spawn = Operation.Define<EntityId[], Unit>("spawn", (context, ids) =>
        {
            context.Atomic(ids, (tx, into) =>
            {
                for (var i = 0; i < into.Length; i++)
                {
                    into[i] = tx.CreateEntity();
                    tx.Write(store).Add(into[i], new Metabolism(1, 1, 0));
                    tx.Write(wounds).Add(into[i], new Wound(1));
                }

                return Decision.Commit;
            });
            return default;
        });
        _despawn = Operation.Define<EntityId[], Unit>("despawn", (context, ids) =>
        {
            context.Atomic(ids, static (tx, from) =>
            {
                foreach (var id in from)
                {
                    tx.DestroyEntity(id);
                }

                return Decision.Commit;
            });
            return default;
        });
    }

    [Benchmark]
    public int SpawnAndDestroy()
    {
        _world.Execute(_spawn, _ids);
        _world.Execute(_despawn, _ids);
        return _world.EntityCount;
    }

    [GlobalCleanup]
    public void Cleanup() => Workload.Verify(_world.EntityCount == 10_000, "churn is balanced");
}

/// <summary>1,000 atomic cross-store exchanges per op, as scopes of one operation or as separate operations.</summary>
[MemoryDiagnoser]
public class TradeBenchmarks
{
    public const int Trades = 1_000;

    private SimulationWorld _world = null!;
    private Market _market = null!;
    private MutationSubscription? _evidence;

    [Params(false, true)]
    public bool Observed { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        _market = new Market(_world, 1_000);
        _evidence = Observed ? _world.Subscribe(new MutationFilter()) : null;
    }

    [Benchmark(OperationsPerInvoke = Trades)]
    public int ScopesInOneOperation()
    {
        var committed = _world.Execute(_market.ManyScopes, Trades);
        _evidence?.Clear();
        Workload.Verify(committed == Trades, "all trades commit");
        return committed;
    }

    [Benchmark(OperationsPerInvoke = Trades)]
    public int OneOperationPerTrade()
    {
        var committed = 0;
        for (var i = 0; i < Trades; i++)
        {
            committed += _world.Execute(_market.One, i);
        }

        _evidence?.Clear();
        Workload.Verify(committed == Trades, "all trades commit");
        return committed;
    }
}

/// <summary>Specialized dense storage: one growth pass over a crop grid.</summary>
[MemoryDiagnoser]
public class DenseStoreBenchmarks
{
    private SimulationWorld _world = null!;
    private Operation<Unit, int> _grow = null!;

    [Params(10_000, 100_000)]
    public int Cells { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        var crops = _world.RegisterStore("crops", new GridLayout(Cells / 100, 100), 0);
        _grow = Operation.Define<Unit, int>("grow", AccessSet.Of(Access.Write(crops)), (context, _) =>
            context.Write(crops).Update(0, static (CellAddress _, ref int stage, int _) => stage++));
    }

    [Benchmark]
    public int Grow()
    {
        var changed = _world.Execute(_grow, default);
        Workload.Verify(changed == Cells, "every cell grows");
        return changed;
    }
}

/// <summary>
/// The same 100,000 entity tick split into partitions, run serially on the caller or as a parallel batch.
/// Partitions is the upper bound of concurrent workers. Effort adds square roots per entity.
/// </summary>
[MemoryDiagnoser]
public class PartitionBenchmarks
{
    private const int Entities = 100_000;

    private SimulationWorld _world = null!;
    private ComponentStore<Metabolism> _store = null!;
    private EntityId[] _ids = null!;
    private ExecutionBatch _batch = null!;
    private int _ticks;

    [Params(1, 2, 4, 8)]
    public int Partitions { get; set; }

    [Params(0, 32)]
    public int Effort { get; set; }

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        (_store, _ids) = Workload.Populate(_world, Entities);
        _batch = new ExecutionBatch();
        foreach (var range in KeyRange.Partition(_world.EntityKeyBound, Partitions))
        {
            _batch.Add(Workload.Metabolize(_store, range), Effort);
        }
    }

    [Benchmark]
    public int Tick()
    {
        var result = _world.Run(_batch, default, Mode);
        _ticks++;
        return result.Succeeded;
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        Workload.Verify(Workload.TicksOf(_world, _store, _ids[0]) == _ticks, "first partition ran every tick");
        Workload.Verify(Workload.TicksOf(_world, _store, _ids[^1]) == _ticks, "last partition ran every tick");
        _batch.Dispose();
    }
}
