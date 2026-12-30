using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

internal readonly record struct Link(int Weight, int Changes);

/// <summary>
/// A sparse, skewed population of relationships between domain identifiers. Pair number <c>n</c> exists for
/// the <see cref="Population"/> consecutive numbers from <see cref="Oldest"/>: every even one hangs off one of
/// Population/200 hubs (degree 100), the odd ones off sources of degree 4; four consecutive numbers share a
/// target. Churn drops the oldest pair and adds the next one, so targets empty and appear all the time.
/// </summary>
internal sealed class RelationshipWorkload
{
    public const int Lookups = 64;
    public const int Updates = 32;
    public const int Replacements = 16;

    private readonly Operation<int, long> _step;
    private readonly Operation<int, long> _lookups;
    private readonly Operation<int, int> _updates;
    private readonly Operation<int, int> _churn;
    private readonly Operation<int, long> _hub;

    public RelationshipWorkload(int population)
    {
        Population = population;
        Store = World.RegisterRelationship<long, long, Link>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);
        World.Setup(context =>
        {
            var links = context.Write(Store);
            for (var n = 0; n < population; n++)
            {
                links.Add(Source(n), Target(n), new Link(n, 0));
            }

            return 0;
        });

        var access = AccessSet.Of(Access.Structure(Store));
        AtomicBody<int> replace = (context, count) =>
        {
            var links = context.Write(Store);
            for (var i = 0; i < count; i++)
            {
                Verify(links.Remove(Source(Oldest), Target(Oldest)) == WriteStatus.Staged, "the oldest pair existed");
                var next = Oldest + Population;
                links.Add(Source(next), Target(next), new Link(next, 0));
                Oldest++;
            }

            return Decision.Commit;
        };
        _lookups = Operation.Define<int, long>("lookup", AccessSet.Of(Access.Read(Store)), (context, seed) =>
        {
            var links = context.Read(Store);
            var sum = 0L;
            for (var i = 0; i < Lookups; i++)
            {
                var n = Present(seed + i);
                sum += links.TryGet(Source(n), Target(n), out var link) ? link.Weight : throw new InvalidOperationException("missing");
            }

            return sum;
        });
        _hub = Operation.Define<int, long>("hub", AccessSet.Of(Access.Read(Store)), (context, seed) =>
        {
            var sum = 0L;
            foreach (var pair in context.Read(Store).From(Source(Present(seed) & ~1)))
            {
                sum += pair.Value.Weight;
            }

            return sum;
        });
        _updates = Operation.Define<int, int>("update", AccessSet.Of(Access.Write(Store)), (context, seed) =>
        {
            var links = context.Write(Store);
            for (var i = 0; i < Updates; i++)
            {
                var n = Present(seed + i);
                var link = links.Get(Source(n), Target(n));
                links.Set(Source(n), Target(n), link with { Changes = link.Changes + 1 });
            }

            return Updates;
        });
        _churn = Operation.Define<int, int>("churn", access, (context, count) =>
        {
            Verify(context.Atomic(count, replace).IsCommitted, "churn committed");
            return count;
        });
        _step = Operation.Define<int, long>("step", access, (context, step) =>
        {
            var links = context.Read(Store);
            var sum = 0L;

            // Outgoing adjacency of a hub and of an ordinary source, incoming adjacency of eight targets.
            var at = Present(step * 97) & ~1;
            foreach (var pair in links.From(Source(at)))
            {
                sum += pair.Value.Weight;
            }

            foreach (var pair in links.From(Source(Present(step * 89) | 1)))
            {
                sum += pair.Value.Weight;
            }

            for (var i = 0; i < 8; i++)
            {
                foreach (var pair in links.To(Target(Present((step + i) * 83))))
                {
                    sum += pair.Value.Weight;
                }
            }

            sum += _lookups.Invoke(context, step * Lookups);
            _updates.Invoke(context, step * Updates);
            _churn.Invoke(context, Replacements);

            // And one pair replaced outside an explicit scope: two commits of their own.
            var writer = context.Write(Store);
            writer.Remove(Source(Oldest), Target(Oldest));
            writer.Add(Source(Oldest + Population), Target(Oldest + Population), new Link(Oldest + Population, 0));
            Oldest++;

            if (step % 1_000 == 0)
            {
                var seen = 0;
                foreach (var _ in links)
                {
                    seen++;
                }

                Verify(seen == Population, "full enumeration visits every pair once");
            }

            return sum;
        });
    }

    public SimulationWorld World { get; } = new();

    public RelationshipStore<long, long, Link> Store { get; }

    public int Population { get; }

    public int Oldest { get; private set; }

    public void Step(int step) => World.Execute(_step, step);

    public long Lookup(int seed) => World.Execute(_lookups, seed);

    public int Update(int seed) => World.Execute(_updates, seed);

    public int Churn() => World.Execute(_churn, Replacements);

    public long TraverseHub(int seed) => World.Execute(_hub, seed);

    public RelationshipStorage Storage() => World.Execute(
        Operation.Define<Unit, RelationshipStorage>("storage", AccessSet.Of(Access.Read(Store)), (context, _) => context.Read(Store).Storage),
        default);

    /// <summary>Every expected pair is there, carrying its own number.</summary>
    public void VerifyContent() => World.Setup(context =>
    {
        var links = context.Read(Store);
        for (var n = Oldest; n < Oldest + Population; n++)
        {
            Verify(links.Get(Source(n), Target(n)).Weight == n, "pair content");
        }

        Verify(links.Count == Population, "no other pair");
        return 0;
    });

    private static void Verify(bool condition, string what) => Workload.Verify(condition, what);

    private static long Sparse(long ordinal) => (ordinal * 1_000_003) + (1L << 40);

    private long Source(int n) => Sparse((n & 1) == 0 ? (n / 2) % (Population / 200) : 1_000_000 + (n % (Population / 4)));

    private static long Target(int n) => Sparse(n / 4) + 7;

    private int Present(int seed) => Oldest + (int)((uint)(seed * 7919) % (uint)(Population - 2));
}

