using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Warmed, unobserved stock lookup, transfer and balanced entry churn, and containment moves with capacity
/// checks, over <see cref="InventoryWorkload"/>. Op = one lookup or one committed command.
/// </summary>
[MemoryDiagnoser]
public class InventoryBenchmarks
{
    private InventoryWorkload _workload = null!;
    private int _seed;

    [Params(1_000, 10_000)]
    public int Entries { get; set; }

    [Params(1, 8)]
    public int Depth { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _workload = new InventoryWorkload(entries: Entries, depth: Depth);
        for (var i = 0; i < 200; i++)
        {
            _workload.Step(i);
        }
    }

    [Benchmark]
    public long StockLookup() => _workload.Lookup(++_seed);

    [Benchmark(OperationsPerInvoke = 2)]
    public void StockTransfer() => _workload.Transfer();

    [Benchmark(OperationsPerInvoke = 2)]
    public void StockEntryChurn() => _workload.Churn();

    [Benchmark(OperationsPerInvoke = 2)]
    public void ContainmentMove() => _workload.Carry();

    [Benchmark]
    public void CapacityRefusal() => _workload.Refuse();
}

/// <summary>Exclusive creation and conversion: split, merge, materialize and aggregate. Op = one command.</summary>
[MemoryDiagnoser]
public class InventoryConversionBenchmarks
{
    private InventoryWorkload _workload = null!;

    [GlobalSetup]
    public void Setup()
    {
        _workload = new InventoryWorkload();
        for (var i = 0; i < 200; i++)
        {
            _workload.Convert();
        }
    }

    [Benchmark(OperationsPerInvoke = InventoryWorkload.ConvertOperations)]
    public void Convert() => _workload.Convert();
}
