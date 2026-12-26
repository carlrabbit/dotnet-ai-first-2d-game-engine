using BenchmarkDotNet.Filters;
using BenchmarkDotNet.Running;

namespace Engine.Simulation.Benchmarks;

/// <summary>One parameter combination per temporal workload shape, for allocation checks.</summary>
internal static class TemporalRepresentative
{
    public static IFilter Filter { get; } = new SimpleFilter(Includes);

    private static bool Includes(BenchmarkCase benchmark)
    {
        object Value(string name) => benchmark.Parameters[name];
        var type = benchmark.Descriptor.Type;
        if (type == typeof(TemporalPeriodicBenchmarks))
        {
            return Value("Entities") is 10_000 && Value("Mode") is ExecutionMode.Parallel;
        }

        if (type == typeof(TemporalScheduleExecuteBenchmarks))
        {
            return Value("Pending") is 10_000 && Value("Mode") is ExecutionMode.Serial;
        }

        if (type == typeof(TemporalCancelRescheduleBenchmarks))
        {
            return Value("Pending") is 10_000;
        }

        if (type == typeof(TemporalMixedBenchmarks))
        {
            return Value("Pending") is 10_000 && Value("Mode") is ExecutionMode.Parallel;
        }

        return type == typeof(TemporalConcurrentDueBenchmarks) && Value("Effort") is 0 && Value("Mode") is ExecutionMode.Parallel;
    }
}
