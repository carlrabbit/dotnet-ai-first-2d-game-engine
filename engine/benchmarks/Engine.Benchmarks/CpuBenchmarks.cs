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

    [Params("overhead-100", "overhead-2000", "oblique-100", "oblique-1000")]
    public string Name { get; set; } = string.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _workload = Workload.Create(Name);
        _atlas = AtlasLayout.Pack(_workload.Packages);
    }

    [Benchmark]
    public int Prepare() =>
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
