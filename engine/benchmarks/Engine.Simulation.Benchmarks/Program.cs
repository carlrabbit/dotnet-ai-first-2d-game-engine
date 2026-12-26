using BenchmarkDotNet.Running;
using Engine.Simulation.Benchmarks;

// Headless entry points:
//   --filter '*'                              BenchmarkDotNet suites
//   sustained [--seconds N] [--out file.json] repeated tick batches with latency and GC evidence
//   spatial [--population N]... [--out file.json] spatial resources, candidates and warmed allocation
if (args.Length > 0 && args[0] == "sustained")
{
    return Sustained.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "spatial")
{
    return SpatialCharacterization.Run(args[1..]);
}

var summaries = BenchmarkSwitcher.FromAssembly(typeof(Sustained).Assembly).Run(args);
return summaries.Any(s => s.HasCriticalValidationErrors || s.Reports.Any(r => !r.Success)) ? 1 : 0;
