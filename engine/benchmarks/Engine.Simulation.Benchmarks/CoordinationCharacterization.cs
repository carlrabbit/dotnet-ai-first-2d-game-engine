using System.Diagnostics;
using System.Text.Json;
using Engine.Gameplay.Examples;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// Matched cases of the integrated settlement, then churn on one world. Counts are exact and repeatable; wall
/// time and allocation are this machine's.
/// </summary>
internal static class CoordinationCharacterization
{
    private sealed record Row(
        string Case, int Clones, int Seconds, long Meals, long Evaluations, long Accepted, long Refused, long Invalidated,
        long Steps, long Unaccounted, long Claimed, long Shortfall, int Planning,
        double Milliseconds, long AllocatedBytes, long BytesPerMovementPeriod, int Gen0, int Gen2);

    private sealed record Cycle(
        int Index, long Meals, long Evaluations, long Claimed, int PeakClaimed, long AllocatedBytes, long RetainedBytes);

    public static int Run(string[] args)
    {
        _ = Case("warm", new DecisionOptions { Claims = true, Collisions = true, Locomotion = "searching" }, 8, 30);
        List<Row> rows =
        [
            Case("free, passing", new(), 8, 150),
            Case("claims, passing", new() { Claims = true }, 8, 150),
            Case("free, solid, direct", new() { Collisions = true }, 8, 150),
            Case("claims, solid, direct", new() { Claims = true, Collisions = true }, 8, 150),
            Case("claims, solid, sampling", new() { Claims = true, Collisions = true, Locomotion = "sampling" }, 8, 150),
            Case("claims, solid, searching", new() { Claims = true, Collisions = true, Locomotion = "searching" }, 8, 150),
            Case("diagnostic: solid, one point", new() { Collisions = true, PointTargets = true }, 8, 150),
            Case("free, scarce", new(), 8, 150, scarce: true),
            Case("claims, scarce", new() { Claims = true }, 8, 150, scarce: true),
            Case("claims, staged, searching", new() { Claims = true, Staged = true, Leases = 4, Collisions = true, Locomotion = "searching" }, 8, 150),
            Case("free, cohort", new(), 100, 600),
            Case("claims, cohort", new() { Claims = true, Stoves = 4 }, 100, 600),
        ];
        var cycles = Churn();
        foreach (var row in rows)
        {
            Console.WriteLine(row);
        }

        foreach (var cycle in cycles)
        {
            Console.WriteLine(cycle);
        }

        if (args is ["--out", var path])
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(new { rows, cycles }, new JsonSerializerOptions { WriteIndented = true }));
        }

        return rows.TrueForAll(r => r.Unaccounted == 0) ? 0 : 1;
    }

    private static Row Case(string name, DecisionOptions options, int clones, int seconds, bool scarce = false)
    {
        var scale = Math.Max(1, clones / 8);
        var settlement = scarce
            ? new DecisionSettlement(options, clones, grain: 4, water: 2, meals: 3)
            : new DecisionSettlement(options, clones, survivors: 3 * scale, grain: 24 * scale, water: 12 * scale, meals: 6 * scale);
        var (gen0, gen2) = (GC.CollectionCount(0), GC.CollectionCount(2));
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < seconds; i++)
        {
            settlement.World.Run(1);
        }

        watch.Stop();
        allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        var c = settlement.World.Counters;
        return new Row(
            name, clones, seconds, c.Meals, c.Evaluations, c.Accepted, c.Refused, c.Invalidated, c.StepsStarted,
            settlement.Unaccounted().Sum(Math.Abs), settlement.Claimed(), settlement.Shortfall(), settlement.Planning(),
            watch.Elapsed.TotalMilliseconds, allocated, allocated / (seconds * 10),
            GC.CollectionCount(0) - gen0, GC.CollectionCount(2) - gen2);
    }

    private static List<Cycle> Churn()
    {
        var settlement = new DecisionSettlement(new() { Claims = true, Collisions = true, Locomotion = "searching" });
        var cycles = new List<Cycle>();
        for (var cycle = 0; cycle < 12; cycle++)
        {
            var allocated = GC.GetTotalAllocatedBytes(precise: true);
            if (cycle > 0)
            {
                settlement.Restock(grain: 12, water: 6, meals: 4);
            }

            var peak = 0L;
            // Long enough for everyone to grow hungry again.
            for (var i = 0; i < 500; i++)
            {
                settlement.World.Run(1);
                peak = Math.Max(peak, settlement.Claimed());
            }

            var c = settlement.World.Counters;
            allocated = GC.GetTotalAllocatedBytes(precise: true) - allocated;
            cycles.Add(new(cycle, c.Meals, c.Evaluations, settlement.Claimed(), (int)peak, allocated, GC.GetTotalMemory(true)));
        }

        return cycles;
    }
}
