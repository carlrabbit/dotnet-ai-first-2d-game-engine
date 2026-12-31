using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

[MemoryDiagnoser]
public class ClaimBenchmarks
{
    private ClaimWorkload _world = null!;
    private int _amount;

    [Params(1, 100, 500)]
    public int FanIn { get; set; }

    [Params(1, 4, 16)]
    public int Pools { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new ClaimWorkload(FanIn, Pools);
        _world.Replace(1);
    }

    [Benchmark]
    public long Claimed() => _world.Claimed();

    /// <summary>Grows and shrinks a compound claim in turn: admission of every pool, then pure reduction.</summary>
    [Benchmark]
    public CommitResult Replace() => _world.Replace(1 + (++_amount & 1));

    [Benchmark]
    public CommitResult AcquireRelease() => _world.Churn();
}
