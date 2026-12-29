namespace Engine.Navigation.Tests;

/// <summary>
/// A quantized round obstacle whose offset turns by more than one and less than one and a half fillet steps:
/// the buffer then spans it with a single chord, which a 40 cm radius could not keep its clearance from
/// (M063 A01-06). The ring is a tree trunk of the settlement export, as the region builder received it.
/// </summary>
public class OffsetClearanceTests
{
    private static readonly (int X, int Z)[] Trunk =
    [
        (390, 326), (388, 342), (388, 344), (383, 359), (383, 360), (375, 374),
        (374, 376), (364, 388), (363, 389), (351, 399), (349, 400), (335, 408),
        (334, 408), (319, 413), (317, 413), (301, 415), (299, 415), (283, 413),
        (281, 413), (266, 408), (265, 408), (251, 400), (249, 399), (237, 389),
        (236, 388), (226, 376), (225, 374), (217, 360), (217, 359), (212, 344),
        (212, 342), (210, 326), (210, 324), (212, 308), (212, 306), (217, 291),
        (217, 290), (225, 276), (226, 274), (236, 262), (237, 261), (249, 251),
        (251, 250), (265, 242), (266, 242), (281, 237), (283, 237), (299, 235),
        (301, 235), (317, 237), (319, 237), (334, 242), (335, 242), (349, 250),
        (351, 251), (363, 261), (364, 262), (374, 274), (375, 276), (383, 290),
        (383, 291), (388, 306), (388, 308), (390, 324),
    ];

    [Test]
    [Arguments(30)]
    [Arguments(40)]
    public async Task A_route_past_a_round_obstacle_is_derived_at_the_walkers_radius(int radius)
    {
        (int, int)[] hole = [.. Trunk.Select(p => (p.X + 500, p.Z + 300))];
        var manifest = new Manifest().Domain("land", "ground", Manifest.Box(0, 0, 1500, 1500), hole);
        var world = new NavWorld(manifest, [NavWorld.Walker(radius: radius)], options: new NavigationOptions());

        var (status, _) = world.Find(world.At(100, 600), world.At(1400, 600));

        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        world.Prepare();
        var leaves = world.Navigation.Summaries().ToArray();
        await Assert.That(leaves.Count(l => l.Unknown)).IsEqualTo(0);

        // Every edge of the derived mesh, not only its vertices, keeps the radius from the obstacle.
        var oracle = new Oracle().Shell(Manifest.Box(0, 0, 1500, 1500)).Block(hole);
        var least = double.MaxValue;
        foreach (var leaf in leaves)
        {
            var mesh = world.Navigation.Inspect(leaf)!;
            for (var t = 0; t < mesh.Triangles * 3; t++)
            {
                var next = (t / 3 * 3) + ((t + 1) % 3);
                least = Math.Min(least, oracle.Sweep(
                    leaf.Box.MinX + mesh.Vx[t], leaf.Box.MinZ + mesh.Vz[t], leaf.Box.MinX + mesh.Vx[next], leaf.Box.MinZ + mesh.Vz[next]));
            }
        }

        await Assert.That(least).IsGreaterThanOrEqualTo(radius);
    }
}
