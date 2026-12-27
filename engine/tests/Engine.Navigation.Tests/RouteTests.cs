namespace Engine.Navigation.Tests;

public class RouteTests
{
    [Test]
    public async Task Clearance_classes_get_their_own_routes()
    {
        var manifest = NavWorld.Square().Restrict("ground", 1000, 0, 1100, 1000).Restrict("ground", 1000, 1100, 1100, 2500);
        var world = new NavWorld(manifest, [NavWorld.Walker(), NavWorld.Walker("wide", 80)]);
        var (a, b) = (world.At(500, 1050), world.At(1600, 1050));
        var (narrow, direct) = world.Find(a, b);
        var (wide, around) = world.Find(a, b, "wide");
        await Assert.That(narrow == RouteStatus.Success && wide == RouteStatus.Success).IsTrue();
        await Assert.That(NavWorld.Length(a, direct.Waypoints)).IsLessThan(1101);
        await Assert.That(NavWorld.Length(a, around.Waypoints)).IsGreaterThan(3000);
    }

    [Test]
    public async Task Connections_are_directed_and_permitted_per_profile()
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("top", "roof", Manifest.Box(0, 0, 1000, 1000))
            .Connect("up", "ground", (900, 500), "roof", (100, 500));
        var climber = NavWorld.Walker("climber", connections: "up") with { Domains = ["land", "top"] };
        var grounded = NavWorld.Walker("grounded") with { Domains = ["land", "top"] };
        var world = new NavWorld(manifest, [climber, grounded], policies: [NavWorld.Walk(profile: "climber")]);
        var (low, high) = (world.At(100, 100), world.At(800, 800, "roof"));
        var (status, query) = world.Find(low, high, "climber");
        var link = query.Waypoints.ToArray().Where(p => p.Connection >= 0).ToArray();
        var exit = query.Waypoints.ToArray().SkipWhile(p => p.Connection < 0).Skip(1).First();
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        await Assert.That(link.Length == 1 && link[0].X == 900 && exit.X == 100 && exit.Context == high.Context).IsTrue();
        await Assert.That(world.Find(high, low, "climber").Status).IsEqualTo(RouteStatus.Unreachable);
        await Assert.That(world.Find(low, high, "grounded").Status).IsEqualTo(RouteStatus.Unreachable);
    }

    [Test]
    public async Task Invalid_ends_are_reported_and_never_snapped()
    {
        var world = new NavWorld(NavWorld.Square());
        world.Structure("crate", 1500, 1500);
        var good = world.At(100, 100);
        foreach (var bad in new[] { world.At(10, 100), world.At(1500, 1500), world.At(1575, 1500), world.At(-500, -500) })
        {
            await Assert.That(world.Find(bad, good).Status).IsEqualTo(RouteStatus.InvalidStart);
            await Assert.That(world.Find(good, bad).Status).IsEqualTo(RouteStatus.InvalidGoal);
        }

        // Exactly at the clearance is inside free space although the mesh ends a centimetre earlier.
        await Assert.That(world.Find(world.At(30, 100), good).Status).IsEqualTo(RouteStatus.Success);
    }

    private static Manifest Roads()
    {
        // A short way through mud, and a paved detour over the top.
        return NavWorld.Square()
            .Restrict("ground", 1400, 300, 1600, 1300)
            .Restrict("ground", 1400, 1700, 1600, 3000)
            .Material("mud", 1200, 1300, 1800, 1700)
            .Material("road", 0, 0, 3000, 300);
    }

    [Test]
    [Arguments(1.0, false)]
    [Arguments(8.0, true)]
    public async Task A_longer_way_wins_when_its_ground_is_cheap_enough(double mud, bool detours)
    {
        var profile = NavWorld.Walker() with { MaterialCosts = new Dictionary<string, double> { ["mud"] = mud } };
        var world = new NavWorld(Roads(), [profile]);
        var (a, b) = (world.At(1000, 1500), world.At(2000, 1500));
        var (status, query) = world.Find(a, b);
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        await Assert.That(query.Waypoints.ToArray().Any(p => p.Z < 300)).IsEqualTo(detours);
        await Assert.That(NavWorld.Length(a, query.Waypoints) > 2000).IsEqualTo(detours);
    }

    [Test]
    public async Task Reachability_agrees_with_route_existence_and_no_entity_takes_part()
    {
        var manifest = NavWorld.Square().Restrict("ground", 1000, 0, 1100, 3000);
        var world = new NavWorld(manifest);
        var query = new NavigationQuery();
        var profile = world.Navigation.ProfileIndex("walker");
        var left = world.Edit(c => world.Navigation.Find(c, profile, world.At(100, 100), world.At(900, 2900), query));
        var expanded = query.Expanded;
        var across = world.Edit(c => world.Navigation.Find(c, profile, world.At(100, 100), world.At(2000, 100), query));
        await Assert.That(left).IsEqualTo(RouteStatus.Success);
        await Assert.That(expanded).IsGreaterThan(0);
        await Assert.That(across).IsEqualTo(RouteStatus.Unreachable);
        await Assert.That(query.Waypoints.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Open_ground_is_crossed_nearly_straight_from_and_to_any_side_or_corner()
    {
        var world = new NavWorld(NavWorld.Square(6400), options: new NavigationOptions(NavWorld.Small));

        // Lattice points lie on region borders, region corners and the diagonals of open regions.
        int[] lattice = [400, 800, 1600, 2000, 3200, 4000, 4800, 6000];
        var random = new Random(3);
        var worst = 1.0;
        for (var i = 0; i < 400; i++)
        {
            int Pick() => lattice[random.Next(lattice.Length)];
            var (a, b) = (world.At(Pick(), Pick()), world.At(Pick(), Pick()));
            if (i % 2 == 0)
            {
                (a, b) = (world.At(a.X, a.X), world.At(a.X, b.Z)); // Start on a diagonal, go straight.
            }

            var straight = Math.Sqrt(Math.Pow(a.X - (double)b.X, 2) + Math.Pow(a.Z - (double)b.Z, 2));
            var (status, query) = world.Find(a, b);
            await Assert.That(status).IsEqualTo(RouteStatus.Success);
            if (straight > 0)
            {
                worst = Math.Max(worst, NavWorld.Length(a, query.Waypoints) / straight);
            }
        }

        // Portal middles steer the corridor, so the pulled route may be slightly longer than the line.
        await Assert.That(worst).IsLessThan(1.1);
    }
}
