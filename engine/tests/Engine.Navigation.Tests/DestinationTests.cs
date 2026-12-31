namespace Engine.Navigation.Tests;

public class DestinationTests
{
    private static NavWorld Scene(Manifest? manifest = null, DestinationArea[]? areas = null, NavigationProfile[]? profiles = null) =>
        new(manifest ?? NavWorld.Square(), profiles: profiles, options: new NavigationOptions(NavWorld.Small) { Areas = areas ?? [] });

    private static (NavWorld World, EntityId Actor, MovementReceipt Receipt) Walk(
        NavWorld world, NavDestination goal, int x = 200, int z = 200, double seconds = 60)
    {
        var actor = world.Actor(x, z);
        var receipt = world.Acquire(actor);
        var accepted = world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, goal));
        if (!accepted.IsCommitted)
        {
            throw new InvalidOperationException(accepted.Reason);
        }

        receipt = world.Current(actor);
        world.Run(seconds);
        return (world, actor, receipt);
    }

    [Test]
    public async Task A_disc_and_a_rectangle_are_arrived_at_where_the_actor_first_reaches_them()
    {
        var first = Scene();
        var (world, actor, receipt) = Walk(first, NavDestination.Disc(first.At(1500, 200), 100));
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        // The near edge of the disc, not its centre.
        await Assert.That(world.Position(actor).X).IsBetween(1400, 1403);
        await Assert.That(world.Position(actor).Z).IsEqualTo(200);

        var other = Scene();
        (world, actor, receipt) = Walk(other, NavDestination.Rectangle(other.Ground, 900, 100, 1200, 300));
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        // The boundary belongs to the rectangle.
        await Assert.That(world.Position(actor)).IsEqualTo((900, 200));
    }

    [Test]
    public async Task A_polygon_and_alternatives_are_one_destination_and_the_nearer_part_is_taken()
    {
        var area = new DestinationArea(
            "inputs",
            AreaPart.Polygon((2500, 2400), (2700, 2400), (2600, 2600)),
            AreaPart.Disc(900, 400, 50));
        var world = Scene(areas: [area]);
        var (_, actor, receipt) = Walk(world, NavDestination.Region(world.Ground, world.Navigation.Area("inputs")));
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        var (x, z) = world.Position(actor);
        await Assert.That(Math.Sqrt(Math.Pow(x - 900, 2) + Math.Pow(z - 400, 2))).IsLessThanOrEqualTo(50);

        // From the other side the other alternative is the near one.
        var (_, second, other) = Walk(world, NavDestination.Region(world.Ground, 0), 2600, 2800);
        await Assert.That(world.Inspect(other).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Position(second).Z).IsBetween(2580, 2600);
    }

    [Test]
    public async Task A_region_with_a_blocked_centre_is_reached_at_its_free_edge()
    {
        var world = Scene();
        world.Structure("crate", 1500, 1500);
        var (_, actor, receipt) = Walk(world, NavDestination.Disc(world.At(1500, 1500), 120));
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        var (x, z) = world.Position(actor);
        await Assert.That(Math.Sqrt(Math.Pow(x - 1500, 2) + Math.Pow(z - 1500, 2))).IsLessThanOrEqualTo(120);

        // The exact centre is not a place, and says so rather than moving near it.
        var (_, _, centre) = Walk(world, world.At(1500, 1500), 200, 600);
        await Assert.That(world.Inspect(centre).Reason).IsEqualTo(MovementReason.InvalidGoal);
    }

    [Test]
    public async Task Only_what_is_structurally_so_is_called_unreachable_or_invalid()
    {
        // A wall from side to side cuts the square in two.
        var manifest = NavWorld.Square().Restrict("ground", 1400, 0, 1600, 3000);
        var world = Scene(manifest);

        // A region on both sides is reached on the near one.
        var (status, query) = world.Find(world.At(200, 200), world.At(400, 400));
        await Assert.That(status).IsEqualTo(RouteStatus.Success);
        var both = NavDestination.Rectangle(world.Ground, 1300, 1000, 2000, 1100);
        await Assert.That(Find(world, world.At(200, 200), both, query)).IsEqualTo(RouteStatus.Success);
        await Assert.That(query.Terminal.X).IsLessThan(1400);
        await Assert.That(Find(world, world.At(2800, 200), both, query)).IsEqualTo(RouteStatus.Success);
        await Assert.That(query.Terminal.X).IsGreaterThan(1600);

        // Wholly beyond the wall it is unreachable; wholly inside the wall it is no destination at all.
        var beyond = NavDestination.Disc(world.At(2500, 2500), 100);
        await Assert.That(Find(world, world.At(200, 200), beyond, query)).IsEqualTo(RouteStatus.Unreachable);
        var walled = NavDestination.Rectangle(world.Ground, 1450, 1000, 1550, 1100);
        await Assert.That(Find(world, world.At(200, 200), walled, query)).IsEqualTo(RouteStatus.InvalidGoal);

        static RouteStatus Find(NavWorld world, NavPoint from, NavDestination goal, NavigationQuery query) =>
            world.Edit(c => world.Navigation.Find(c, 0, from, goal, query));
    }

    [Test]
    public async Task A_relative_destination_follows_its_body_s_position_and_heading()
    {
        // An area a metre to the body's +X, which a quarter turn carries to another side.
        var world = Scene(areas: [new DestinationArea("front", AreaPart.Rectangle(100, -20, 140, 20))]);
        var machine = world.Structure("pebble", 1500, 1500);
        var goal = NavDestination.Region(default, 0).RelativeTo(machine);
        var still = world.Edit(c =>
        {
            world.Navigation.Resolve(c, goal, out var resolved);
            return resolved.Contains(1620, 1500);
        });
        var turned = world.Edit(c =>
        {
            c.Write(world.Bodies).Set(machine, c.Read(world.Bodies).Get(machine) with { Yaw = new Yaw(90) });
            return true;
        });
        var after = world.Edit(c =>
        {
            world.Navigation.Resolve(c, goal, out var resolved);
            return (resolved.Contains(1620, 1500), resolved.Contains(1500, 1380) || resolved.Contains(1500, 1620));
        });
        await Assert.That((still, turned, after)).IsEqualTo((true, true, (false, true)));

        var actor = world.Actor(200, 200);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, goal));
        receipt = world.Current(actor);
        world.Run(4);

        // The body moves while the actor is on the way: the same request arrives where it now is.
        world.Edit(c =>
        {
            c.Write(world.Bodies).Set(machine, c.Read(world.Bodies).Get(machine) with { Position = new WorldPosition(600, 0, 2500), Yaw = default });
            return true;
        });
        world.Run(60);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        var (x, z) = world.Position(actor);
        await Assert.That(x is >= 700 and <= 740 && z is >= 2480 and <= 2520).IsTrue();
    }

    [Test]
    public async Task A_destroyed_target_ends_the_request_and_a_dead_one_is_not_accepted()
    {
        var world = Scene();
        var machine = world.Structure("pebble", 1500, 1500);
        var goal = NavDestination.Disc(world.At(0, 0), 150).RelativeTo(machine);
        var actor = world.Actor(200, 200);
        var receipt = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, goal));
        receipt = world.Current(actor);
        world.Run(2);
        world.Edit(c =>
        {
            c.DestroyEntity(machine);
            return true;
        });
        world.Run(1);
        var state = world.Inspect(receipt);
        await Assert.That((state.Status, state.Reason, state.Terminal))
            .IsEqualTo((MovementStatus.Unreachable, MovementReason.InvalidTarget, true));
        var again = world.Clock.Execute(world.Movement.Destination, new MoveDestination(world.Current(actor), goal));
        await Assert.That(again.Reason).IsEqualTo(MovementRejection.Invalid);
    }

    [Test]
    public async Task A_taken_arrival_position_gives_way_to_another_under_the_same_receipt()
    {
        var world = Scene();
        var goal = NavDestination.Rectangle(world.Ground, 1500, 1400, 1600, 1700);
        var sitter = world.Actor(1500, 1500);
        var (_, actor, receipt) = Walk(world, goal, 200, 1500);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        var (x, z) = world.Position(actor);
        await Assert.That(x is >= 1500 and <= 1600 && z is >= 1400 and <= 1700).IsTrue();
        await Assert.That(Math.Sqrt(Math.Pow(x - 1500, 2) + Math.Pow(z - 1500, 2))).IsGreaterThanOrEqualTo(2 * NavWorld.Radius);
        await Assert.That(world.Position(sitter)).IsEqualTo((1500, 1500));
    }

    [Test]
    public async Task With_every_position_taken_the_actor_waits_and_nothing_is_called_unreachable()
    {
        var world = Scene();
        var goal = NavDestination.Disc(world.At(1500, 1500), 20);
        var sitter = world.Actor(1500, 1500);
        var (_, actor, receipt) = Walk(world, goal, 1100, 1500, 6);
        var state = world.Inspect(receipt);
        await Assert.That(state.Reason).IsEqualTo(MovementReason.Obstructed);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.Blocked);
        await Assert.That(world.Position(actor).X).IsBetween(1430, 1441);

        // An actor that shares the area by policy simply arrives.
        world.Interact(sitter, collides: 0);
        world.Interact(actor, collides: 0);
        var fresh = world.Acquire(actor);
        world.Clock.Execute(world.Movement.Destination, new MoveDestination(fresh, goal));
        fresh = world.Current(actor);
        world.Run(3);
        await Assert.That(world.Inspect(fresh).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_region_beyond_a_connection_is_reached_through_it_and_feasibility_reports_the_exit()
    {
        var manifest = NavWorld.Square().Context("loft").Domain("loft", "loft", Manifest.Box(0, 0, 3000, 3000))
            .Connect("stairs", "ground", (1000, 200), "loft", (1000, 200), bidirectional: true);
        var profile = NavWorld.Walker(connections: "stairs") with { Domains = ["land", "loft"] };
        var world = Scene(manifest, profiles: [profile]);
        var goal = NavDestination.Disc(world.At(2000, 200, "loft"), 100);
        var (_, actor, receipt) = Walk(world, goal, 200, 200, 10);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);

        var query = new TransitionQuery(receipt, state.Transition);
        await Assert.That(Feasible(world, query)).IsEqualTo(TransitionFeasibility.Feasible);
        var blocker = world.Actor(1000, 200, "loft");
        await Assert.That(Feasible(world, query)).IsEqualTo(TransitionFeasibility.Occupied);
        var refused = world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(refused.Reason).IsEqualTo(MovementRejection.ExitOccupied);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.AwaitingTransition);

        world.Edit(c =>
        {
            c.DestroyEntity(blocker);
            return true;
        });
        await Assert.That(Feasible(world, query)).IsEqualTo(TransitionFeasibility.Feasible);
        world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition));
        await Assert.That(Feasible(world, query)).IsEqualTo(TransitionFeasibility.NotPending);
        world.Run(20);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Position(actor).X).IsBetween(1900, 1903);

        static TransitionFeasibility Feasible(NavWorld world, TransitionQuery query) =>
            world.Clock.Execute(world.Movement.Feasibility, query);
    }

    [Test]
    public async Task A_corridor_keeps_each_whole_portal_and_locates_a_position_off_its_preferred_crossing()
    {
        // Enough structure for several leaves.
        var world = Scene();
        for (var i = 0; i < 6; i++)
        {
            world.Structure("crate", 500 + (i * 400), 800);
        }

        var corridor = new NavigationCorridor();
        var query = new NavigationQuery();
        var found = world.Edit(c => world.Navigation.Plan(c, 0, world.At(200, 200), world.At(2800, 2800), query, corridor));
        await Assert.That(found).IsEqualTo(RouteStatus.Success);
        var legs = corridor.Legs.ToArray();
        await Assert.That(legs.Length).IsGreaterThan(2);
        foreach (var leg in legs[..^1])
        {
            var (ax, az, bx, bz) = leg.Portal;
            await Assert.That(Math.Abs(ax - bx) + Math.Abs(az - bz)).IsGreaterThan(0);
            await Assert.That(leg.ToX >= Math.Min(ax, bx) - 1e-6 && leg.ToX <= Math.Max(ax, bx) + 1e-6).IsTrue();
            await Assert.That(leg.ToZ >= Math.Min(az, bz) - 1e-6 && leg.ToZ <= Math.Max(az, bz) + 1e-6).IsTrue();
        }

        // Inside a later area, away from its preferred crossing, the corridor still knows where it is.
        var box = legs[2].Leaf;
        var (mx, mz) = ((box.MinX + box.MaxX) / 2, (box.MinZ + box.MaxZ) / 2);
        var at = world.Edit(c => world.Navigation.Locate(c, 0, corridor, 0, world.Ground, mx, mz));
        await Assert.That(at).IsEqualTo(2);
        var off = world.Edit(c => world.Navigation.Locate(c, 0, corridor, 0, world.Ground, 2900, 100));
        await Assert.That(off).IsEqualTo(-1);
    }

    [Test]
    public async Task The_route_estimate_integrates_materials_as_movement_does_and_keeps_what_is_known()
    {
        // 10 m at 2 m/s and 20 m at 1 m/s.
        var manifest = NavWorld.Square(3500).Material("mud", 1200, 0, 3500, 3500);
        var world = new NavWorld(
            manifest, policies: [NavWorld.Walk(speed: 200) with { MaterialSpeeds = new Dictionary<string, double> { ["mud"] = 0.5 } }]);
        foreach (var (from, to) in new[] { (200, 3200), (3200, 200) })
        {
            var (status, query) = world.Find(world.At(from, 200), world.At(to, 200));
            var estimate = world.Movement.EstimateRoute(0, world.At(from, 200), query.Waypoints, default(NoConnectionDurations));
            await Assert.That(status).IsEqualTo(RouteStatus.Success);
            await Assert.That(estimate.Basis).IsEqualTo(JourneyBasis.Route);
            await Assert.That(estimate.Duration.Microseconds / 1e6).IsBetween(24.99, 25.01);

            var actor = world.Actor(from, 200);
            var receipt = world.Go(actor, world.At(to, 200));
            world.Run(24.8);
            await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Active);
            world.Run(0.4);
            await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
            world.Edit(c =>
            {
                c.DestroyEntity(actor);
                return true;
            });
        }
    }

    [Test]
    public async Task A_missing_connection_duration_leaves_a_partial_estimate_not_an_unknown_one()
    {
        var manifest = NavWorld.Square().Context("loft").Domain("loft", "loft", Manifest.Box(0, 0, 3000, 3000))
            .Connect("stairs", "ground", (1000, 200), "loft", (1000, 200), bidirectional: true);
        var world = Scene(manifest, profiles: [NavWorld.Walker(connections: "stairs") with { Domains = ["land", "loft"] }]);
        var (_, query) = world.Find(world.At(200, 200), world.At(2000, 200, "loft"));
        var estimate = world.Movement.EstimateRoute(0, world.At(200, 200), query.Waypoints, default(NoConnectionDurations));
        await Assert.That((estimate.Basis, estimate.IsKnown, estimate.UnknownConnections)).IsEqualTo((JourneyBasis.Partial, false, 1));
        await Assert.That(estimate.Duration.Microseconds / 1e6).IsBetween(17.9, 18.1);

        // A route cut off at the entry is no route to estimate.
        var cut = world.Movement.EstimateRoute(0, world.At(200, 200), query.Waypoints[..1], default(NoConnectionDurations));
        await Assert.That(cut.Basis).IsEqualTo(JourneyBasis.Unknown);
    }

    [Test]
    public async Task A_refused_composed_operation_leaves_no_destination_and_the_route_is_still_good()
    {
        var world = Scene();
        var actor = world.Actor(200, 200);
        var receipt = world.Acquire(actor);
        var goal = NavDestination.Disc(world.At(2000, 2000), 100);
        var composed = Composed.Atomic<int>("test.refused", world.Movement.ControlAccess, (context, _) =>
        {
            world.Movement.Destination.Invoke(context, new MoveDestination(receipt, goal));
            return Decision.Reject("test.no");
        });
        var result = world.Clock.Execute(composed, 0);
        await Assert.That(result.IsCommitted).IsFalse();
        await Assert.That(world.Mover(actor).Intent).IsEqualTo(MovementIntent.None);
    }
}
