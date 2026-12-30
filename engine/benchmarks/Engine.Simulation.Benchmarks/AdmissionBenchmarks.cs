using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The cost of admission alone: operations that do nothing. Op = one admitted execution. With an ambient
/// value the caller carries an <c>AsyncLocal</c>, as hosts with tracing or logging scopes do.
/// </summary>
[MemoryDiagnoser]
public class AdmissionBenchmarks
{
    private const int Calls = 1_000;

    private readonly AsyncLocal<string?> _ambient = new();
    private SimulationWorld _world = null!;
    private Operation<int, int> _echo = null!;

    [Params(false, true)]
    public bool Ambient { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        _echo = Operation.Define<int, int>("echo", AccessSet.None, static (_, n) => n);
    }

    [Benchmark(OperationsPerInvoke = Calls)]
    public int Execute()
    {
        // Set once per invocation, so its own allocation is amortized to a fraction of a byte per op.
        _ambient.Value = Ambient ? "host" : null;
        var sum = 0;
        for (var i = 0; i < Calls; i++)
        {
            sum += _world.Execute(_echo, 1);
        }

        _ambient.Value = null;
        Workload.Verify(sum == Calls, "every operation ran");
        return sum;
    }
}

/// <summary>A reused batch of independent empty operations. Op = one batch run; the sustained tick has 7 nodes.</summary>
[MemoryDiagnoser]
public class BatchAdmissionBenchmarks
{
    private const int Nodes = 7;

    private SimulationWorld _world = null!;
    private ExecutionBatch _batch = null!;

    [Params(ExecutionMode.Serial, ExecutionMode.Parallel)]
    public ExecutionMode Mode { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new SimulationWorld();
        _batch = new ExecutionBatch();
        var echo = Operation.Define<int, int>("echo", AccessSet.None, static (_, n) => n);
        for (var i = 0; i < Nodes; i++)
        {
            _batch.Add(echo, i);
        }
    }

    [Benchmark]
    public int Run() => _world.Run(_batch, default, Mode).Succeeded;

    [GlobalCleanup]
    public void Cleanup() => _batch.Dispose();
}
