using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Text.Json;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Sustained movement and routing through the real services: warmed batches and the requests between them,
/// counted separately, over repeated cycles. Timings are diagnostic; nothing here is a budget.
///
///   navigation-foundation [--out file.json] [--filter text] [--retain bytes] [--types]
/// </summary>
internal static class FoundationMeasurement
{
    private const int Warmup = 200, Measured = 100, Cycles = 3, Side = 20_000;

    private enum Traffic
    {
        Fixed,
        Near,
        Far,
        Blocked,

        /// <summary>Held in by four standing actors, with a route round a crate: every step is refused.</summary>
        Surrounded,
    }

    public static int Run(string[] args)
    {
        string? Option(string name) => Array.IndexOf(args, name) is var i && i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var filter = Option("--filter") ?? "";
        var retain = long.Parse(Option("--retain") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
        using var types = args.Contains("--types") ? new AllocationTypes() : null;
        var results = new List<object>();
        foreach (var traffic in Enum.GetValues<Traffic>())
        {
            foreach (var crates in new[] { false, true })
            {
                foreach (var actors in new[] { 100, 500, 1000 })
                {
                    foreach (var spacing in new[] { 400, 130 })
                    {
                        var name = $"{traffic}/{(crates ? "crates" : "open")}/{actors}/{(spacing == 400 ? "sparse" : "dense")}";
                        if (name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                            (traffic != Traffic.Surrounded || (!crates && actors < 1000 && spacing == 400)))
                        {
                            var result = Measure(name, traffic, crates, actors, spacing, retain, types);
                            results.Add(result);
                            Console.WriteLine(JsonSerializer.Serialize(result));
                        }
                    }
                }
            }
        }

        if (Option("--out") is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(
                new
                {
                    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    processors = Environment.ProcessorCount,
                    warmupTicks = Warmup,
                    measuredTicks = Measured,
                    cycles = Cycles,
                    retainedDetailBytes = retain,
                    results,
                },
                new JsonSerializerOptions { WriteIndented = true }));
        }

        return 0;
    }

    private static object Measure(string name, Traffic traffic, bool crates, int count, int spacing, long retain, AllocationTypes? types)
    {
        var world = new NavigationWorkload(
            Side, Side, retained: retain, scene: new NavigationScene { Tolerance = traffic is Traffic.Blocked or Traffic.Surrounded ? null : SimulationDuration.FromMilliseconds(1100) });
        if (crates)
        {
            world.Crates(Side, Side, 800);
        }

        var random = new Random(47);
        var columns = (int)Math.Ceiling(Math.Sqrt(count));
        var receipts = new MovementReceipt[count];
        var homes = new (int X, int Z)[count];
        for (var i = 0; i < count; i++)
        {
            // Crates stand on multiples of 800, their faces 50 cm from them; actors keep to the middle of lanes.
            var (x, z) = (1_000 + (i % columns * spacing), 1_000 + (i / columns * spacing));
            if (crates)
            {
                (x, z) = (Clear(x), Clear(z));
            }

            homes[i] = (x, z);
            receipts[i] = world.Mover(x, z);
            if (traffic == Traffic.Surrounded)
            {
                world.Crate(x, z + 200);
                world.Mover(x - 61, z);
                world.Mover(x + 61, z);
                world.Mover(x, z - 61);
                world.Mover(x, z + 61);
            }
        }

        var extent = 1_000 + (columns * spacing) + 1_000;
        for (var i = 0; i < count; i++)
        {
            var goal = traffic switch
            {
                // Everyone walks into the block ahead of them and nobody gets through.
                Traffic.Blocked => ((i / columns % 2 == 0) ? (homes[i].X, homes[i].Z + spacing) : (homes[i].X, homes[i].Z - spacing)),
                Traffic.Fixed => (homes[i].X, Side - 500),
                Traffic.Surrounded => (homes[i].X, homes[i].Z + 330),
                _ => Pick(traffic, i),
            };
            receipts[i] = world.Send(receipts[i], goal.Item1, goal.Item2);
        }

