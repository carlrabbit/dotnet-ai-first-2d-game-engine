namespace Engine.Navigation.Tests;

/// <summary>
/// The partition is an implementation of one free space: however finely it is cut, reachability is that of the
/// unsplit reference, and it follows the present geometry, not its history.
/// </summary>
public class PartitionTests
{
    private const int Whole = int.MaxValue;

    private static Manifest Scattered(int seed, out (int X, int Z, float Yaw)[] fences)
    {
        var random = new Random(seed);
        var manifest = new Manifest().Domain(
            "land", "ground", Manifest.Box(0, 0, 4000, 4000), Manifest.Box(2600, 2500, 3100, 3300));
        for (var i = 0; i < 6; i++)
        {
            int x = random.Next(100, 3600), z = random.Next(100, 3600);
            manifest.Restrict("ground", x, z, x + random.Next(40, 500), z + 40);
        }

        fences = [.. Enumerable.Range(0, 30).Select(_ => (random.Next(200, 3800), random.Next(200, 3800), (float)random.Next(360)))];
        return manifest;
    }

    private static NavWorld Build(int complexity, int seed, out EntityId[] placed)
    {
        var world = new NavWorld(Scattered(seed, out var fences), options: new NavigationOptions(complexity));
        placed = [.. fences.Select(f => world.Structure("fence", f.X, f.Z, f.Yaw))];
        return world;
    }

