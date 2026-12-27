using System.Numerics;
using BenchmarkDotNet.Attributes;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Benchmarks;

/// <summary>
/// One operation is one frame's static selection and preparation: the same local 640x480 oblique view
/// over one tile per square metre, from four shared modules.
/// </summary>
[MemoryDiagnoser]
public class TerrainBenchmarks
{
    private StaticSpriteField _field = null!;
    private FramePreparer _frame = null!;
    private Camera _camera = null!;

    [Params(10_000, 100_000)]
    public int Placements { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at is not null && !Directory.Exists(Path.Combine(at.FullName, "tests", "fixtures", "terrain")))
        {
            at = at.Parent;
        }

        var assets = Path.Combine(at!.FullName, "tests", "fixtures", "terrain", "assets");
        var packages = new[] { "grass", "dirt", "cliff", "stairs" }.Select(n => SpritePackage.Load(Path.Combine(assets, $"{n}_iso"))).ToArray();
        var side = (int)Math.Ceiling(Math.Sqrt(Placements));
        var sprites = Enumerable.Range(0, Placements).Select(i => new SpriteInstance(
            $"p{i}",
            packages[i % 10 == 0 ? 2 + (i / 10 % 2) : i % 7 == 0 ? 1 : 0],
            new Vector3((i % side) - (side / 2), 0, (i / side) - (side / 2)))
        {
            Direction = 0,
        }).ToArray();
        _camera = new Camera(0, 35, 40);
        _field = new StaticSpriteField(_camera, sprites);
        _frame = new FramePreparer(AtlasLayout.Pack(packages));
        SelectAndPrepare();
    }

    [Benchmark]
    public int SelectAndPrepare()
    {
        _frame.Begin(_camera, 640, 480);
        _field.AddTo(_frame);
        _frame.Complete();
        return _frame.QuadCount;
    }
}
