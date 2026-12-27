using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>Two representative perception shapes; see the perception command for counts and retention.</summary>
[MemoryDiagnoser]
public class PerceptionBenchmarks
{
    private readonly SegmentScratch _scratch = new();
    private PerceptionWorkload _workload = null!;
    private Operation<int, int> _sight = null!;

    [GlobalSetup]
    public void Setup()
    {
        _workload = new PerceptionWorkload();
        var world = _workload.World;
        _sight = Operation.Define<int, int>("sight", AccessSet.Of(Access.Read(world.Bodies)), (context, count) =>
        {
            var spatial = context.Spatial(world.Bodies);
            var blocked = 0;
            for (var i = 0; i < count; i++)
            {
                var from = new WorldPosition(4000 + (i * 37 % 4500), 150, i * 91 % 4500);
                var to = new WorldPosition(from.X + (i % 21 * 100) - 1000, 100, from.Z + (i % 17 * 120) - 960);
                blocked += spatial.IsObstructed(from, to, "vision", world.Statics, _scratch) ? 1 : 0;
            }

            return blocked;
        });
    }

    /// <summary>One simulated walk: 16 survivor acquisitions, 8 surveys and 40 horde rounds.</summary>
    [Benchmark]
    public void SensoryPeriod() => _workload.Run(PerceptionWorkload.Period);

    /// <summary>One thousand sight lines against bodies and static content together.</summary>
    [Benchmark]
    public int ComposedSight() => _workload.World.Clock.Execute(_sight, 1000);
}
