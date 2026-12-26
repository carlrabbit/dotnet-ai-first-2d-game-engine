using BenchmarkDotNet.Attributes;
using Engine.Multimedia.Rendering;

namespace Engine.Benchmarks;

/// <summary>Warmed caller workload and preparation of effect frames; no SDL call is involved.</summary>
[MemoryDiagnoser]
public class EffectBenchmarks
{
    private EffectWorkload _rain = null!;
    private EffectWorkload _mixed = null!;
    private FramePreparer _rainFrame = null!;
    private FramePreparer _mixedFrame = null!;

    [Params(1000, 10000)]
    public int Drops { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _rain = new EffectWorkload(Drops, "oblique-4");
        _mixed = new EffectWorkload(Drops, "oblique-1000");
        _rainFrame = new FramePreparer(AtlasLayout.Pack(_rain.Scene.Packages), EffectAtlas.Pack(_rain.Rain.Visuals));
        _mixedFrame = new FramePreparer(AtlasLayout.Pack(_mixed.Scene.Packages), EffectAtlas.Pack(_mixed.Rain.Visuals));

        // Past a whole fall, so splashes are live and every buffer has its final size.
        for (var i = 0; i < 200; i++)
        {
            _rain.Frame(_rainFrame, 1280, 720);
            _mixed.Frame(_mixedFrame, 1280, 720);
        }
    }

    [Benchmark]
    public int Rain()
    {
        _rain.Frame(_rainFrame, 1280, 720);
        return _rainFrame.EffectQuadCount;
    }

    [Benchmark]
    public int RainOverThousandOpaque()
    {
        _mixed.Frame(_mixedFrame, 1280, 720);
        return _mixedFrame.EffectQuadCount;
    }
}
