using BenchmarkDotNet.Attributes;

namespace M069.Scratchpad;

/// <summary>One DETACHED movement tick of a warmed, sustained population of 512.</summary>
[MemoryDiagnoser]
public class DetachedTickBenchmarks
{
    private Crowd _crowd = null!;

    [Params(200, 100)]
    public int Spacing { get; set; }

    [Params("Conservative/A", "AlignedStop/A", "AlignedStop/B", "AlignedStop/B-no-retreat")]
    public string Shape { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var parts = Shape.Split('/');
        _crowd = new Crowd(
            512, Spacing, parts[1] == "A" ? "A" : "B", Enum.Parse<ResolverKind>(parts[0]), 47,
            new Steering(NoRetreat: parts[1] == "B-no-retreat"));
        for (var t = 0; t < 600; t++)
        {
            _crowd.Step();
        }
    }

    [Benchmark]
    public void Tick() => _crowd.Step();
}
