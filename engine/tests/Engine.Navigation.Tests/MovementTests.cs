namespace Engine.Navigation.Tests;

public class MovementTests
{
    private static readonly SetupBody<bool> Nothing = static _ => true;

    private static NavWorld Scene(MovementPolicy[]? policies = null, int intervalMs = 100, Manifest? manifest = null) =>
        new(manifest ?? NavWorld.Square(), policies: policies, intervalMs: intervalMs);

    [Test]
    public async Task Speed_is_distance_per_simulation_time_with_fractions_kept()
    {
        // 7 cm/s at a 100 ms step is 0.7 cm a tick: nothing is lost to integer poses.
        var world = Scene([NavWorld.Walk(speed: 7)]);
        var actor = world.Actor(100, 100);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 1, 0));
        world.Run(10);
        await Assert.That(world.Position(actor)).IsEqualTo((170, 100));

        // A diagonal is no faster than an axis, and the input length does not matter.
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 300, 400));
        world.Run(100);
        await Assert.That(world.Position(actor)).IsEqualTo((590, 660));
    }

    [Test]
    [Arguments(100)]
    [Arguments(20)]
    [Arguments(1000)]
    public async Task A_destination_is_reached_exactly_whatever_the_advancement_split(int intervalMs)
    {
        var whole = Scene(intervalMs: intervalMs);
        var split = Scene(intervalMs: intervalMs);
        var results = new List<(int, int)>();
        foreach (var (world, steps) in new[] { (whole, 1), (split, 40) })
        {
            var actor = world.Actor(100, 100);
            var receipt = world.Go(actor, world.At(437, 912));
            for (var i = 0; i < steps; i++)
            {
                world.Run(4.0 / steps);
            }

            results.Add(world.Position(actor));
            world.Run(8);
            await Assert.That(world.Position(actor)).IsEqualTo((437, 912));
            await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        }

        await Assert.That(results[0]).IsEqualTo(results[1]);
    }

    [Test]
    public async Task Material_scales_speed_over_the_traversed_ground()
    {
        var manifest = NavWorld.Square().Material("mud", 500, 0, 3000, 3000);
        var world = Scene(
            [NavWorld.Walk() with { MaterialSpeeds = new Dictionary<string, double> { ["mud"] = 0.5 } }], manifest: manifest);
        var actor = world.Actor(400, 100);
        world.Go(actor, world.At(900, 100));
        world.Run(2); // One second to the mud, one second at half speed in it.
        await Assert.That(world.Position(actor).X).IsBetween(540, 565);
    }

    [Test]
    public async Task A_fast_mover_never_tunnels_through_a_thin_structure()
    {
        var world = Scene([NavWorld.Walk(speed: 100_000)], intervalMs: 1000);
        world.Structure("fence", 0, 1000);
        var actor = world.Actor(300, 500);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 0, 1));
        world.Run(3);
        // The step that would cross is refused whole: 1 km of intended travel never passes the fence.
        await Assert.That(world.Position(actor).Z).IsLessThanOrEqualTo(970);
        await Assert.That(world.Inspect(world.Current(actor)).Reason).IsEqualTo(MovementReason.Obstructed);
    }

    [Test]
    public async Task Crossing_actors_never_overlap_and_the_order_is_deterministic()
    {
        (int, int, int, int) Once()
        {
            var world = Scene([NavWorld.Walk(speed: 500)], intervalMs: 500);
            var east = world.Actor(100, 300);
            var north = world.Actor(300, 100);
            world.Go(east, world.At(600, 300));
            world.Go(north, world.At(300, 600));
            var least = double.MaxValue;
            for (var i = 0; i < 20; i++)
            {
                world.Run(0.5);
                var (ax, az) = world.Position(east);
                var (bx, bz) = world.Position(north);
                least = Math.Min(least, Math.Sqrt(Math.Pow(ax - bx, 2) + Math.Pow(az - bz, 2)));
            }

            if (least < (2 * NavWorld.Radius) - 1)
            {
                throw new InvalidOperationException($"overlap {least}");
            }

            var (x0, z0) = world.Position(east);
            var (x1, z1) = world.Position(north);
            return (x0, z0, x1, z1);
        }

        var first = Once();
        await Assert.That(Once()).IsEqualTo(first);
        await Assert.That((first.Item1, first.Item2)).IsEqualTo((600, 300));
    }

    [Test]
    public async Task A_stationary_blocker_ends_a_destination_only_past_an_authored_tolerance()
    {
        var world = Scene(
            [NavWorld.Walk() with { BlockedTolerance = SimulationDuration.FromSeconds(1) }],
            manifest: NavWorld.Square().Restrict("ground", 0, 400, 3000, 3000));
        var blocker = world.Actor(1000, 200);
        var actor = world.Actor(100, 200);
        var receipt = world.Go(actor, world.At(2000, 200));
        world.Run(30);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.Blocked);
        await Assert.That(state.Terminal).IsTrue();
        await Assert.That(world.Position(actor).X).IsBetween(940, 950); // Radius 30 off its 40 cm square.
        await Assert.That(world.Position(blocker)).IsEqualTo((1000, 200));
    }

    [Test]
    public async Task A_new_structure_cannot_be_crossed_on_an_old_route()
    {
        var world = Scene();
        var actor = world.Actor(100, 500);
        var receipt = world.Go(actor, world.At(900, 500));
        world.Run(2);
        var crate = world.Structure("crate", 500, 500);
        var touched = false;
        for (var i = 0; i < 200; i++)
        {
            world.Run(0.1);
            var (x, z) = world.Position(actor);
            double dx = Math.Max(0, Math.Abs(x - 500) - 50), dz = Math.Max(0, Math.Abs(z - 500) - 50);
            touched |= Math.Sqrt((dx * dx) + (dz * dz)) < NavWorld.Radius - 0.75;
        }

        await Assert.That(touched).IsFalse();
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_rejected_batch_changes_no_pose()
    {
        var world = Scene();
        var first = world.Actor(100, 100);
        var second = world.Actor(100, 600);
        world.Bodies.Require("test.fence", (in SpatialBody body) => body.Position.X <= 150 || body.Position.Z < 500);
        world.Go(first, world.At(900, 100));
        world.Go(second, world.At(900, 600));
        var result = world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(2000));
        await Assert.That(result.Rejected).IsGreaterThan(0);
        var (a, b) = (world.Position(first), world.Position(second));

        // Both moved while the invariant held, and neither moved once one of them would break it.
        await Assert.That(a.X).IsBetween(140, 150);
        await Assert.That(b.X).IsBetween(140, 150);
        await Assert.That(world.Mover(first).Status).IsEqualTo(MovementStatus.Active);
    }

    [Test]
    public async Task An_ordinary_approach_stops_within_one_step_of_an_obstacle()
    {
        var world = Scene();
        world.Structure("fence", 0, 1000);
        var actor = world.Actor(300, 500);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 0, 1));
        world.Run(20);
        await Assert.That(world.Position(actor).Z).IsBetween(960, 970);
        await Assert.That(world.Inspect(world.Current(actor)).Reason).IsEqualTo(MovementReason.Obstructed);
    }
}
