using BenchmarkDotNet.Running;
using Engine.Benchmarks;

// gpu|gpu-effects|terrain [--out FILE] [--backend direct3d12|vulkan] measure frames on the real device;
// anything else is passed to BenchmarkDotNet (CPU benchmarks).
if (args.Length > 0 && args[0] is "gpu" or "gpu-effects" or "terrain")
{
    string? Option(string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    if (args[0] == "gpu")
    {
        GpuMeasurement.Run(Option("--out"), Option("--backend"));
    }
    else if (args[0] == "terrain")
    {
        TerrainMeasurement.Run(Option("--out"), Option("--backend"));
    }
    else
    {
        EffectMeasurement.Run(Option("--out"), Option("--backend"));
    }

    return;
}

// persistence [--out FILE] measures the save and recovery pipeline on the local disk.
if (args.Length > 0 && args[0] == "persistence")
{
    var at = Array.IndexOf(args, "--out");
    PersistenceMeasurement.Run(at >= 0 && at + 1 < args.Length ? args[at + 1] : null);
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(PrepareBenchmarks).Assembly).Run(args);
