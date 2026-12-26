using BenchmarkDotNet.Running;
using Engine.Benchmarks;

// gpu [--out FILE] [--backend direct3d12|vulkan] measures frames on the real device;
// anything else is passed to BenchmarkDotNet (CPU benchmarks).
if (args.Length > 0 && args[0] == "gpu")
{
    string? Option(string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    GpuMeasurement.Run(Option("--out"), Option("--backend"));
    return;
}

BenchmarkSwitcher.FromAssembly(typeof(PrepareBenchmarks).Assembly).Run(args);
