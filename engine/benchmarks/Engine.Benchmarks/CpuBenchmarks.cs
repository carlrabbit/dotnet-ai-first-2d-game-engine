using BenchmarkDotNet.Attributes;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Viewer;

namespace Engine.Benchmarks;

[MemoryDiagnoser]
public class PrepareBenchmarks
{
    private Workload _workload = null!;
    private AtlasLayout _atlas = null!;
    private FramePreparer _frame = null!;

    [Params("overhead-100", "overhead-2000", "oblique-100", "oblique-1000")]
    public string Name { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _workload = Workload.Create(Name);
        _atlas = AtlasLayout.Pack(_workload.Packages);
        _frame = new FramePreparer(_atlas);
        Prepare();
    }

    [Benchmark]
    public int Prepare()
    {
        _frame.Begin(_workload.Camera, 1280, 720);
        var instances = _workload.Instances;
        for (var i = 0; i < instances.Count; i++)
        {
            _frame.Add(instances[i]);
        }

        _frame.Complete();
        return _frame.QuadCount;
    }

    /// <summary>The one-shot wrapper, which allocates its own preparer and result.</summary>
    [Benchmark]
    public int PrepareOnce() =>
        SpritePreparer.Prepare(_workload.Instances, _workload.Camera, _atlas, 1280, 720, out _).Count;
}

[MemoryDiagnoser]
public class PackageLoadBenchmarks
{
    [Params("humanoid_overhead", "meadow_columns_top", "escarpment_modules")]
    public string Name { get; set; } = string.Empty;

    [Benchmark]
    public long Load() => SpritePackage.Load(Path.Combine(DemoScenes.FindPackages(), Name)).DecodedBytes;
}