/// <summary>
/// Direct warmed measurement: retained memory of the population, then process wide allocation and retained
/// capacity over a window of mixed lookup, adjacency, update and balanced churn. Elapsed time is diagnostic.
/// </summary>
internal static class RelationshipCharacterization
{
    private const int Warmup = 2_000;
    private const int Steps = 20_000;

    public static int Run(string[] args)
    {
        var runs = new[] { Measure(10_000), Measure(100_000) };
        var report = new
        {
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            logicalProcessors = Environment.ProcessorCount,
            serverGc = GCSettings.IsServerGC,
            mutationRecordBytes = Unsafe.SizeOf<MutationRecord>(),
            stepWorkload = new
            {
                lookups = RelationshipWorkload.Lookups,
                updates = RelationshipWorkload.Updates,
                scopedReplacements = RelationshipWorkload.Replacements,
                immediateReplacements = 1,
                outgoingTraversals = "one hub of degree 100, one source of degree 4",
                incomingTraversals = "8 targets of degree up to 4",
                fullEnumerationEverySteps = 1_000,
            },
            warmupSteps = Warmup,
            measuredSteps = Steps,
            runs,
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (args is ["--out", var output])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, json);
        }

        return runs.All(r => r.allocatedBytes < Steps && r.capacityStable) ? 0 : 1;
    }

    private static Result Measure(int population)
    {
        var heapBefore = GC.GetTotalMemory(forceFullCollection: true);
        var workload = new RelationshipWorkload(population);
        var heapPopulated = GC.GetTotalMemory(forceFullCollection: true);
        var populated = workload.Storage();

        for (var i = 0; i < Warmup; i++)
        {
            workload.Step(i);
        }

        var storage = workload.Storage();
        var retained = GC.GetTotalMemory(forceFullCollection: true);
        var collections = GC.CollectionCount(0);
        var watch = Stopwatch.StartNew();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        for (var i = 0; i < Steps; i++)
        {
            workload.Step(Warmup + i);
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        watch.Stop();
        collections = GC.CollectionCount(0) - collections;
        var retainedAfter = GC.GetTotalMemory(forceFullCollection: true);
        var storageAfter = workload.Storage();
        workload.VerifyContent();
        GC.KeepAlive(workload);

        return new Result(
            population,
            heapPopulated - heapBefore,
            Math.Round((double)(heapPopulated - heapBefore) / population, 1),
            populated.ToString(),
            storage.ToString(),
            storageAfter.ToString(),
            storage.Capacity == storageAfter.Capacity && storage.PairCapacity == storageAfter.PairCapacity,
            (long)(RelationshipWorkload.Replacements + 1) * Steps,
            allocated,
            collections,
            retained - heapBefore,
            retainedAfter - heapBefore,
            Math.Round(watch.Elapsed.TotalMilliseconds * 1000 / Steps, 1));
    }

    private sealed record Result(
        int population,
        long retainedBytesPopulated,
        double retainedBytesPerPairPopulated,
        string storagePopulated,
        string storageAfterWarmup,
        string storageAfterWindow,
        bool capacityStable,
        long pairsReplacedInWindow,
        long allocatedBytes,
        int gen0Collections,
        long retainedBytesAfterWarmup,
        long retainedBytesAfterWindow,
        double microsecondsPerStepDiagnostic);
}

/// <summary>Op = one lookup, one update, one replaced pair or one traversal of a degree 100 hub.</summary>
[MemoryDiagnoser]
public class RelationshipBenchmarks
{
    private RelationshipWorkload _workload = null!;
    private int _seed;

    [Params(10_000, 100_000)]
    public int Population { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _workload = new RelationshipWorkload(Population);
        for (var i = 0; i < 200; i++)
        {
            _workload.Step(i);
        }
    }

    [Benchmark(OperationsPerInvoke = RelationshipWorkload.Lookups)]
    public long PairLookup() => _workload.Lookup(++_seed);

    [Benchmark(OperationsPerInvoke = RelationshipWorkload.Updates)]
    public int Update() => _workload.Update(++_seed);

    [Benchmark(OperationsPerInvoke = RelationshipWorkload.Replacements)]
    public int Replace() => _workload.Churn();

    [Benchmark]
    public long HubTraversal() => _workload.TraverseHub(++_seed);
}
