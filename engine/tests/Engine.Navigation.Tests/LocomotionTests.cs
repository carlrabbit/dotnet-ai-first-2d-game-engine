namespace Engine.Navigation.Tests;

public class LocomotionTests
{
    private static readonly Locomotion Sampling = new SamplingLocomotion();
    private static readonly Locomotion Boundary = new BoundaryLocomotion();
    private static readonly Locomotion Keeping = new GapKeeping("keeping", Locomotion.Direct);
    private static readonly Locomotion KeepingSampling = new GapKeeping("keeping-sampling", new SamplingLocomotion("s"));
    private static readonly Locomotion Searching = new SearchingLocomotion("searching", Locomotion.Direct);

    private static NavWorld Scene(
        Manifest? manifest = null, int intervalMs = 100, MovementOptions? options = null, SimulationDuration? tolerance = null)
    {
        options ??= new MovementOptions();
        options = options with { Locomotions = [Sampling, Boundary, Keeping, KeepingSampling, Searching] };
        return new NavWorld(
            manifest ?? NavWorld.Square(),
            intervalMs: intervalMs,
            policies:
            [
                NavWorld.Walk() with { BlockedTolerance = tolerance },
                NavWorld.Walk("slow", speed: 40),
                NavWorld.Walk("sampling") with { Locomotion = "sampling" },
                NavWorld.Walk("boundary") with { Locomotion = "boundary" },
                NavWorld.Walk("keeping") with { Locomotion = "keeping" },
                NavWorld.Walk("searching") with { Locomotion = "searching" },
                NavWorld.Walk("keeping-sampling") with { Locomotion = "keeping-sampling" },
            ],
            movement: options);
    }

    private static double Apart(NavWorld world, EntityId a, EntityId b)
    {
        var ((ax, az), (bx, bz)) = (world.Position(a), world.Position(b));
        return Math.Sqrt(Math.Pow(ax - bx, 2) + Math.Pow(az - bz, 2));
    }

    /// <summary>Runs in steps and returns the least distance ever seen between a mover and any of the others.</summary>
    private static double Run(NavWorld world, double seconds, EntityId actor, params EntityId[] others)
    {
        var least = double.MaxValue;
        for (var t = 0.0; t < seconds - 1e-9; t += 0.1)
        {
            world.Run(0.1);
            foreach (var other in others)
            {
                least = Math.Min(least, Apart(world, actor, other));
            }
        }

        return least;
    }

