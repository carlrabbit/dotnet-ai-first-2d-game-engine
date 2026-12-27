using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Representative activity steps through real admission and dispatch. Op = one 40 ms advancement of 1 000
/// waiting builders: ten of them finish, are restarted, claim and begin to strike, ten strike halfway and two
/// are cancelled with their claims.
/// </summary>
[MemoryDiagnoser]
public class ActivityStepBenchmarks
{
    private ActivityWorkload _workload = null!;

    [GlobalSetup]
    public void Setup()
    {
        _workload = new ActivityWorkload(1_000, 0);
        for (var i = 0; i < 3 * ActivityWorkload.Buckets; i++)
        {
            _workload.Step();
        }
    }

    [Benchmark]
    public long Construction()
    {
        _workload.Step();
        return _workload.Dispatched;
    }
}

/// <summary>
/// Wakeup and branch progression. Op = one 40 ms advancement of 1 000 farmers: ten runs complete and notify
/// their waiter, which joins and collects; ten restart; others fetch, start machines, fork and register.
/// </summary>
[MemoryDiagnoser]
public class ActivityBranchBenchmarks
{
    private ActivityWorkload _workload = null!;

    [GlobalSetup]
    public void Setup()
    {
        _workload = new ActivityWorkload(0, 1_000);
        for (var i = 0; i < 3 * ActivityWorkload.Buckets; i++)
        {
            _workload.Step();
        }
    }

    [Benchmark]
    public long Fertilizing()
    {
        _workload.Step();
        return _workload.Dispatched;
    }
}
