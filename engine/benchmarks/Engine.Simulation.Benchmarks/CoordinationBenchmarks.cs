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

/// <summary>One warmed movement step of a crowd converging on one spot, by local strategy.</summary>
[MemoryDiagnoser]
public class NavigationLocomotionBenchmarks
{
    private NavigationWorkload _world = null!;

    [Params("direct", "sampling", "boundary", "searching", "keeping-sampling")]
    public string Strategy { get; set; } = "direct";

    [Params(128, 512, 1024)]
    public int Actors { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new NavigationWorkload(10_000, 10_000, scene: new NavigationScene { Locomotion = Strategy, Tolerance = null });
        _world.Crowd(Actors);
        for (var i = 0; i < 200; i++)
        {
            _world.Tick();
        }
    }

    [GlobalCleanup]
    public void Report() => Console.WriteLine($"// {Strategy} x {Actors}: {_world.Movement.LocomotionStatistics}");

    [Benchmark]
    public void Step() => _world.Tick();
}

/// <summary>A strategy switch of a standing request.</summary>
[MemoryDiagnoser]
public class NavigationSwitchBenchmarks
{
    private NavigationWorkload _world = null!;
    private MovementReceipt _receipt;
    private int _next;

    [GlobalSetup]
    public void Setup()
    {
        _world = new NavigationWorkload(10_000, 10_000, scene: new NavigationScene { Tolerance = null });
        _receipt = _world.Crowd(1);
    }

    [Benchmark]
    public void Switch()
    {
        _next ^= 1;
        _world.Clock.Execute(_world.Movement.Switch, new MoveLocomotion(_receipt, _next));
    }
}
