using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;
using Engine.Simulation.Benchmarks;

// Headless entry points:
//   --filter '*'                              BenchmarkDotNet suites
//   sustained [--seconds N] [--out file.json] repeated tick batches with latency and GC evidence
//   spatial [--population N]... [--out file.json] spatial resources, candidates and warmed allocation
//   temporal [--seconds N] [--out file.json]  repeated mixed temporal advancement with retention evidence
//   temporal-scaling [--out file.json]        temporal allocation and retention at 1k/10k/100k pending
//   representative --filter '*Temporal*' --job short   one BenchmarkDotNet case per temporal shape
//   capability-temporal                       warmed composed gameplay allocation and retention evidence
//   --filter '*Capability*' --job short        definition lookup and composed restock
//   activity-temporal                         warmed activity allocation and retention evidence
//   --filter '*Activity*' --job short          activity step and branch progression
//   navigation [--island] [--sensitivity] [--out file.json] query, rebuild, demand and movement workloads
//   --filter '*Navigation*' --job short        warmed route, reachability and movement batch
//   need-temporal [--window N]                 warmed needs allocation and retention evidence
//   --filter '*NeedOperation*' --job short     need evaluation and composed meal
//   relationships [--out file.json]           warmed sparse relationship allocation and retention evidence
//   --filter '*Relationship*' --job short     pair lookup, update, replacement and hub traversal
//   perception [--out file.json]              perception counts, retention, static content and warmed allocation
//   --filter '*PerceptionBenchmarks*' --job short   one sensory period and composed sight lines
//   inventory [--out file.json]               inventory work counts, warmed allocation and retention
//   --filter '*Inventory*' --job short         stock lookup and transfer, containment moves, conversions
//   coordination [--out file.json]            matched settlement cases, churn, allocation and retention
//   --filter '*Claim*' --job short             claim query, replacement and expiry by fan in and pools
//   --filter '*Locomotion*' --job short        crowd movement periods by locomotion strategy
//   decision [--out file.json]                decision cohorts, reactive hordes, index and churn counts
//   --filter '*Decision*' --job short          gather and search, sequence, coalescing and handoff
if (args.Length > 0 && args[0] == "sustained")
{
    return Sustained.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "spatial")
{
    return SpatialCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "navigation-foundation")
{
    return FoundationMeasurement.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "navigation")
{
    return NavigationCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "temporal")
{
    return TemporalSustained.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "temporal-scaling")
{
    return TemporalScaling.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "capability-temporal")
{
    return CapabilityTemporal.Run();
}

if (args.Length > 0 && args[0] == "activity-temporal")
{
    return ActivityTemporal.Run();
}

if (args.Length > 0 && args[0] == "need-temporal")
{
    return NeedTemporal.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "relationships")
{
    return RelationshipCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "perception")
{
    return PerceptionCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "inventory")
{
    return InventoryCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "coordination")
{
    return CoordinationCharacterization.Run(args[1..]);
}

if (args.Length > 0 && args[0] == "decision")
{
    return DecisionCharacterization.Run(args[1..]);
}

var representative = args.Length > 0 && args[0] == "representative";
var summaries = BenchmarkSwitcher.FromAssembly(typeof(Sustained).Assembly).Run(
    representative ? args[1..] : args,
    representative ? DefaultConfig.Instance.AddFilter(TemporalRepresentative.Filter) : null);
return summaries.Any(s => s.HasCriticalValidationErrors || s.Reports.Any(r => !r.Success)) ? 1 : 0;
