namespace Engine.Navigation.Tests;

/// <summary>Time aligned physical resolution, quantized motion and the life of a route.</summary>
public class FoundationTests
{
    private static NavWorld Open(double speed = 200, int intervalMs = 100, int retries = 10, Manifest? manifest = null) => new(
        manifest ?? NavWorld.Square(),
        // The same instant a count of refused steps used to mean; a huge count stood for never.
        policies: [NavWorld.Walk(speed: speed) with
        {
            BlockedTolerance = retries < 1_000_000 ? SimulationDuration.FromMilliseconds((retries + 1L) * intervalMs) : null,
        }],
        intervalMs: intervalMs);

    private static MovementReceipt Head(NavWorld world, EntityId actor, double x, double z)
    {
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, x, z));
        return world.Current(actor);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task A_follower_moves_with_its_leader_in_either_entity_order(bool leaderFirst)
    {
        var world = Open();
        var first = world.Actor(leaderFirst ? 160 : 100, 300);
        var second = world.Actor(leaderFirst ? 100 : 160, 300);
        Head(world, first, 1, 0);
        Head(world, second, 1, 0);
        world.Run(0.1);
        await Assert.That(world.Position(first).X).IsEqualTo(leaderFirst ? 180 : 120);
        await Assert.That(world.Position(second).X).IsEqualTo(leaderFirst ? 120 : 180);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Paths_that_cross_conflict_only_when_the_actors_are_there_together(bool together)
    {
        // One step of four metres. The paths meet at (500, 500), the eastbound actor after half of it; the
        // northbound one after the same time only when it starts as far away.
        var world = Open(speed: 4000);
        var east = world.Actor(300, 500);
        var north = world.Actor(500, together ? 300 : 440);
        Head(world, east, 1, 0);
        Head(world, north, 0, 1);
        world.Run(0.1);
        await Assert.That(world.Position(east).X).IsEqualTo(700);
        await Assert.That(world.Position(north).Z).IsEqualTo(together ? 300 : 840);
    }

    [Test]
    public async Task A_queue_stops_behind_what_stands_and_moves_on_without_making_up_lost_distance()
    {
        var world = Open(retries: 1000);
        var wall = world.Actor(1000, 300);
        var queue = Enumerable.Range(0, 8).Select(i => world.Actor(930 - (i * 60), 300)).ToArray();
        var before = queue.Select(a => world.Position(a)).ToArray();
        foreach (var actor in queue)
        {
            Head(world, actor, 1, 0);
        }

        world.Run(1);
        await Assert.That(queue.Select(a => world.Position(a)).SequenceEqual(before)).IsTrue();

        world.Edit(c => c.DestroyEntity(wall));
        world.Run(0.1);
        await Assert.That(queue.Select(a => world.Position(a).X).SequenceEqual(before.Select(p => p.X + 20))).IsTrue();
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task No_published_step_brings_a_protected_pair_closer_than_it_may_be(int seed)
    {
        const uint Red = 2, Blue = 4;
        var world = Open(speed: 600, retries: int.MaxValue - 1);
        var random = new Random(seed);

        // Crowded enough that many start overlapped; who names whom differs from actor to actor.
        var actors = Enumerable.Range(0, 40).Select(i =>
        {
            var red = random.Next(2) == 0;
            var actor = world.Actor(
                1000 + random.Next(400), 1000 + random.Next(400), definition: red ? "red" : "blue",
                collides: random.Next(3) switch { 0 => 0u, 1 => Red, _ => Blue });
            return (Id: actor, Categories: red ? Red : Blue, Control: world.Acquire(actor));
        }).ToArray();

        var moved = 0;
        var violations = 0;
        for (var tick = 0; tick < 40; tick++)
        {
            foreach (var actor in actors)
            {
                if (random.Next(4) == 0)
                {
                    var angle = random.NextDouble() * Math.Tau;
                    world.Clock.Execute(
                        world.Movement.Direction, new MoveDirection(actor.Control, Math.Cos(angle), Math.Sin(angle)));
                }
            }

            var from = actors.Select(a => world.Position(a.Id)).ToArray();
            var collides = actors.Select(a => world.Edit(c => c.Read(world.Movement.Interactions).Get(a.Id).Collides)).ToArray();
            world.Run(0.1);
            var to = actors.Select(a => world.Position(a.Id)).ToArray();
            for (var i = 0; i < actors.Length; i++)
            {
                moved += from[i] == to[i] ? 0 : 1;
                for (var j = i + 1; j < actors.Length; j++)
                {
                    if ((collides[i] & actors[j].Categories) == 0 && (collides[j] & actors[i].Categories) == 0)
                    {
                        continue;
                    }

                    // Both walk their step at a constant rate over the same time: the oracle for straight paths.
                    double x = from[i].X - from[j].X, z = from[i].Z - from[j].Z;
                    double dx = to[i].X - to[j].X - x, dz = to[i].Z - to[j].Z - z;
                    var length = (dx * dx) + (dz * dz);
                    var t = length == 0 ? 0 : Math.Clamp(-((x * dx) + (z * dz)) / length, 0, 1);
                    var least = Math.Sqrt(Math.Pow(x + (dx * t), 2) + Math.Pow(z + (dz * t), 2));
                    violations += least < Math.Min(60, Math.Sqrt((x * x) + (z * z))) - 1e-5 ? 1 : 0;
                }
            }
        }

        await Assert.That(violations).IsEqualTo(0);
        await Assert.That(moved).IsGreaterThan(100);
    }

    [Test]
    public async Task A_body_wider_than_its_map_is_found_by_the_other_sides_policy()
    {
        const uint Red = 2;
        var world = Open();
        var mover = world.Actor(100, 300, definition: "red", collides: 0);
        var wide = world.Actor(330, 300);
        world.Interact(wide, Red, radius: 200);
        Head(world, mover, 1, 0);
        world.Run(0.1);
        await Assert.That(world.Position(mover)).IsEqualTo((100, 300));
    }

    [Test]
    public async Task A_step_reaching_across_many_cells_is_still_resolved()
    {
        var world = new NavWorld(NavWorld.Square(30_000), policies: [NavWorld.Walk(speed: 100_000)], options: new NavigationOptions());
        var east = world.Actor(5_000, 15_000);
        var north = world.Actor(10_000, 10_000);
        Head(world, east, 1, 0);
        Head(world, north, 0, 1);
        world.Run(0.1);
        await Assert.That(world.Position(east).X).IsEqualTo(15_000);
        await Assert.That(world.Position(north).Z).IsEqualTo(10_000);
    }

    [Test]
    public async Task Sub_centimetre_travel_accumulates_and_a_long_diagonal_ends_where_it_should()
    {
        var world = Open(speed: 3);
        var slow = world.Actor(100, 100);
        Head(world, slow, 1, 0);
        world.Run(10);
        await Assert.That(world.Position(slow)).IsEqualTo((130, 100));

        var fast = Open(speed: 100);
        var diagonal = fast.Actor(100, 100);
        Head(fast, diagonal, 3, 4);
        fast.Run(20);
        await Assert.That(fast.Position(diagonal)).IsEqualTo((1300, 1700));
    }

    /// <summary>A wall with a gap, so that the way through turns at fractional corners.</summary>
    private static NavWorld Walled(double speed = 200, int retries = 1000) => Open(
        speed: speed, retries: retries,
        manifest: NavWorld.Square(2000).Restrict("ground", 900, 0, 940, 900).Restrict("ground", 900, 1100, 940, 2000));

    [Test]
    public async Task A_corner_the_rounded_pose_has_passed_is_not_walked_back_to()
    {
        // The first step ends a twentieth of a centimetre short of the corner at (539.535, 500) and rounds past it,
        // to (540, 500). Someone then stands 60.2 cm behind that pose and 59.7 cm from the corner.
        var world = Walled(speed: 421.6575323886983);
        var actor = world.Actor(512, 468);
        world.Go(actor, world.At(1400, 1500));
        world.Run(0.1);
        await Assert.That(world.Position(actor)).IsEqualTo((540, 500));
        _ = world.Actor(480, 495);
        world.Run(0.1);
        await Assert.That(world.Position(actor).X).IsGreaterThan(560);
        await Assert.That(world.Mover(actor).Status).IsEqualTo(MovementStatus.Active);
    }

    /// <summary>Holds an actor in on four sides, so that no first step can be taken.</summary>
    private static EntityId[] Surround(NavWorld world, int x, int z) =>
        [world.Actor(x - 61, z), world.Actor(x + 61, z), world.Actor(x, z - 61), world.Actor(x, z + 61)];

    [Test]
    public async Task A_route_refused_its_first_step_is_kept_until_it_can_be_walked()
    {
        var world = Walled();
        var actor = world.Actor(500, 500);
        var guards = Surround(world, 500, 500);
        var receipt = world.Go(actor, world.At(1400, 1500));
        world.Run(0.1);
        var built = world.Navigation.Statistics.MeshesBuilt;
        await Assert.That(built).IsGreaterThan(0);
        world.Run(2);
        await Assert.That(world.Position(actor)).IsEqualTo((500, 500));
        await Assert.That(world.Navigation.Statistics.MeshesBuilt).IsEqualTo(built);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(1);

        foreach (var guard in guards)
        {
            world.Edit(c => c.DestroyEntity(guard));
        }

        world.Run(12);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    public async Task A_new_goal_replaces_a_held_route_and_cancel_and_destruction_release_it()
    {
        var world = Walled();
        var actor = world.Actor(500, 500);
        _ = Surround(world, 500, 500);
        world.Go(actor, world.At(1400, 1500));
        world.Run(0.3);
        var receipt = world.Current(actor);
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, world.At(500, 1500)));
        world.Run(0.3);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(1);
        world.Clock.Execute(world.Movement.Cancel, world.Current(actor));
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);

        world.Go(actor, world.At(1400, 1500));
        world.Run(0.3);
        world.Edit(c => c.DestroyEntity(actor));
        world.Run(0.3);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    public async Task An_actor_put_somewhere_else_is_routed_from_there()
    {
        var world = Walled();
        var actor = world.Actor(500, 500);
        var receipt = world.Go(actor, world.At(1400, 1000));
        world.Run(1);

        // Past the wall and far from the gap: the way to the old next corner leads through it.
        world.Edit(c =>
        {
            var bodies = c.Write(world.Bodies);
            bodies.Set(actor, bodies.Get(actor) with { Position = new WorldPosition(1400, 0, 100) });
            return true;
        });
        world.Run(6);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_rejected_publication_advances_nothing_and_leaves_a_usable_route()
    {
        var world = Walled();
        var actor = world.Actor(500, 500);
        var receipt = world.Go(actor, world.At(1400, 1500));
        var refuse = false;
        world.Bodies.Require("test.refuse", (in SpatialBody b) => !refuse || b.Position.X == 500);
        refuse = true;
        var mover = world.Mover(actor);
        var result = world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(100));
        await Assert.That(result.Rejected + result.Faulted).IsGreaterThan(0);
        await Assert.That(world.Position(actor)).IsEqualTo((500, 500));
        await Assert.That(world.Mover(actor)).IsEqualTo(mover);

        refuse = false;
        world.Run(12);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    public async Task A_wary_actor_at_the_exit_holds_up_a_transition_of_one_that_names_nobody()
    {
        const uint Red = 2;
        var manifest = NavWorld.Square().Context("roof")
            .Domain("top", "roof", Manifest.Box(0, 0, 3000, 3000))
            .Connect("up", "ground", (200, 500), "roof", (200, 500));
        var world = new NavWorld(manifest, profiles:
            [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }]);
        var actor = world.Actor(100, 500, definition: "red", collides: 0);
        var holder = world.Actor(230, 500, "roof", collides: Red);
        var receipt = world.Go(actor, world.At(800, 500, "roof"));
        world.Run(2);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        var refused = world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(refused.Reason).IsEqualTo(MovementRejection.ExitOccupied);

        world.Interact(holder, 0);
        var allowed = world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(allowed.IsCommitted).IsTrue();
    }
}
