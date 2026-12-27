using NetTopologySuite.Geometries;

namespace Engine.Navigation.Tests;

public class GeometryTests
{
    private static readonly (int, int)[] Shell = Manifest.Box(0, 0, 3000, 3000);
    private static readonly (int, int)[] Hole = [(2100, 400), (2600, 600), (2400, 1100), (2000, 900)];

    private static NavWorld Scene(out Oracle oracle, int shift = 0)
    {
        (int, int)[] Move((int X, int Z)[] ring) => [.. ring.Select(p => (p.X + shift, p.Z - shift))];
        var manifest = new Manifest().Domain("land", "ground", Move(Shell), Move(Hole))
            .Restrict("ground", 2000 + shift, 2000 - shift, 2300 + shift, 2100 - shift)
            .Material("mud", shift, 1500 - shift, 3000 + shift, 1900 - shift);
        var world = new NavWorld(manifest);
        world.Structure("ell", 800 + shift, 800 - shift, yaw: 120);
        world.Structure("fence", 1100 + shift, 2200 - shift, yaw: 30);
        world.Structure("diagonal", 1500 + shift, 1200 - shift, yaw: 0);
        oracle = new Oracle().Shell(Move(Shell)).Block(Move(Hole))
            .Block(Move(Manifest.Box(2000, 2000, 2300, 2100)))
            .Body(50, [(0, 0), (1, 0), (2, 0), (0, 1), (0, 2)], 800 + shift, 800 - shift, 120, baked: 90)
            .Body(10, [.. Enumerable.Range(0, 60).Select(c => (c, 0))], 1100 + shift, 2200 - shift, 30)
            .Body(100, [(-1, -1), (0, 0)], 1500 + shift, 1200 - shift, 0);
        return world;
    }

    private static List<(double X, double Z)[]> Triangles(NavWorld world)
    {
        world.Find(world.At(100, 100), world.At(2900, 2900));
        var all = new List<(double, double)[]>();
        foreach (var region in world.Navigation.Regions())
        {
            for (var t = 0; t < region.Triangles; t++)
            {
                all.Add([.. Enumerable.Range(t * 3, 3).Select(i => (region.OriginX + region.Vx[i], region.OriginZ + region.Vz[i]))]);
            }
        }

        return all;
    }

    private static void BuildAll(NavWorld world, int shift)
    {
        for (var x = 100; x < 3000; x += 700)
        {
            for (var z = 100; z < 3000; z += 700)
            {
                world.Find(world.At(x + shift, z - shift), world.At(x + shift, z - shift));
            }
        }
    }

    [Test]
    [Arguments(0)]
    [Arguments(2_000_000_000)]
    [Arguments(-1_999_990_000)]
    public async Task Every_mesh_point_keeps_the_clearance_and_no_free_area_is_lost(int shift)
    {
        var world = Scene(out var oracle, shift);
        BuildAll(world, shift);
        var regions = world.Navigation.Regions().ToArray();
        await Assert.That(regions.Count(r => r.Failure is not null)).IsEqualTo(0);

        var least = double.MaxValue;
        var mesh = new List<(double X, double Z)[]>();
        foreach (var region in regions)
        {
            for (var t = 0; t < region.Triangles; t++)
            {
                var v = Enumerable.Range(t * 3, 3).Select(i => (X: region.OriginX + region.Vx[i], Z: region.OriginZ + region.Vz[i])).ToArray();
                mesh.Add(v);
                for (var e = 0; e < 3; e++)
                {
                    least = Math.Min(least, oracle.Sweep(v[e].X, v[e].Z, v[(e + 1) % 3].X, v[(e + 1) % 3].Z));
                }

                least = Math.Min(least, oracle.Clearance(v.Average(p => p.X), v.Average(p => p.Z)));
            }
        }

        // Numeric tolerance: nothing closer than the radius, one centimetre of slack being intended.
        await Assert.That(least).IsGreaterThanOrEqualTo(NavWorld.Radius);

        // Completeness within tolerance, and no point covered twice: a lattice that avoids authored edges.
        int lost = 0, doubled = 0, free = 0;
        for (var x = 17.3; x < 3000; x += 23)
        {
            for (var z = 11.7; z < 3000; z += 23)
            {
                var (px, pz) = (x + shift, z - shift);
                var covering = mesh.Count(t => Within(t, px, pz));
                doubled += covering > 1 ? 1 : 0;
                if (oracle.Clearance(px, pz) > NavWorld.Radius + 2)
                {
                    free++;
                    lost += covering == 0 ? 1 : 0;
                }
            }
        }

        await Assert.That(free).IsGreaterThan(10_000);
        await Assert.That(lost).IsEqualTo(0);
        await Assert.That(doubled).IsEqualTo(0);

        static bool Within((double X, double Z)[] t, double x, double z) => Enumerable.Range(0, 3).All(i =>
            ((t[(i + 1) % 3].X - t[i].X) * (z - t[i].Z)) - ((t[(i + 1) % 3].Z - t[i].Z) * (x - t[i].X)) > 0);
    }

