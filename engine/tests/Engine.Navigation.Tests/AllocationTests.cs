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
    [Arguments(false)]
    [Arguments(true)]
    public async Task Warm_reachability_and_retained_routes_allocate_nothing(bool full)
    {
        var manifest = NavWorld.Square().Restrict("ground", 1000, 0, 1100, 2500).Restrict("ground", 2000, 500, 2100, 3000);
        // A full route through obstructed leaves needs their meshes: without holding or retaining them it
        // derives them again. The corridor, which answers reachability, needs none.
        var world = new NavWorld(manifest, options: new NavigationOptions(NavWorld.Small, RetainedDetailBytes: full ? 1 << 20 : 0));
        world.Structure("crate", 1500, 1500);
        var query = new NavigationQuery();
        var corridor = new NavigationCorridor();
        var (a, b) = (world.At(100, 100), world.At(2900, 2900));
        var find = Operation.Define<NavigationQuery, RouteStatus>(
            "test.find", world.Navigation.ReadAccess,
            (context, q) => full ? world.Navigation.Find(context, 0, a, b, q) : world.Navigation.Plan(context, 0, a, b, q, corridor));
        await Assert.That(world.Clock.Execute(find, query)).IsEqualTo(RouteStatus.Success);
        await Assert.That(Settled(() => world.Clock.Execute(find, query))).IsEqualTo(0);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Warm_movement_batches_allocate_nothing(bool destinations)
    {
        var world = new NavWorld(NavWorld.Square(20_000), options: new NavigationOptions());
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

    [Test]
    public async Task Warm_local_searching_against_standing_bodies_allocates_nothing()
    {
        var world = new NavWorld(
            NavWorld.Square(),
            policies: [NavWorld.Walk("searching") with { Locomotion = "searching" }],
            movement: new MovementOptions { Locomotions = [new SearchingLocomotion("searching", Locomotion.Direct)] });
        for (var i = 0; i < 8; i++)
        {
            // Shut in on the far side, so each keeps searching.
            var z = 200 + (i * 300);
            world.Actor(700, z);
            world.Actor(700, z + 62);
            world.Actor(700, z - 62);
            world.Go(world.Actor(636, z), world.At(1200, z), "searching");
        }

        var step = SimulationDuration.FromMilliseconds(100);
        var round = () => world.Clock.AdvanceBy(step);
        var before = world.Movement.LocomotionStatistics.Searches;
        // The search grid and the crowd buffers reach their sizes while the queue settles.
        for (var i = 0; i < 100; i++)
        {
            round();
        }

        var bytes = Settled(() => round());
        await Assert.That(world.Movement.LocomotionStatistics.Searches).IsGreaterThan(before);
        await Assert.That(bytes).IsEqualTo(0);
    }

    [Test]
    public async Task Warm_obstructed_routes_under_held_demand_allocate_nothing()
    {
        var world = new NavWorld(NavWorld.Square(10_000));
        for (var x = 800; x < 10_000; x += 800)
        {
            for (var z = 800; z < 10_000; z += 800)
            {
                world.Structure("crate", x, z);
            }
        }

        using var demand = world.Navigation.CreateDemand();
        var query = new NavigationQuery();
        var routes = Enumerable.Range(0, 4)
            .Select(i => (From: world.At(100, 100 + (i * 900)), To: world.At(8100, 8200 + (i * 400))))
            .ToArray();
        var next = 0;
        var find = Operation.Define<NavigationQuery, RouteStatus>(
            "test.held", world.Navigation.ReadAccess,
            (context, q) => world.Navigation.Find(context, 0, routes[next].From, routes[next].To, q, demand));
        void Round()
        {
            for (next = 0; next < routes.Length; next++)
            {
                world.Clock.Execute(find, query);
            }

            demand.Advance();
        }

        Round();
        var built = world.Navigation.Statistics.MeshesBuilt;
        await Assert.That(built).IsGreaterThan(0);
        await Assert.That(Settled(Round)).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(built);
    }

    [Test]
    public async Task Warm_steps_refused_before_any_movement_allocate_nothing()
    {
        var world = new NavWorld(
            NavWorld.Square(10_000).Restrict("ground", 0, 900, 700, 940),
            policies: [NavWorld.Walk()],
            options: new NavigationOptions());
        for (var i = 0; i < 10; i++)
        {
            // Held on four sides, with a way that bends round a wall and so needs a detail mesh.
            var x = 300 + (i * 300);
            var actor = world.Actor(x, 500);
            _ = world.Actor(x - 61, 500);
            _ = world.Actor(x + 61, 500);
            _ = world.Actor(x, 439);
            _ = world.Actor(x, 561);
            world.Go(actor, world.At(300, 2000));
        }

        world.Run(2);
        var built = world.Navigation.Statistics.MeshesBuilt;
        await Assert.That(built).IsGreaterThan(0);
        await Assert.That(Settled(() => world.Run(0.1))).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(built);
    }

    [Test]
    [Arguments("sampling")]
    [Arguments("boundary")]
    [Arguments("searching")]
    [Arguments("keeping")]
    public async Task Warm_local_decisions_among_a_crowd_allocate_nothing(string strategy)
    {
        var world = new NavWorld(
            NavWorld.Square(10_000),
            policies: [NavWorld.Walk() with { Locomotion = strategy }],
            options: new NavigationOptions(),
            movement: new MovementOptions
            {
                Locomotions =
                [
                    new SamplingLocomotion(), new BoundaryLocomotion(), new SearchingLocomotion("searching", Locomotion.Direct),
                    new GapKeeping("keeping", Locomotion.Direct),
                ],
            });
        for (var i = 0; i < 40; i++)
        {
            // Everyone wants the same spot: a crowd that never stops deciding.
            var actor = world.Actor(4000 + (i % 8 * 150), 4000 + (i / 8 * 150));
            world.Go(actor, world.At(4500, 4300));
        }

        world.Run(20);
        var before = world.Movement.LocomotionStatistics.Decisions;
        await Assert.That(Settled(() => world.Run(0.1))).IsEqualTo(0);
        await Assert.That(world.Movement.LocomotionStatistics.Decisions).IsGreaterThan(before);
    }

    [Test]
    public async Task Warm_batches_that_judge_categories_and_depth_allocate_nothing()
    {
        var world = new NavWorld(
            NavWorld.Square(20_000),
            policies: [NavWorld.Walk()],
            options: new NavigationOptions());
        for (var i = 0; i < 20; i++)
        {
            // Half are stuck inside a block, asking to go deeper; half walk past each other's claims.
            var (x, z) = (500 + (i % 5 * 600), 500 + (i / 5 * 600));
            if (i < 10)
            {
                _ = world.Passive(x, z, definition: "block");
                world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(world.Actor(x - 30, z, collides: 1)), 1, 0));
            }
            else
            {
                world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(world.Actor(x, z, collides: 1)), 0, 1));
            }
        }

        world.Run(2);
        await Assert.That(Settled(() => world.Run(0.1))).IsEqualTo(0);
    }
}
