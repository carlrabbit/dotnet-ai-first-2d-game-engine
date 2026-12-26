using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using BenchmarkDotNet.Attributes;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// A settlement at a fixed local density: one body per 3 x 3 m, on a square around the origin, so that half
/// the coordinates are negative. 80% 1 m crates, 10% L-shaped pieces, 5% 3 m pillar sets (several cells each)
/// and 5% doors. Grid cells are 4 m.
/// </summary>
internal sealed class Settlement
{
    public const int Spacing = 300;

    public static readonly PhysicalCatalog Catalog = CreateCatalog();

    private readonly int _side;

    public Settlement(int population)
    {
        Bodies = World.RegisterSpatial("bodies", Catalog);
        _side = (int)Math.Ceiling(Math.Sqrt(population));
        Ids = World.Setup(context =>
        {
            var ids = new EntityId[population];
            var bodies = context.Write(Bodies);
            for (var i = 0; i < ids.Length; i++)
            {
                ids[i] = context.CreateEntity();
                bodies.Add(ids[i], Body(i, 0));
            }

            return ids;
        });

        // Cached: a method group converted at each call would allocate a delegate and be charged to the engine.
        AtomicBody<(int, int)> move = Move;
        Relocate = Operation.Define<(int, int), CommitResult>("relocate", AccessSet.Of(Access.Write(Bodies)), (context, args) =>
            context.Atomic(args, move));
        Set = Operation.Define<(int, int), WriteStatus>("set", AccessSet.Of(Access.Write(Bodies)), (context, args) =>
            context.Write(Bodies).Set(Ids[args.Item1], Body(args.Item1, args.Item2)));
        Query = Operation.Define<(int, SpatialResults), int>("query", AccessSet.Of(Access.Read(Bodies)), (context, args) =>
        {
            var at = Home(args.Item1);
            context.Spatial(Bodies).Query(new SpatialArea(at.X - 500, at.Z - 500, at.X + 500, at.Z + 500), args.Item2);
            return args.Item2.Count;
        });
        Overlap = Operation.Define<(int, SpatialResults), int>("overlap", AccessSet.Of(Access.Read(Bodies)), (context, args) =>
        {
            var wanted = Body(args.Item1, 3);
            context.Spatial(Bodies).FindOverlaps(in wanted, 0, 0, args.Item2, Ids[args.Item1]);
            return args.Item2.Count;
        });
    }

    public SimulationWorld World { get; } = new();

    public ComponentStore<SpatialBody> Bodies { get; }

    public EntityId[] Ids { get; }

    /// <summary>Check the target and commit, in one atomic scope.</summary>
    public Operation<(int Index, int Step), CommitResult> Relocate { get; }

    public Operation<(int Index, int Step), WriteStatus> Set { get; }

    /// <summary>A 10 x 10 m area around a body's home.</summary>
    public Operation<(int Index, SpatialResults Results), int> Query { get; }

    public Operation<(int Index, SpatialResults Results), int> Overlap { get; }

    public SpatialStatistics Statistics => World.Execute(
        Operation.Define<int, SpatialStatistics>("stats", AccessSet.Of(Access.Read(Bodies)), (context, _) => context.Spatial(Bodies).Statistics), 0);

    public WorldPosition Home(int index) =>
        new(((index % _side) - (_side / 2)) * Spacing, 0, ((index / _side) - (_side / 2)) * Spacing);

    /// <summary>Steps of 40 to 120 cm around home in a short cycle, with a free heading.</summary>
    public SpatialBody Body(int index, int step)
    {
        var home = Home(index);
        var definition = (index % 20) switch { < 16 => 1, < 18 => 2, 18 => 3, _ => 4 };
        return new SpatialBody(
            new WorldPosition(home.X + (step % 5 * 40) - 80, 0, home.Z + (step % 3 * 60) - 60),
            new Yaw((index * 37) + (step % 8 * 45)),
            new PhysicalDefinitionId(definition));
    }

    private Decision Move(SimContext context, (int Index, int Step) args)
    {
        context.Write(Bodies).Set(Ids[args.Index], Body(args.Index, args.Step));
        return Decision.Commit;
    }

    private static PhysicalCatalog CreateCatalog()
    {
        static PhysicalDefinition Definition(string name, double half, GroundMask mask) => new(name,
        [
            new PhysicalState(name, 1, new LocalBox(new(-half, half), new(0, 1), new(-half, half)), [new RoleGeometry("solid", mask, new(0, 1))]),
        ]);

        return new PhysicalCatalog(
            ["solid"],
            [
                Definition("crate", 0.5, GroundMask.Create(0.25, -2, -2, 4, 4, static (_, _) => true)),
                Definition("ell", 0.75, GroundMask.Create(0.25, -3, -3, 6, 6, static (x, z) => x == 0 || z == 0)),
                Definition("pillars", 1.5, GroundMask.Create(0.5, -3, -3, 6, 6, static (x, z) => x is 0 or 5 && z is 0 or 5)),
                Definition("door", 0.5, GroundMask.Create(0.25, -2, 0, 4, 1, static (_, _) => true)),
            ]);
    }
}

