using BenchmarkDotNet.Attributes;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>Warmed corridor searches over a 100 m square with a crate every 8 m, by destination shape.</summary>
[MemoryDiagnoser]
public class NavigationDestinationBenchmarks
{
    private NavigationWorkload _world = null!;
    private readonly NavigationQuery _query = new();
    private readonly NavigationCorridor _corridor = new();
    private Operation<int, RouteStatus> _plan = null!;
    private NavDestination _goal;

    [Params("point", "small-disc", "large-rectangle")]
    public string Shape { get; set; } = "point";

    [GlobalSetup]
    public void Setup()
    {
        _world = new NavigationWorkload(10_000, 10_000);
        _world.Crates(10_000, 10_000, 800);
        _goal = Shape switch
        {
            "point" => _world.At(8600, 8600),
            "small-disc" => NavDestination.Disc(_world.At(8600, 8600), 100),
            _ => NavDestination.Rectangle(_world.Ground, 7000, 7000, 9500, 9500),
        };
        var navigation = _world.Navigation;
        _plan = Operation.Define<int, RouteStatus>("bench.plan", navigation.ReadAccess, (context, _) =>
            navigation.Plan(context, 0, _world.At(400, 400), _goal, _query, _corridor));
        if (Plan() != RouteStatus.Success)
        {
            throw new InvalidOperationException("no route");
        }
    }

    [Benchmark]
    public RouteStatus Plan() => _world.Clock.Execute(_plan, 0);
}