    private static (NavPoint, NavPoint)[] Pairs(NavWorld world, int seed, int count)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ =>
            (world.At(random.Next(4000), random.Next(4000)), world.At(random.Next(4000), random.Next(4000))))];
    }

    private static string Shape(NavWorld world) => string.Join(';', world.Navigation.Summaries()
        .Select(s => $"{s.Box.MinX},{s.Box.MinZ},{s.Box.MaxX},{s.Box.MaxZ}:{s.Components.Length}").Order(StringComparer.Ordinal));

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task Fine_partitions_answer_like_the_unsplit_reference(int seed)
    {
        var (whole, fine) = (Build(Whole, seed, out _), Build(NavWorld.Small, seed, out _));
        fine.Prepare();
        await Assert.That(fine.Navigation.Statistics.Summaries).IsGreaterThan(20);

        var statuses = new List<RouteStatus>();
        var (longer, clear) = (0, true);
        foreach (var (a, b) in Pairs(whole, seed * 7, 150))
        {
            var (from, to) = (fine.At(a.X, a.Z), fine.At(b.X, b.Z));
            var (expected, direct) = whole.Find(a, b);
            var (actual, pieced) = fine.Find(from, to);
            await Assert.That(actual).IsEqualTo(expected);
            statuses.Add(actual);
            if (actual != RouteStatus.Success)
            {
                continue;
            }

            double x = a.X, z = a.Z;
            foreach (var p in pieced.Waypoints.ToArray())
            {
                clear &= fine.Clear(x, z, p.X, p.Z);
                (x, z) = (p.X, p.Z);
            }

            longer += NavWorld.Length(a, pieced.Waypoints) > (NavWorld.Length(a, direct.Waypoints) * 1.25) + 100 ? 1 : 0;
        }

        await Assert.That(whole.Navigation.Statistics.Summaries).IsEqualTo(1);
        await Assert.That(clear).IsTrue();
        await Assert.That(statuses.Count(s => s == RouteStatus.Success)).IsGreaterThan(50);

        // The corridor is chosen on estimates; few routes may come out noticeably longer.
        await Assert.That(longer).IsLessThanOrEqualTo(statuses.Count / 10);
    }

    [Test]
    public async Task The_shape_after_changes_is_that_of_a_fresh_partition()
    {
        var changed = Build(NavWorld.Small, 5, out var placed);
        changed.Prepare();
        var random = new Random(11);
        for (var round = 0; round < 6; round++)
        {
            var extra = changed.Structure("crate", random.Next(200, 3800), random.Next(200, 3800));
            changed.Prepare();
            changed.Edit(c =>
            {
                c.DestroyEntity(extra);
                return true;
            });
            changed.Prepare();
        }

        foreach (var id in placed.Take(20))
        {
            changed.Edit(c =>
            {
                c.DestroyEntity(id);
                return true;
            });
        }

        changed.Prepare();

        var fresh = Build(NavWorld.Small, 5, out var again);
        foreach (var id in again.Take(20))
        {
            fresh.Edit(c =>
            {
                c.DestroyEntity(id);
                return true;
            });
        }

        fresh.Prepare();
        await Assert.That(Shape(changed)).IsEqualTo(Shape(fresh));
        await Assert.That(changed.Navigation.Statistics.Nodes).IsEqualTo(fresh.Navigation.Statistics.Nodes);
        await Assert.That(changed.Navigation.Statistics.Joins).IsGreaterThan(0);
        await Assert.That(changed.Navigation.Statistics.StrategicBytes).IsEqualTo(fresh.Navigation.Statistics.StrategicBytes);
    }

    [Test]
    public async Task A_thin_diagonal_barrier_across_many_leaves_separates_and_a_gap_joins()
    {
        // Fences 6 m long turned 45 degrees, end to end from one corner to the other.
        var world = new NavWorld(NavWorld.Square());
        var step = (int)(600 * Math.Sqrt(0.5)) - 10;
        var links = Enumerable.Range(-1, 9).Select(i => world.Structure("fence", i * step, i * step, yaw: -45)).ToArray();
        world.Prepare();
        var (a, b) = (world.At(2500, 500), world.At(500, 2500));
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);
        world.Edit(c =>
        {
            c.DestroyEntity(links[4]);
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task A_gate_is_open_to_one_clearance_and_shut_to_another()
    {
        var manifest = NavWorld.Square()
            .Restrict("ground", 1500, 0, 1600, 1400)
            .Restrict("ground", 1500, 1500, 1600, 3000);
        var world = new NavWorld(manifest, [NavWorld.Walker(), NavWorld.Walker("wide", radius: 60)]);
        var (a, b) = (world.At(500, 500), world.At(2500, 500));
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(a, b, "wide").Status).IsEqualTo(RouteStatus.Unreachable);
    }

    [Test]
    public async Task A_repeated_unreachable_question_is_answered_without_searching_again()
    {
        var manifest = NavWorld.Square().Restrict("ground", 1500, 0, 1600, 3000);
        var world = new NavWorld(manifest);
        var (a, b) = (world.At(500, 500), world.At(2500, 500));
        var first = world.Find(a, b);
        var again = world.Find(a, b);
        var reverse = world.Find(b, a);
        await Assert.That(first.Status).IsEqualTo(RouteStatus.Unreachable);
        await Assert.That(first.Query.Expanded).IsGreaterThan(0);
        await Assert.That(again.Status).IsEqualTo(RouteStatus.Unreachable);
        await Assert.That(again.Query.Expanded).IsEqualTo(0);
        await Assert.That(reverse.Query.Expanded).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(0);

        // Any change forgets the answer.
        world.Structure("crate", 300, 2800);
        await Assert.That(world.Find(a, b).Query.Expanded).IsGreaterThan(0);
    }

    [Test]
    public async Task A_leaf_that_cannot_be_derived_is_unknown_not_empty()
    {
        // One gate, at z 1450, through a wall.
        var manifest = NavWorld.Square()
            .Restrict("ground", 1400, 0, 1700, 1300)
            .Restrict("ground", 1400, 1600, 1700, 3000);
        var world = new NavWorld(manifest);
        var (a, b) = (world.At(300, 1450), world.At(2700, 1450));
        world.Navigation.Fault = (box, detail) => !detail && box.MinX <= 1550 && box.MaxX > 1550;
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unavailable);
        await Assert.That(world.Navigation.Statistics.Failed).IsGreaterThan(0);

        world.Navigation.Fault = null;
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unavailable);
        world.Navigation.Trim();
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task A_failed_mesh_is_routed_around()
    {
        var world = new NavWorld(NavWorld.Square());
        for (var i = 0; i < 6; i++)
        {
            world.Structure("crate", 1500, 1300 + (i * 80));
        }

        world.Prepare();

        // Routes from a fixed place to many others, until one needs a mesh it can do without.
        var from = world.At(1200, 1500);
        var rerouted = 0;
        var needed = 0;
        for (var z = 900; z <= 2100; z += 50)
        {
            var to = world.At(1800, z);
            var meshed = new List<Box>();
            world.Navigation.Trim();
            world.Navigation.Fault = (box, detail) =>
            {
                if (detail)
                {
                    meshed.Add(box);
                }

                return false;
            };
            await Assert.That(world.Find(from, to).Status).IsEqualTo(RouteStatus.Success);
            foreach (var leaf in meshed.ToArray())
            {
                needed++;
                world.Navigation.Trim();
                world.Navigation.Fault = (box, detail) => detail && box == leaf;
                var status = world.Find(from, to).Status;
                await Assert.That(status).IsNotEqualTo(RouteStatus.Unreachable);
                rerouted += status == RouteStatus.Success ? 1 : 0;
            }
        }

        await Assert.That(needed).IsGreaterThan(0);
        await Assert.That(rerouted).IsGreaterThan(0);
    }

    [Test]
    public async Task Without_another_way_a_failed_mesh_is_unavailable_not_unreachable()
    {
        var world = new NavWorld(NavWorld.Square());
        world.Structure("crate", 1500, 1500);
        world.Navigation.Fault = (_, detail) => detail;
        await Assert.That(world.Find(world.At(1500, 1300), world.At(1500, 1700)).Status).IsEqualTo(RouteStatus.Unavailable);
    }

    [Test]
    public async Task An_open_domain_is_one_leaf_however_large_and_the_route_one_segment()
    {
        var manifest = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 2_900_000, 2_100_000));
        var world = new NavWorld(manifest, options: new NavigationOptions());
        var (status, query) = world.Find(world.At(1000, 1000), world.At(2_800_000, 2_000_000));
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        await Assert.That(query.Waypoints.Length).IsEqualTo(1);
        await Assert.That(world.Navigation.Statistics.Nodes).IsEqualTo(1);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(0);
    }

    [Test]
    public async Task The_corridor_refined_leg_by_leg_is_the_full_route()
    {
        var world = Build(NavWorld.Small, 2, out _);
        foreach (var (a, b) in Pairs(world, 99, 40))
        {
            var (status, full) = world.Find(a, b);
            var corridor = new NavigationCorridor();
            var query = new NavigationQuery();
            var planned = world.Edit(c => world.Navigation.Plan(c, 0, a, b, query, corridor));
            await Assert.That(planned).IsEqualTo(status);
            if (status != RouteStatus.Success)
            {
                continue;
            }

            var points = new List<RouteWaypoint>();
            for (var i = 0; i < corridor.Legs.Length; i++)
            {
                var leg = i;
                await Assert.That(world.Edit(c => world.Navigation.Refine(c, 0, corridor, leg, query))).IsTrue();
                points.AddRange(query.Waypoints.ToArray());

                // Both sides of a crossing use the same point.
                if (i > 0 && corridor.Legs[i - 1].Connection < 0)
                {
                    await Assert.That((corridor.Legs[i].FromX, corridor.Legs[i].FromZ))
                        .IsEqualTo((corridor.Legs[i - 1].ToX, corridor.Legs[i - 1].ToZ));
                }
            }

            var length = NavWorld.Length(a, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(points));
            await Assert.That(Math.Abs(length - NavWorld.Length(a, full.Waypoints))).IsLessThan(0.01);
        }
    }

    [Test]
    public async Task Endpoints_are_judged_by_the_clearance_not_by_the_leaf()
    {
        var manifest = NavWorld.Square().Restrict("ground", 1500, 1000, 1600, 2000);
        var world = new NavWorld(manifest);
        var far = world.At(200, 1500);

        // The wall's west face is at 1500, on the first split of the square.
        await Assert.That(world.Find(far, world.At(1470, 1500)).Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(world.At(1470, 1500), far).Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(far, world.At(1471, 1500)).Status).IsEqualTo(RouteStatus.InvalidGoal);
        await Assert.That(world.Find(world.At(1471, 1500), far).Status).IsEqualTo(RouteStatus.InvalidStart);
    }

    [Test]
    public async Task A_held_route_is_judged_across_a_split_and_the_join_that_follows()
    {
        var world = new NavWorld(NavWorld.Square(6000), options: new NavigationOptions(16));
        var (near, far) = (world.Find(world.At(100, 100), world.At(600, 100)), world.Find(world.At(5400, 5900), world.At(5900, 5900)));
        bool Current(NavigationQuery query) => world.Edit(c => world.Navigation.IsCurrent(c, 0, query.Dependencies));
        await Assert.That(world.Navigation.Statistics.Nodes).IsEqualTo(1);

        // Enough crates in one corner to split the single leaf both routes were found in.
        var crates = Enumerable.Range(0, 6).Select(i => world.Structure("crate", 5000 + (i * 150), 5000)).ToArray();
        await Assert.That(Current(near.Query)).IsFalse();
        var held = world.Find(world.At(100, 100), world.At(600, 100)).Query;
        await Assert.That(world.Navigation.Statistics.Splits).IsGreaterThan(0);
        await Assert.That(Current(held)).IsTrue();

        foreach (var crate in crates)
        {
            world.Edit(c =>
            {
                c.DestroyEntity(crate);
                return true;
            });
        }

        // Until the partition is visited again the leaf the route lies in is the one it was found in.
        await Assert.That(Current(held)).IsTrue();
        world.Prepare();
        await Assert.That(world.Navigation.Statistics.Joins).IsGreaterThan(0);
        await Assert.That(world.Navigation.Statistics.Nodes).IsEqualTo(1);
        await Assert.That(Current(held)).IsFalse();
        await Assert.That(Current(far.Query)).IsFalse();
    }

    [Test]
    public async Task A_cluster_in_a_large_empty_domain_is_still_cut_up()
    {
        var manifest = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 2_900_000, 2_100_000));
        var world = new NavWorld(manifest, options: new NavigationOptions());
        for (var x = 1000; x < 9000; x += 800)
        {
            for (var z = 1000; z < 9000; z += 800)
            {
                world.Structure("crate", x, z);
            }
        }

        world.Prepare();

        // A hundred crates at four each, 32 to a leaf.
        var leaves = world.Navigation.Summaries().ToArray();
        await Assert.That(leaves.Max(s => s.Walls.Length)).IsLessThan(400);
        await Assert.That(leaves.Length).IsBetween(12, 200);
    }

    [Test]
    public async Task A_directed_shortcut_through_a_wall_is_one_way_across_many_leaves()
    {
        var manifest = NavWorld.Square()
            .Restrict("ground", 1500, 0, 1600, 3000)
            .Connect("hop", "ground", (1400, 500), "ground", (1700, 500));
        var world = new NavWorld(manifest, [NavWorld.Walker(connections: "hop")]);
        for (var i = 0; i < 8; i++)
        {
            world.Structure("crate", 300 + (i * 120), 2000);
        }

        var (a, b) = (world.At(300, 2500), world.At(2500, 2500));
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(b, a).Status).IsEqualTo(RouteStatus.Unreachable);
    }
}
