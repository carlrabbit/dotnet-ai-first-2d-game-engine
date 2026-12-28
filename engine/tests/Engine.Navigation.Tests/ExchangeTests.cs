namespace Engine.Navigation.Tests;

public class ExchangeTests
{
    private static readonly (int, int)[] Shell = Manifest.Box(0, 0, 1000, 1000);

    private static string Code(Func<object> load)
    {
        try
        {
            load();
            return "loaded";
        }
        catch (SimulationException exception)
        {
            return exception.Code;
        }
    }

    [Test]
    public async Task A_polygon_with_holes_loads_with_normalized_winding()
    {
        var hole = Manifest.Box(100, 100, 200, 200);
        var content = new Manifest().Domain("land", "ground", Shell.Reverse().ToArray(), hole).Load();
        var domain = content.NavigationDomains.Single();
        static long Area(IReadOnlyList<TerrainPoint> ring) =>
            ring.Select((p, i) => ((long)p.X * ring[(i + 1) % ring.Count].Z) - ((long)ring[(i + 1) % ring.Count].X * p.Z)).Sum();
        await Assert.That(content.Version).IsEqualTo(2);
        await Assert.That(Area(domain.Polygons[0].Outer)).IsGreaterThan(0);
        await Assert.That(Area(domain.Polygons[0].Holes[0])).IsLessThan(0);
    }

    [Test]
    public async Task Malformed_geometry_refuses_the_whole_manifest()
    {
        var bow = new (int, int)[] { (0, 0), (100, 100), (100, 0), (0, 100) };
        var cases = new Dictionary<string, Manifest>
        {
            ["crossing"] = new Manifest().Domain("a", "ground", bow),
            ["two vertices"] = new Manifest().Domain("a", "ground", [(0, 0), (1, 1)]),
            ["collinear"] = new Manifest().Domain("a", "ground", [(0, 0), (1, 1), (2, 2)]),
            ["closed"] = new Manifest().Domain("a", "ground", [(0, 0), (9, 0), (9, 9), (0, 0)]),
            ["zero edge"] = new Manifest().Domain("a", "ground", [(0, 0), (9, 0), (9, 0), (9, 9)]),
            ["spike"] = new Manifest().Domain("a", "ground", [(0, 0), (10, 0), (5, 0), (5, 9)]),
            ["pinched"] = new Manifest().Domain("a", "ground", [(0, 0), (10, 0), (5, 5), (10, 10), (0, 10), (5, 5)]),
            ["hole outside"] = new Manifest().Domain("a", "ground", Shell, Manifest.Box(2000, 0, 2100, 100)),
            ["hole touching shell"] = new Manifest().Domain("a", "ground", Shell, Manifest.Box(0, 100, 100, 200)),
            ["hole crossing shell"] = new Manifest().Domain("a", "ground", Shell, Manifest.Box(900, 100, 1100, 200)),
            ["holes touching"] = new Manifest().Domain("a", "ground", Shell, Manifest.Box(100, 100, 200, 200), Manifest.Box(200, 200, 300, 300)),
            ["holes nested"] = new Manifest().Domain("a", "ground", Shell, Manifest.Box(100, 100, 500, 500), Manifest.Box(200, 200, 300, 300)),
            ["foreign context"] = new Manifest().Domain("a", "roof", Shell),
            ["duplicate id"] = new Manifest().Domain("a", "ground", Shell).Domain("a", "ground", Shell),
            ["no polygon"] = new Manifest().Domain("a", "ground", Array.Empty<object>()),
        };
        var accepted = cases.Where(c => Code(() => c.Value.Load()) != "terrain.invalid").Select(c => c.Key).ToArray();
        await Assert.That(string.Join(", ", accepted)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Version_three_keeps_the_navigation_facts_of_version_two()
    {
        var manifest = new Manifest().Domain("land", "ground", Shell, Manifest.Box(100, 100, 200, 200));
        var two = manifest.Load();
        var three = manifest.Load(3);
        await Assert.That(three.Version).IsEqualTo(3);
        await Assert.That(three.NavigationDomains.Single().Polygons[0].Outer.SequenceEqual(two.NavigationDomains.Single().Polygons[0].Outer)).IsTrue();
        await Assert.That(three.NavigationDomains.Single().Polygons[0].Holes[0].SequenceEqual(two.NavigationDomains.Single().Polygons[0].Holes[0])).IsTrue();
    }

    [Test]
    public async Task Version_one_keeps_its_facts_and_offers_no_walkability()
    {
        var manifest = new Manifest().Material("road", 0, 0, 1000, 100).Domain("land", "ground", Shell);
        var world = new NavWorld(manifest, content: manifest.Load(1));
        await Assert.That(world.Content.NavigationDomains.Count).IsEqualTo(0);
        await Assert.That(world.Content.TryGetMaterial(world.Ground, 10, 10, out var material) && material == "road").IsTrue();
        await Assert.That(world.Find(world.At(100, 50), world.At(500, 50)).Status).IsEqualTo(RouteStatus.NoDomain);
    }

    [Test]
    public async Task Domains_grant_nothing_outside_their_own_context_or_profile()
    {
        var manifest = new Manifest().Context("roof")
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Domain("air", "ground", Manifest.Box(800, 0, 3000, 1000))
            .Domain("deck", "roof", Manifest.Box(0, 0, 3000, 1000));
        var flyer = NavWorld.Walker("flyer") with { Domains = ["land", "air"] };
        var world = new NavWorld(manifest, [NavWorld.Walker(), flyer]);
        await Assert.That(world.Find(world.At(100, 500), world.At(2000, 500)).Status).IsEqualTo(RouteStatus.InvalidGoal);
        await Assert.That(world.Find(world.At(100, 500), world.At(2000, 500), "flyer").Status).IsEqualTo(RouteStatus.Success);
        await Assert.That(world.Find(world.At(100, 500), world.At(500, 500, "roof")).Status).IsEqualTo(RouteStatus.NoDomain);
    }
}
