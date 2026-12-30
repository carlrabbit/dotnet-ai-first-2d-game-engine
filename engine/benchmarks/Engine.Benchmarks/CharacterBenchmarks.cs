using BenchmarkDotNet.Attributes;

namespace Engine.Benchmarks;

/// <summary>
/// Warmed CPU work of composed characters per frame. Setup loads, packs and sizes every buffer, so
/// each operation is exactly the recurring managed work; no SDL call is involved.
/// </summary>
[MemoryDiagnoser]
public class CharacterBenchmarks
{
    private CharacterWorkload _layered = null!;
    private CharacterWorkload _tinted = null!;
    private CharacterWorkload _interaction = null!;
    private double _now;
    private int _step;

    [Params(100, 1000, 5000)]
    public int Characters { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _layered = CharacterWorkload.Create("layered", Characters);
        _tinted = CharacterWorkload.Create("tinted", Characters);
        _interaction = CharacterWorkload.Create("interaction", Characters);

        // Reach full capacity, including every component visible, before measuring.
        _layered.Prepare(0);
        _tinted.Prepare(0);
        _interaction.Prepare(0);
    }

    [Benchmark]
    public int Sample() => _layered.Sample(_now += 0.016);

    [Benchmark]
    public int ResolveAndPrepare() => _layered.Prepare(_now += 0.016);

    [Benchmark]
    public int VariantChangesAndPrepare()
    {
        _layered.ChangeVariants(++_step);
        return _layered.Prepare(_now += 0.016);
    }

    [Benchmark]
    public int MaterialChangesAndPrepare()
    {
        _tinted.ChangePalettes(++_step);
        return _tinted.Prepare(_now += 0.016);
    }

    [Benchmark]
    public int SynchronizeAndPrepare()
    {
        _interaction.Join(_now += 0.016);
        return _interaction.Prepare(_now);
    }
}