    [Test]
    public async Task Triangles_do_not_share_area()
    {
        var world = Scene(out _);
        BuildAll(world, 0);
        var factory = new GeometryFactory();
        var polygons = Triangles(world).Select(t => factory.CreatePolygon(
            [.. t.Append(t[0]).Select(p => new Coordinate(p.X, p.Z))])).ToArray();
        var total = polygons.Sum(p => p.Area);
        var union = NetTopologySuite.Operation.OverlayNG.OverlayNGRobust.Union((IEnumerable<NetTopologySuite.Geometries.Geometry>)polygons).Area;
        await Assert.That(Math.Abs(total - union)).IsLessThan(total * 1e-6);
    }

    [Test]
    public async Task Routes_stay_in_free_space_along_their_whole_length()
    {
        var world = Scene(out var oracle);
        var random = new Random(64);
        var found = 0;
        var least = double.MaxValue;
        for (var i = 0; i < 80; i++)
        {
            NavPoint Point()
            {
                while (true)
                {
                    int x = random.Next(3000), z = random.Next(3000);
                    if (oracle.Clearance(x, z) > NavWorld.Radius + 2)
                    {
                        return world.At(x, z);
                    }
                }
            }

            var (a, b) = (Point(), Point());
            var (status, query) = world.Find(a, b);
            if (status != RouteStatus.Success)
            {
                continue;
            }

            found++;
            double x0 = a.X, z0 = a.Z;
            foreach (var p in query.Waypoints.ToArray())
            {
                least = Math.Min(least, oracle.Sweep(x0, z0, p.X, p.Z));
                (x0, z0) = (p.X, p.Z);
            }
        }

        await Assert.That(found).IsGreaterThan(70);
        await Assert.That(least).IsGreaterThanOrEqualTo(NavWorld.Radius - 0.01);
    }

    [Test]
    [Arguments(59, false)]
    [Arguments(62, false)]
    [Arguments(64, true)]
    [Arguments(80, true)]
    public async Task A_passage_opens_only_with_room_for_the_clearance_and_its_margin(int width, bool passable)
    {
        // Radius 30: the mesh needs 2 * 31 / cos(pi/16) = 63.2 cm, the documented margin.
        foreach (var at in new[] { 500, 1600 - (width / 2), 1570 })
        {
            var manifest = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 3200, 3200))
                .Restrict("ground", 1000, -100, 1100, at)
                .Restrict("ground", 1000, at + width, 1100, 3300);
            var world = new NavWorld(manifest);
            var status = world.Find(world.At(500, at + 30), world.At(1500, at + 30)).Status;
            await Assert.That(status).IsEqualTo(passable ? RouteStatus.Success : RouteStatus.Unreachable);
        }
    }

    [Test]
    public async Task Corner_contact_is_no_passage()
    {
        // Two shells meeting in one point, and two cells meeting in one point across the only corridor.
        var touching = new Manifest().Domain(
            "land", "ground", Manifest.Polygon(Manifest.Box(0, 0, 1000, 1000)), Manifest.Polygon(Manifest.Box(1000, 1000, 2000, 2000)));
        var world = new NavWorld(touching);
        await Assert.That(world.Find(world.At(500, 500), world.At(1500, 1500)).Status).IsEqualTo(RouteStatus.Unreachable);

        var corridor = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 200, 200));
        world = new NavWorld(corridor, [NavWorld.Walker(radius: 1)]);
        world.Structure("diagonal", 100, 100);
        await Assert.That(world.Find(world.At(150, 50), world.At(50, 150)).Status).IsEqualTo(RouteStatus.Unreachable);
    }

    [Test]
    public async Task Unequally_subdivided_seams_and_region_borders_connect()
    {
        // Shells sharing part of an edge, split differently on each side, across many region borders.
        var manifest = new Manifest().Domain(
            "land", "ground",
            Manifest.Polygon([(0, 0), (1000, 0), (1000, 300), (1000, 700), (1000, 1000), (0, 1000)]),
            Manifest.Polygon([(1000, 250), (2200, 250), (2200, 800), (1000, 800), (1000, 500)]));
        var world = new NavWorld(manifest, options: new NavigationOptions(300));
        world.Structure("crate", 1500, 500);
        var (status, query) = world.Find(world.At(100, 100), world.At(2100, 700));
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        await Assert.That(query.Dependencies.Length).IsGreaterThan(6);
        double x = 100, z = 100;
        var clear = true;
        foreach (var p in query.Waypoints.ToArray())
        {
            clear &= world.Clear(x, z, p.X, p.Z);
            (x, z) = (p.X, p.Z);
        }

        await Assert.That(clear).IsTrue();
    }

    [Test]
    public async Task Geometry_beyond_a_region_still_takes_its_clearance_from_it()
    {
        var manifest = NavWorld.Square();
        var world = new NavWorld(manifest, options: new NavigationOptions(1600));
        world.Structure("crate", 1660, 800); // Its west face is 10 cm past the region border at 1600.
        world.Find(world.At(100, 800), world.At(100, 800));
        await Assert.That(world.Clear(1579, 800, 1579, 800)).IsTrue();
        await Assert.That(world.Clear(1590, 800, 1590, 800)).IsFalse();
        var region = world.Navigation.Regions().Single(r => r.OriginX == 0 && r.OriginZ == 0);
        await Assert.That(region.Locate(1590, 800, 0.5, out _)).IsEqualTo(-1);
    }
}
