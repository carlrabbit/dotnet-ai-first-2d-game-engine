namespace Engine.Navigation.Tests;

[NotInParallel]
public class AllocationTests
{
    /// <summary>Caller thread bytes of the last of several identical rounds.</summary>
    private static long Settled(Action round)
    {
        for (var i = 0; i < 20; i++)
        {
            round();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 20; i++)
        {
            round();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Test]
    public async Task Warm_route_and_reachability_queries_allocate_nothing()
    {
        var manifest = NavWorld.Square().Restrict("ground", 1000, 0, 1100, 2500).Restrict("ground", 2000, 500, 2100, 3000);
        var world = new NavWorld(manifest, options: new NavigationOptions(400));
        world.Structure("crate", 1500, 1500);
        var query = new NavigationQuery();
        var (a, b) = (world.At(100, 100), world.At(2900, 2900));
        var find = Operation.Define<NavigationQuery, RouteStatus>(
            "test.find", world.Navigation.ReadAccess, (context, q) => world.Navigation.Find(context, 0, a, b, q));
        await Assert.That(world.Clock.Execute(find, query)).IsEqualTo(RouteStatus.Success);
        await Assert.That(Settled(() => world.Clock.Execute(find, query))).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Warm_movement_batches_allocate_nothing(bool destinations)
    {
        var world = new NavWorld(NavWorld.Square(20_000), options: new NavigationOptions(3200));
        for (var i = 0; i < 40; i++)
        {
            var actor = world.Actor(200 + (i % 8 * 300), 200 + (i / 8 * 300));
            if (destinations)
            {
                world.Go(actor, world.At(200 + (i % 8 * 300), 19_000));
            }
            else
            {
                world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(actor), 0, 1));
            }
        }

        var step = SimulationDuration.FromMilliseconds(100);
        await Assert.That(Settled(() => world.Clock.AdvanceBy(step))).IsEqualTo(0);
    }
}
