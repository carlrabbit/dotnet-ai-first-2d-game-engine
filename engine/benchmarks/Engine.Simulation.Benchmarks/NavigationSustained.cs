using System.Diagnostics;
using Engine.Navigation;

namespace Engine.Simulation.Benchmarks;

/// <summary>Related searches under one demand scope: warmed repetition, then a working set that moves on.</summary>
internal static class NavigationSustained
{
    public static object Run()
    {
        var world = new NavigationWorkload(60_000, 60_000);
        var crates = world.Crates(60_000, 60_000, 800);
        var demand = world.Hold();
        var query = new NavigationQuery();
        var phases = new List<object>();

        // Each working set is twelve routes of about 100 m; each is repeated for ten rounds, then left behind.
        for (var set = 0; set < 4; set++)
        {
            var origin = 1_000 + (set * 13_000);
            void Round()
            {
                for (var i = 0; i < 12; i++)
                {
                    int x = origin + (i % 4 * 2_100), z = origin + (i / 4 * 2_100);
                    world.Find(world.At(x, z), world.At(x + 7_000, z + 7_300), query);
                }

                demand.Advance();
            }

            var (areas, meshes) = world.Built;
            var bytes = GC.GetTotalAllocatedBytes(precise: true);
            Round();
            var firstBytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            var (_, firstMeshes) = world.Built;
            Round();
            (_, var warmFrom) = world.Built;
            bytes = GC.GetTotalAllocatedBytes(precise: true);
            var clock = Stopwatch.StartNew();
            for (var round = 0; round < 8; round++)
            {
                Round();
            }

            clock.Stop();
            var warmBytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            phases.Add(new
            {
                workingSet = set,
                firstRoundBytes = firstBytes,
                firstRoundMeshes = firstMeshes - meshes,
                warmedSearches = 8 * 12,
                warmedBytes = warmBytes,
                warmedMeshes = world.Built.Meshes - warmFrom,
                warmedMsPerSearch = Math.Round(clock.Elapsed.TotalMilliseconds / 96, 3),
                heldMeshes = demand.Count,
                heldBytes = demand.Bytes,
                capacity = demand.Capacity,
                heapBytes = GC.GetTotalMemory(forceFullCollection: true),
            });
        }

        demand.Reset();
        var released = world.Snapshot;
        demand.TrimExcess();
        return new { crates, phases, released, heapAfterRelease = GC.GetTotalMemory(forceFullCollection: true) };
    }

    /// <summary>A 200 m square with crates and one link up, alone or among many links the route never nears.</summary>
    public static object Irrelevant()
    {
        return new[] { 0, 100, 1_000 }.Select(count =>
        {
            var world = new NavigationWorkload(40_000, 40_000, scene: new NavigationScene { Roof = true, Irrelevant = count });
            world.Crates(12_000, 12_000, 1_000);
            var query = new NavigationQuery();
            var (areas, meshes) = world.Built;
            var bytes = GC.GetTotalAllocatedBytes(precise: true);
            var status = world.Find(world.At(1_100, 1_300), world.At(9_100, 7_300), query);
            bytes = GC.GetTotalAllocatedBytes(precise: true) - bytes;
            var again = GC.GetTotalAllocatedBytes(precise: true);
            world.Find(world.At(1_100, 1_300), world.At(9_100, 7_300), query);
            again = GC.GetTotalAllocatedBytes(precise: true) - again;
            var shortcut = new NavigationQuery();
            var over = world.Find(world.At(1_100, 1_300), new NavPoint(world.Roof, 700, 700), shortcut);
            return new
            {
                irrelevant = count,
                status = status.ToString(),
                coldBytes = bytes,
                repeatBytes = again,
                query.Expanded,
                areasBuilt = world.Built.Areas - areas,
                meshesBuilt = world.Built.Meshes - meshes,
                shortcut = over.ToString(),
                statistics = world.Snapshot,
            };
        }).ToArray();
    }
}
