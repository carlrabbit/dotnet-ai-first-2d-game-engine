using BenchmarkDotNet.Attributes;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Repeated full routes over unchanged ground: 100 m square with a crate every 8 m. Without retention the
/// meshes of obstructed legs are derived again each time.
/// </summary>
[MemoryDiagnoser]
public class NavigationQueryBenchmarks
{
    private NavigationWorkload _world = null!;
    private readonly NavigationQuery _query = new();

    /// <summary>Route length in metres along the diagonal.</summary>
    [Params(10, 120)]
    public int Metres { get; set; }

    /// <summary>What keeps meshes between repetitions: nothing, host retention, or a caller's demand scope.</summary>
    [Params("none", "retained", "demand")]
    public string Keeps { get; set; } = "none";

    [GlobalSetup]
    public void Setup()
    {
        _world = new NavigationWorkload(10_000, 10_000, retained: Keeps == "retained" ? 4 << 20 : 0);
        if (Keeps == "demand")
        {
            _world.Hold();
        }
        _world.Crates(10_000, 10_000, 800);
        Route();
    }

    [Benchmark]
    public RouteStatus Route()
    {
        var side = (int)(Metres * 100 / Math.Sqrt(2));
        return _world.Find(_world.At(400, 400), _world.At(400 + side, 400 + side), _query);
    }
}

/// <summary>One operation is one 100 ms batch over every mover, in open ground, 16 square metres each.</summary>
[MemoryDiagnoser]
public class NavigationMovementBenchmarks
{
    private NavigationWorkload _world = null!;

    [Params(100, 1000)]
    public int Movers { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _world = new NavigationWorkload(2_900_000, 2_100_000);
        _world.Movers(Movers, destinations: false, 0);
        for (var i = 0; i < 100; i++)
        {
            _world.Tick();
        }
    }

    [Benchmark]
    public void Batch() => _world.Tick();
}