    [Test]
    [Arguments("sampling")]
    [Arguments("boundary")]
    [Arguments("searching")]
    public async Task A_standing_body_is_passed_under_the_same_receipt(string policy)
    {
        var world = Scene();
        var sitter = world.Actor(700, 500);
        var actor = world.Actor(300, 500);
        var receipt = world.Go(actor, world.At(1200, 500), policy);
        var least = Run(world, 25, actor, sitter);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Position(actor)).IsEqualTo((1200, 500));
        await Assert.That(least).IsGreaterThanOrEqualTo((2 * NavWorld.Radius) - 1);
        await Assert.That(world.Mover(actor).Progress.Travelled).IsGreaterThan(900);
    }

    [Test]
    public async Task Direct_movement_stops_and_a_switch_of_strategy_keeps_the_request_and_its_progress()
    {
        var world = Scene();
        var sitter = world.Actor(700, 500);
        var actor = world.Actor(300, 500);
        var receipt = world.Go(actor, world.At(1200, 500));
        world.Run(8);
        var stopped = world.Mover(actor);
        await Assert.That(stopped.Status).IsEqualTo(MovementStatus.Blocked);
        await Assert.That(stopped.Terminal).IsFalse();
        await Assert.That(stopped.Progress.Waiting).IsGreaterThan(SimulationDuration.FromSeconds(3));
        await Assert.That(stopped.Progress.Stalled(world.Clock.Now, SimulationDuration.FromSeconds(3))).IsTrue();

        var switched = world.Clock.Execute(
            world.Movement.Switch, new MoveLocomotion(receipt, world.Movement.LocomotionIndex("sampling")));
        await Assert.That(switched.IsCommitted).IsTrue();
        await Assert.That(world.Current(actor)).IsEqualTo(receipt);
        await Assert.That(world.Mover(actor).Progress.Travelled).IsEqualTo(stopped.Progress.Travelled);
        await Assert.That(world.Mover(actor).Route).IsEqualTo(stopped.Route);
        world.Run(20);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Mover(actor).Progress.Travelled).IsGreaterThan(stopped.Progress.Travelled);
        await Assert.That(world.Position(sitter)).IsEqualTo((700, 500));
    }

    [Test]
    [Arguments(true, true)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    [Arguments(false, false)]
    public async Task Soft_avoidance_and_hard_collision_are_chosen_independently(bool hard, bool soft)
    {
        var world = Scene();
        var sitter = world.Actor(700, 505, collides: hard ? uint.MaxValue : 0);
        var actor = world.Actor(300, 500, collides: hard ? uint.MaxValue : 0);
        var receipt = world.Go(actor, world.At(1200, 500), soft ? "sampling" : "walk");
        var least = Run(world, 20, actor, sitter);
        var arrived = world.Inspect(receipt).Status == MovementStatus.Arrived;

        // Only hard without soft is stuck; only neither walks through the body.
        await Assert.That(arrived).IsEqualTo(!(hard && !soft));
        if (hard || soft)
        {
            await Assert.That(least).IsGreaterThanOrEqualTo(2 * NavWorld.Radius * (hard ? 0.98 : 0.8));
        }
        else
        {
            await Assert.That(least).IsLessThan(10);
        }
    }

    [Test]
    public async Task Gap_keeping_composed_over_direct_follows_a_slower_leader_without_refusals()
    {
        var world = Scene();
        var leader = world.Actor(500, 500);
        var follower = world.Actor(300, 500);
        world.Go(leader, world.At(1500, 500), "slow");
        var receipt = world.Go(follower, world.At(1400, 500), "keeping");
        var refusals = 0;
        var least = double.MaxValue;
        for (var i = 0; i < 150; i++)
        {
            world.Run(0.1);
            refusals += world.Mover(follower).Blocked > 0 ? 1 : 0;
            least = Math.Min(least, Apart(world, leader, follower));
        }

        await Assert.That(refusals).IsEqualTo(0);
        await Assert.That(least).IsGreaterThanOrEqualTo(2 * NavWorld.Radius);
        world.Run(20);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_direction_request_is_steered_without_any_route()
    {
        var world = Scene();
        var sitter = world.Actor(700, 510);
        var actor = world.Actor(300, 500);
        var receipt = world.Acquire(actor, "keeping-sampling");
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, 1, 0));
        var least = Run(world, 8, actor, sitter);
        await Assert.That(world.Position(actor).X).IsGreaterThan(850);
        await Assert.That(least).IsGreaterThanOrEqualTo((2 * NavWorld.Radius) - 1);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    [Arguments(100)]
    [Arguments(50)]
    [Arguments(33)]
    public async Task Reconsideration_follows_semantic_time_not_the_movement_step(int intervalMs)
    {
        var world = Scene(intervalMs: intervalMs);
        // Shut in by four bodies: nothing to do but reconsider.
        world.Actor(362, 300);
        world.Actor(238, 300);
        world.Actor(300, 362);
        world.Actor(300, 238);
        var actor = world.Actor(300, 300);
        world.Go(actor, world.At(1500, 300), "sampling");
        world.Run(3.05);
        var mover = world.Mover(actor);
        await Assert.That(mover.Maneuver.Thoughts).IsBetween(8, 11);
        await Assert.That(mover.Reason).IsEqualTo(MovementReason.Waiting);
        await Assert.That(mover.Terminal).IsFalse();
        await Assert.That(world.Position(actor)).IsEqualTo((300, 300));
    }

    [Test]
    public async Task A_rolled_back_step_keeps_no_decision_and_a_refused_composition_no_switch()
    {
        var world = Scene();
        world.Actor(700, 500);
        var actor = world.Actor(600, 500);
        var receipt = world.Go(actor, world.At(1200, 500), "boundary");
        world.Bodies.Require("test.hold", (in SpatialBody body) => body.Position.X == 700 || (body.Position.X == 600 && body.Position.Z == 500));
        var before = world.Mover(actor);
        var result = world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(500));
        var after = world.Mover(actor);
        await Assert.That(result.Rejected).IsGreaterThan(0);
        await Assert.That(after.Maneuver).IsEqualTo(before.Maneuver);
        await Assert.That(after.Progress).IsEqualTo(before.Progress);

        var composed = Composed.Atomic<int>("test.switch-refused", world.Movement.ControlAccess, (context, _) =>
        {
            world.Movement.Switch.Invoke(context, new MoveLocomotion(receipt, 0));
            return Decision.Reject("test.no");
        });
        await Assert.That(world.Clock.Execute(composed, 0).IsCommitted).IsFalse();
        await Assert.That(world.Mover(actor).Locomotion).IsEqualTo(before.Locomotion);
    }

    [Test]
    public async Task A_tolerance_is_semantic_time_and_an_obstructed_request_otherwise_never_ends()
    {
        foreach (var interval in new[] { 100, 33 })
        {
            var world = Scene(intervalMs: interval, tolerance: SimulationDuration.FromSeconds(2));
            world.Actor(400, 500);
            var actor = world.Actor(338, 500);
            var receipt = world.Go(actor, world.At(1200, 500));
            world.Run(1.8);
            await Assert.That(world.Inspect(receipt).Terminal).IsFalse();
            world.Run(0.5);
            await Assert.That(world.Inspect(receipt).Terminal).IsTrue();
        }
    }

    [Test]
    public async Task Excursion_accumulates_across_maneuvers_and_a_strategy_switch_does_not_reset_it()
    {
        var world = Scene();
        for (var z = 200; z <= 800; z += 60)
        {
            world.Actor(700, z);
        }

        var actor = world.Actor(600, 500);
        var receipt = world.Go(actor, world.At(900, 500), "boundary");
        world.Run(6);
        var first = world.Mover(actor).Progress;
        await Assert.That(first.Excursion).IsGreaterThan(100);
        world.Clock.Execute(world.Movement.Switch, new MoveLocomotion(receipt, world.Movement.LocomotionIndex("sampling")));
        await Assert.That(world.Mover(actor).Progress).IsEqualTo(first);
        world.Run(6);
        await Assert.That(world.Mover(actor).Progress.Excursion).IsGreaterThanOrEqualTo(first.Excursion);
    }

    [Test]
    public async Task A_shared_allowance_defers_searches_fairly_and_bounds_each_step()
    {
        var world = Scene(options: new MovementOptions { SearchAllowance = 4000, SearchWork = 4000 });
        var actors = new List<EntityId>();
        var receipts = new List<MovementReceipt>();
        for (var i = 0; i < 6; i++)
        {
            var z = 300 + (i * 400);
            world.Actor(700, z);
            var actor = world.Actor(636, z);
            actors.Add(actor);
            receipts.Add(world.Go(actor, world.At(1200, z), "searching"));
        }

        world.Run(20);
        var statistics = world.Movement.LocomotionStatistics;
        await Assert.That(statistics.Deferred).IsGreaterThan(0);
        await Assert.That(statistics.PeakStepWork).IsLessThanOrEqualTo(4000);
        await Assert.That(statistics.Work).IsGreaterThan(statistics.Expansions);
        foreach (var receipt in receipts)
        {
            await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        }
    }

    [Test]
    public async Task A_search_reports_partial_exhausted_and_no_local_solution_without_calling_anything_unreachable()
    {
        foreach (var (work, expected) in new[] { (4000, LocalSearchOutcome.NoLocalSolution), (20, LocalSearchOutcome.Exhausted) })
        {
            var world = Scene(options: new MovementOptions { SearchWork = work });
            var actor = world.Actor(300, 300);
            // A closed ring of bodies.
            for (var i = 0; i < 16; i++)
            {
                var angle = i * Math.PI / 8;
                world.Actor(300 + (int)Math.Round(130 * Math.Cos(angle)), 300 + (int)Math.Round(130 * Math.Sin(angle)));
            }

            var receipt = world.Go(actor, world.At(1500, 300), "searching");
            world.Run(8);
            var state = world.Inspect(receipt);
            await Assert.That(state.Terminal).IsFalse();
            await Assert.That(state.Status).IsNotEqualTo(MovementStatus.Unreachable);
            var outcome = world.Mover(actor).Maneuver.Search;
            await Assert.That(outcome is LocalSearchOutcome.Partial || outcome == expected).IsTrue();
        }
    }

    [Test]
    public async Task A_destroyed_or_released_actor_leaves_no_route_or_scratch_claim()
    {
        var world = Scene();
        world.Actor(700, 500);
        var actor = world.Actor(600, 500);
        world.Go(actor, world.At(1200, 500), "searching");
        world.Run(2);
        world.Edit(c =>
        {
            c.DestroyEntity(actor);
            return true;
        });
        world.Run(1);
        world.Movement.Trim();
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
    }

    [Test]
    [Arguments("sampling")]
    [Arguments("boundary")]
    [Arguments("keeping-sampling")]
    public async Task Opposing_and_crossing_walkers_never_overlap_and_all_get_there(string policy)
    {
        var world = Scene();
        EntityId[] actors = [world.Actor(300, 500), world.Actor(1100, 505), world.Actor(700, 100)];
        (int X, int Z)[] goals = [(1100, 500), (300, 505), (700, 900)];
        var receipts = actors.Select((a, i) => world.Go(a, world.At(goals[i].X, goals[i].Z), policy)).ToArray();
        var least = double.MaxValue;
        for (var t = 0; t < 250; t++)
        {
            world.Run(0.1);
            least = Math.Min(least, Math.Min(Apart(world, actors[0], actors[1]), Math.Min(
                Apart(world, actors[0], actors[2]), Apart(world, actors[1], actors[2]))));
        }

        await Assert.That(least).IsGreaterThanOrEqualTo((2 * NavWorld.Radius) - 1);
        foreach (var receipt in receipts)
        {
            await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        }
    }

    [Test]
    [Arguments("sampling")]
    [Arguments("boundary")]
    [Arguments("searching")]
    public async Task A_doorway_past_structure_is_used_and_an_area_goal_is_entered(string policy)
    {
        var world = Scene(NavWorld.Square().Restrict("ground", 800, 0, 900, 400).Restrict("ground", 800, 640, 900, 3000));
        world.Actor(760, 470);
        var actor = world.Actor(300, 500);
        var receipt = world.Go(actor, world.At(1300, 500), policy);
        world.Run(40);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);

        var again = world.Go(world.Actor(300, 800), NavDestination.Disc(world.At(300, 1200), 150), policy);
        world.Run(20);
        await Assert.That(world.Inspect(again).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_connection_on_the_way_is_still_entered_and_taken()
    {
        var world = new NavWorld(
            NavWorld.Square().Restrict("ground", 800, 0, 900, 3000).Connect("over", "ground", (700, 500), "ground", (1000, 500)),
            policies: [NavWorld.Walk() with { Locomotion = "sampling" }],
            profiles: [NavWorld.Walker(connections: "over")],
            movement: new MovementOptions { Locomotions = [Sampling] });
        world.Actor(500, 505);
        var actor = world.Actor(300, 500);
        var receipt = world.Go(actor, world.At(1300, 500));
        world.Run(15);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.AwaitingTransition);
        await Assert.That(world.Position(actor)).IsEqualTo((700, 500));
        world.Clock.Execute(world.Movement.CompleteTransition, new TransitionCompletion(receipt, world.Mover(actor).Transition));
        world.Run(10);
        await Assert.That(world.Position(actor)).IsEqualTo((1300, 500));
    }

    [Test]
    public async Task Suspension_keeps_the_maneuver_and_does_not_count_as_waiting()
    {
        ActivityGroup group = null!;
        var world = new NavWorld(
            NavWorld.Square(),
            policies: [NavWorld.Walk() with { Locomotion = "boundary" }],
            movement: new MovementOptions { Locomotions = [Boundary] },
            groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var walk = group.Add(world.Movement.ForActivity(group).Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        world.Actor(700, 500);
        var actor = world.Actor(300, 500);
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, world.At(1200, 500), default, default)));
        world.Run(6.5);
        var before = world.Mover(actor);
        world.Clock.Execute(world.Runtime.Suspend, actor);
        world.Run(10);
        await Assert.That(world.Mover(actor).Progress.Active).IsEqualTo(before.Progress.Active);
        await Assert.That(world.Mover(actor).Maneuver).IsEqualTo(before.Maneuver);
        world.Clock.Execute(world.Runtime.Resume, actor);
        world.Run(0.1);
        await Assert.That(world.Mover(actor).Progress.Stalled(world.Clock.Now, SimulationDuration.FromSeconds(5))).IsFalse();
        world.Run(15);
        await Assert.That(world.Position(actor)).IsEqualTo((1200, 500));
    }

    [Test]
    public async Task An_activity_waits_then_switches_strategy_keeping_its_run_and_request()
    {
        ActivityGroup group = null!;
        var world = new NavWorld(
            NavWorld.Square(),
            policies: [NavWorld.Walk()],
            movement: new MovementOptions { Locomotions = [Sampling] },
            groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var movement = world.Movement.ForActivity(group);
        var escalate = Composed.Atomic<MovementReceipt>("test.escalate", world.Movement.ControlAccess, (context, receipt) =>
            world.Movement.Switch.Invoke(context, new MoveLocomotion(receipt, 1)) is { Reason: { } no } ? Decision.Reject(no) : Decision.Commit);
        var walk = group.Add(Activity.Define<MoveJob>("walk-then-steer", activity => activity.Holding(
            movement.Acquire,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            movement.Release,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            held => held
                .Command(movement.Go, static (actor, job) => new ActivityDestination(actor, job.Goal))
                .Query(movement.Current, static (actor, _) => actor, static (job, receipt) => job with { Receipt = receipt })
                .WaitFor(ActivityCondition.Polled(
                    movement.Watched, static (EntityId _, MoveJob job) => new MovementWatch(job.Receipt, job.Patience),
                    SimulationDuration.FromMilliseconds(100)))
                .Command(escalate, static (_, job) => job.Receipt)
                .WaitFor(ActivityCondition.Polled(
                    movement.Settled, static (EntityId _, MoveJob job) => job.Receipt, SimulationDuration.FromMilliseconds(100))))));
        world.Runtime.Seal();

        var sitter = world.Actor(700, 500);
        var walker = world.Actor(300, 500);
        var job = new MoveJob(0, world.At(1200, 500), default, default) { Patience = SimulationDuration.FromSeconds(2) };
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(walker, job));
        world.Run(4);
        var waiting = world.Mover(walker);
        await Assert.That((waiting.Locomotion, waiting.Status)).IsEqualTo((0, MovementStatus.Blocked));
        world.Run(3);
        var steering = world.Mover(walker);
        await Assert.That((steering.Locomotion, steering.Request, steering.Owner)).IsEqualTo((1, waiting.Request, waiting.Owner));
        world.Run(20);
        await Assert.That(world.Position(walker)).IsEqualTo((1200, 500));
        await Assert.That(world.Clock.Execute(world.Runtime.Status, walker)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(world.Position(sitter)).IsEqualTo((700, 500));
    }
}