        (int, int) Pick(Traffic kind, int i)
        {
            var (x, z) = kind == Traffic.Near
                ? (homes[i].X + random.Next(-800, 800), homes[i].Z + random.Next(-800, 800))
                : (random.Next(500, Side - 500), random.Next(500, Side - 500));
            x = Math.Clamp(x, 500, Side - 500);
            z = Math.Clamp(z, 500, Side - 500);
            return crates ? (Clear(x), Clear(z)) : (x, z);
        }

        long requestBytes = 0, tickBytes = 0;
        var requests = 0;
        var cursor = 0;
        void Step(bool count_)
        {
            if (traffic is Traffic.Near or Traffic.Far)
            {
                // Each tick one actor in twenty is sent somewhere else.
                for (var k = 0; k < Math.Max(1, count / 20); k++)
                {
                    var i = cursor++ % count;
                    var goal = Pick(traffic, i);
                    var before = GC.GetTotalAllocatedBytes(precise: true);
                    receipts[i] = world.Send(receipts[i], goal.Item1, goal.Item2);
                    if (count_)
                    {
                        requestBytes += GC.GetTotalAllocatedBytes(precise: true) - before;
                        requests++;
                    }
                }
            }

            var start = GC.GetTotalAllocatedBytes(precise: true);
            world.Tick();
            if (count_)
            {
                tickBytes += GC.GetTotalAllocatedBytes(precise: true) - start;
            }
        }

        var cold = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Warmup; i++)
        {
            Step(false);
        }

        cold = GC.GetTotalAllocatedBytes(precise: true) - cold;
        var cycles = new List<object>();
        for (var cycle = 0; cycle < Cycles; cycle++)
        {
            (requestBytes, tickBytes, requests) = (0, 0, 0);
            var allocatingTicks = 0;
            var largest = 0L;
            var (summaries, meshes) = world.Built;
            var (gen0, gen1, gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            var clock = Stopwatch.StartNew();
            types?.Start();
            for (var i = 0; i < Measured; i++)
            {
                var before = tickBytes;
                Step(true);
                if (tickBytes != before)
                {
                    allocatingTicks++;
                    largest = Math.Max(largest, tickBytes - before);
                }
            }

            types?.Stop();
            clock.Stop();
            cycles.Add(new
            {
                tickBytes,
                allocatingTicks,
                largestTickBytes = largest,
                requests,
                requestBytes,
                gen0 = GC.CollectionCount(0) - gen0,
                gen1 = GC.CollectionCount(1) - gen1,
                gen2 = GC.CollectionCount(2) - gen2,
                msPerTick = Math.Round(clock.Elapsed.TotalMilliseconds / Measured, 3),
                summariesBuilt = world.Built.Areas - summaries,
                meshesBuilt = world.Built.Meshes - meshes,
                routes = world.Movement.Routes.ToString(),
                retainedNavigationBytes = world.RetainedBytes,
            });
        }

        var allocationTypes = types?.Take();
        return new
        {
            name,
            extent,
            warmupBytes = cold,
            cycles,
            heapBytes = GC.GetTotalMemory(forceFullCollection: true),
            allocationTypes,
        };
    }

    private static int Clear(int value) => (value % 800) switch
    {
        < 150 => value + 150,
        > 650 => value - 150,
        _ => value,
    };

    /// <summary>Sampled allocation type names: one event about every 100 kB allocated, so only shares mean much.</summary>
    private sealed class AllocationTypes : EventListener
    {
        private readonly Dictionary<string, long> _counts = [];
        private bool _on;

        public void Start() => _on = true;

        public void Stop() => _on = false;

        public string[] Take()
        {
            lock (_counts)
            {
                var top = _counts.OrderByDescending(p => p.Value).Take(12).Select(p => $"{p.Key}={p.Value}").ToArray();
                _counts.Clear();
                return top;
            }
        }

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "Microsoft-Windows-DotNETRuntime")
            {
                EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            if (_on && data.EventName?.StartsWith("GCAllocationTick", StringComparison.Ordinal) == true &&
                data.PayloadNames?.IndexOf("TypeName") is { } index && index >= 0 && data.Payload![index] is string type)
            {
                lock (_counts)
                {
                    _counts[type] = _counts.GetValueOrDefault(type) + 1;
                }
            }
        }
    }
}
