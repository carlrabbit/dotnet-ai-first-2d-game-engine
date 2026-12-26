using BenchmarkDotNet.Running;
using Engine.Benchmarks;

// gpu|gpu-effects [--out FILE] [--backend direct3d12|vulkan] measure frames on the real device;
// anything else is passed to BenchmarkDotNet (CPU benchmarks).
if (args.Length > 0 && args[0] is "gpu" or "gpu-effects")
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
    else
    {
        EffectMeasurement.Run(Option("--out"), Option("--backend"));
    }

    return;
}

BenchmarkSwitcher.FromAssembly(typeof(PrepareBenchmarks).Assembly).Run(args);