/// <summary>One op is one admitted operation at 10,000 bodies, including admission, caller and commit work.</summary>
[MemoryDiagnoser]
[ShortRunJob]
public class SpatialBenchmarks
{
    private const int Population = 10_000;
    private readonly SpatialResults _results = new(64);
    private Settlement _settlement = null!;
    private int _turn;

    [GlobalSetup]
    public void Setup()
    {
        _settlement = new Settlement(Population);
        for (var i = 0; i < Population * 16; i++)
        {
            Relocate();
        }
    }

    [Benchmark]
    public int LocalQuery() => _settlement.World.Execute(_settlement.Query, (Next(), _results));

    [Benchmark]
    public int OverlapCheck() => _settlement.World.Execute(_settlement.Overlap, (Next(), _results));

    [Benchmark]
    public long Relocate() => _settlement.World.Execute(_settlement.Relocate, (Next(), _turn % 1009)).CommitId;

    [Benchmark]
    public WriteStatus ImmediateMove() => _settlement.World.Execute(_settlement.Set, (Next(), _turn % 1013));

    // A stride coprime to the population: every body, in scattered order.
    private int Next() => (int)((long)++_turn * 7919 % Population);
}

/// <summary>
/// Resource and scaling characterization: bulk initialization, occupancy of the index, candidate counts,
/// retained memory and allocation of warmed movement and queries. Timing is descriptive only.
/// </summary>
internal static class SpatialCharacterization
{
    public static int Run(string[] args)
    {
        var populations = new List<int>();
        string? output = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--population")
            {
                populations.Add(int.Parse(args[i + 1], CultureInfo.InvariantCulture));
            }
            else if (args[i] == "--out")
            {
                output = args[i + 1];
            }
        }

        var report = new
        {
            runtime = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            logicalProcessors = Environment.ProcessorCount,
            cellCentimetres = 400,
            bodySpacingCentimetres = Settlement.Spacing,
            runs = (populations.Count == 0 ? [100_000] : populations).Select(Measure).ToArray(),
        };
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            File.WriteAllText(output, json);
        }

        return 0;
    }

    private static object Measure(int population)
    {
        const int Ticks = 2000, PerTick = 100;
        var emptyBytes = GC.GetTotalMemory(forceFullCollection: true);
        var setupAllocated = GC.GetTotalAllocatedBytes(precise: true);
        var clock = Stopwatch.StartNew();
        var settlement = new Settlement(population);
        var setupSeconds = clock.Elapsed.TotalSeconds;
        setupAllocated = GC.GetTotalAllocatedBytes(precise: true) - setupAllocated;
        var initial = settlement.Statistics;
        var retained = GC.GetTotalMemory(forceFullCollection: true) - emptyBytes;

        var results = new SpatialResults(64);
        var turn = 0;
        long examinedQuery = 0, returnedQuery = 0, examinedOverlap = 0, returnedOverlap = 0;
        int maxExamined = 0, queries = 0;

        void Tick()
        {
            for (var i = 0; i < PerTick; i++)
            {
                var index = (int)((long)++turn * 7919 % population);
                settlement.World.Execute(settlement.Overlap, (index, results));
                examinedOverlap += results.Examined;
                returnedOverlap += results.Count;
                settlement.World.Execute(settlement.Relocate, (index, turn % 1009));
                settlement.World.Execute(settlement.Query, (index, results));
                examinedQuery += results.Examined;
                returnedQuery += results.Count;
                maxExamined = Math.Max(maxExamined, results.Examined);
                queries++;
            }
        }

        // Warmup visits every body several times, so capacities reach their high water.
        for (var i = 0; i < Math.Max(Ticks, population * 8 / PerTick); i++)
        {
            Tick();
        }

        (examinedQuery, returnedQuery, examinedOverlap, returnedOverlap, maxExamined, queries) = (0, 0, 0, 0, 0, 0);
        var collections = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        clock.Restart();
        for (var i = 0; i < Ticks; i++)
        {
            Tick();
        }

        var seconds = clock.Elapsed.TotalSeconds;
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return new
        {
            population,
            setup = new { seconds = setupSeconds, allocatedBytes = setupAllocated, retainedManagedBytes = retained, note = "one atomic setup: entities, store, journal, index" },
            index = initial,
            indexAfterMovement = settlement.Statistics,
            sustained = new
            {
                relocations = Ticks * PerTick,
                overlapChecks = Ticks * PerTick,
                localQueries = queries,
                seconds,
                allocatedBytes = allocated,
                gen0 = GC.CollectionCount(0) - collections.Item1,
                gen1 = GC.CollectionCount(1) - collections.Item2,
                gen2 = GC.CollectionCount(2) - collections.Item3,
                queryExaminedMean = (double)examinedQuery / queries,
                queryReturnedMean = (double)returnedQuery / queries,
                queryExaminedMax = maxExamined,
                overlapBroadPhaseMean = (double)examinedOverlap / queries,
                overlapHitsMean = (double)returnedOverlap / queries,
            },
        };
    }
}
