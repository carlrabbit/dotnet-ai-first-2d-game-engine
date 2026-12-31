namespace Engine.Navigation.Tests;

/// <summary>Local search over real routes, suspension aware progress, foreign contexts and swept safety.</summary>
public class ReconnectionTests
{
    private static readonly Locomotion Searching = new SearchingLocomotion("searching", Locomotion.Direct);
    private static readonly Locomotion Sampling = new SamplingLocomotion();

    private static NavWorld Scene(
        Manifest? manifest = null, MovementOptions? options = null, SimulationDuration? tolerance = null, int intervalMs = 100,
        Func<SimulationCoordinator, ActivityRuntime, ActivityGroup[]>? groups = null) => new(
        manifest ?? NavWorld.Square(),
        intervalMs: intervalMs,
        policies:
        [
            NavWorld.Walk() with { BlockedTolerance = tolerance },
            NavWorld.Walk("searching") with { Locomotion = "searching" },
            NavWorld.Walk("sampling") with { Locomotion = "sampling" },
        ],
        movement: (options ?? new MovementOptions()) with { Locomotions = [Searching, Sampling] },
        groups: groups);

    [Test]
    public async Task A_taken_arrival_position_of_a_region_is_reached_at_another_of_its_positions()
    {
        var world = Scene();
        var sitter = world.Actor(1200, 500);
        var actor = world.Actor(1000, 500);
        var receipt = world.Go(actor, NavDestination.Rectangle(world.Ground, 1190, 420, 1260, 580), "searching");

        world.Run(15);

        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Position(actor).X).IsBetween(1190, 1260);
        await Assert.That(world.Position(sitter)).IsEqualTo((1200, 500));
    }

    [Test]
    public async Task A_taken_crossing_of_a_doorway_is_passed_elsewhere_under_the_same_route_and_receipt()
    {
        // A wall with one wide opening; a body stands where the straight way goes through it.
        var world = Scene(NavWorld.Square().Restrict("ground", 800, 0, 900, 300).Restrict("ground", 800, 700, 900, 3000));
        world.Actor(850, 500);
        var actor = world.Actor(600, 500);
        var receipt = world.Go(actor, world.At(1300, 500), "searching");
        var route = 0L;
        var completed = false;
        for (var i = 0; i < 250; i++)
        {
            world.Run(0.1);
            var mover = world.Mover(actor);
            route = route == 0 ? mover.Route : route;
            completed |= mover.Maneuver.Search == LocalSearchOutcome.Complete;
        }

        await Assert.That(completed).IsTrue();
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Mover(actor).Route).IsEqualTo(route);
        await Assert.That(world.Current(actor)).IsEqualTo(receipt);
    }

    [Test]
    public async Task A_walked_path_that_is_stepped_on_is_dropped_under_the_same_receipt()
    {
        var world = Scene(NavWorld.Square().Restrict("ground", 800, 0, 900, 300).Restrict("ground", 800, 700, 900, 3000));
        world.Actor(850, 500);
        var actor = world.Actor(600, 500);
        var receipt = world.Go(actor, world.At(1300, 500), "searching");
        for (var i = 0; i < 200 && world.Mover(actor).Maneuver.Path.Count == 0; i++)
        {
            world.Run(0.1);
        }

        var path = world.Mover(actor).Maneuver.Path;
        await Assert.That(path.Count).IsGreaterThan(0);

        // Someone steps to just ahead of the walker, on the way it means to take.
        var (x, z) = world.Position(actor);
        var (nx, nz) = path[0];
        var length = Math.Sqrt(Math.Pow(nx - x, 2) + Math.Pow(nz - z, 2));
        var (bx, bz) = ((int)Math.Round(x + ((nx - x) / length * 62)), (int)Math.Round(z + ((nz - z) / length * 62)));
        world.Actor(bx, bz);
        world.Run(0.1);

        var after = world.Mover(actor).Maneuver.Path;
        await Assert.That(after.Count == 0 || after[0] != path[0]).IsTrue();
        await Assert.That(Math.Sqrt(Math.Pow(world.Position(actor).X - bx, 2) + Math.Pow(world.Position(actor).Z - bz, 2)))
            .IsGreaterThanOrEqualTo(60);
        await Assert.That(world.Current(actor)).IsEqualTo(receipt);
        world.Run(30);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task A_distant_next_waypoint_costs_a_small_search_window_nothing_more()
    {
        // One open field, the actor touching a body on its way; only how far the straight leg goes on differs.
        const int Far = 1_900_000;
        var options = new MovementOptions { SearchCells = 8 };
        async Task<(LocomotionStatistics Statistics, string Path, LocalSearchOutcome Outcome)> First(int goal)
        {
            var world = Scene(NavWorld.Square(2_000_000), options);
            world.Actor(700, 500);
            var actor = world.Actor(636, 500);
            world.Go(actor, world.At(goal, 500), "searching");
            for (var i = 0; i < 100 && world.Movement.LocomotionStatistics.Searches == 0; i++)
            {
                world.Run(0.1);
            }

            var (_, query) = world.Find(world.At(636, 500), world.At(goal, 500));
            var first = query.Waypoints.ToArray()[0];
            await Assert.That((first.X, first.Z)).IsEqualTo((goal, 500));
            var maneuver = world.Mover(actor).Maneuver;
            var path = string.Join(" ", Enumerable.Range(0, maneuver.Path.Count).Select(i => maneuver.Path[i]));
            return (world.Movement.LocomotionStatistics, path, maneuver.Search);
        }

        var near = await First(1500);
        var far = await First(Far);

        await Assert.That(far.Statistics.Searches).IsEqualTo(1);
        await Assert.That(far.Outcome).IsEqualTo(LocalSearchOutcome.Complete);
        await Assert.That((far.Outcome, far.Path)).IsEqualTo((near.Outcome, near.Path));
        await Assert.That(far.Statistics).IsEqualTo(near.Statistics);

        // A few marks, spaced a body apart, across a window 4.8 m wide; the leg is 19 km.
        await Assert.That(far.Statistics.Candidates).IsBetween(2, 20);
        await Assert.That(far.Statistics.PeakStepWork).IsLessThanOrEqualTo(options.SearchWork);
    }

    [Test]
    public async Task A_suspended_searcher_holds_no_allowance_and_the_active_ones_are_served()
    {
        ActivityGroup group = null!;
        var world = Scene(
            options: new MovementOptions { SearchAllowance = 4000, SearchWork = 4000 },
            groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var walk = group.Add(world.Movement.ForActivity(group).Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();

        // Two shut in the same way; the first asks first and is then suspended while waiting its turn.
        var actors = new EntityId[4];
        for (var i = 0; i < actors.Length; i++)
        {
            var z = 300 + (i * 500);
            world.Actor(700, z);
            actors[i] = world.Actor(636, z);
            world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actors[i], new MoveJob(1, world.At(1200, z), default, default)));
        }

        var waited = default(EntityId);
        for (var i = 0; i < 40 && waited == default; i++)
        {
            world.Run(0.1);
            waited = actors.FirstOrDefault(a => world.Mover(a).Maneuver.DeferredSince != default);
        }

        await Assert.That(waited).IsNotEqualTo(default(EntityId));
        world.Clock.Execute(world.Runtime.Suspend, waited);
        world.Run(20);

        foreach (var actor in actors.Where(a => a != waited))
        {
            await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Completed);
        }

        await Assert.That(world.Movement.LocomotionStatistics.PeakStepWork).IsLessThanOrEqualTo(4000);
        world.Clock.Execute(world.Runtime.Resume, waited);
        world.Run(20);
        await Assert.That(world.Clock.Execute(world.Runtime.Status, waited)).IsEqualTo(ActivityStatus.Completed);
    }

    [Test]
    public async Task Patience_counts_only_active_time_across_suspensions_before_and_after_the_first_step()
    {
        ActivityGroup group = null!;
        var world = Scene(groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var movement = world.Movement.ForActivity(group);
        var walk = group.Add(movement.Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        world.Actor(400, 500);
        var actor = world.Actor(338, 500);
        var patience = SimulationDuration.FromSeconds(3);
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(
            actor, new MoveJob(0, world.At(1200, 500), default, default) { Patience = patience }));

        MovementProgress Progress() => world.Clock.Execute(movement.Report, world.Current(actor)).Progress;
        SimulationDuration Unprogressed() => world.Clock.Now - Progress().Advanced;
        world.Run(1.05);
        var receipt = world.Current(actor);
        var run = world.Mover(actor).Owner;
        var before = Unprogressed();

        for (var pause = 0; pause < 2; pause++)
        {
            world.Clock.Execute(world.Runtime.Suspend, actor);
            world.Run(5.03);
            await Assert.That(Unprogressed()).IsEqualTo(before);
            await Assert.That(Progress().Stalled(world.Clock.Now, patience)).IsFalse();
            world.Clock.Execute(world.Runtime.Resume, actor);

            // Resumed, before any movement step has seen it.
            await Assert.That(Unprogressed()).IsEqualTo(before);
            world.Run(0.4);
            await Assert.That(Unprogressed()).IsEqualTo(before + SimulationDuration.FromMilliseconds(400));
            before = Unprogressed();
        }

        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Running);
        await Assert.That((world.Current(actor), world.Mover(actor).Owner)).IsEqualTo((receipt, run));
        await Assert.That(world.Mover(actor).Progress.Active).IsLessThanOrEqualTo(SimulationDuration.FromMilliseconds(1900));

        world.Run((patience - before).Microseconds / 1e6 - 0.2);
        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Running);
        world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(500));
        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Failed);
    }

    [Test]
    public async Task A_blocked_tolerance_is_not_spent_while_suspended()
    {
        ActivityGroup group = null!;
        var world = Scene(tolerance: SimulationDuration.FromSeconds(2), groups: (_, runtime) => [group = runtime.AddGroup("trips")]);
        var walk = group.Add(world.Movement.ForActivity(group).Define("walk-to", SimulationDuration.FromMilliseconds(100)));
        world.Runtime.Seal();
        world.Actor(400, 500);
        var actor = world.Actor(338, 500);
        world.Clock.Execute(walk.Start, new ActivityStart<MoveJob>(actor, new MoveJob(0, world.At(1200, 500), default, default)));
        world.Run(1);
        world.Clock.Execute(world.Runtime.Suspend, actor);
        world.Run(5);
        world.Clock.Execute(world.Runtime.Resume, actor);
        world.Run(0.5);
        await Assert.That(world.Inspect(world.Current(actor)).Terminal).IsFalse();
        world.Clock.AdvanceBy(SimulationDuration.FromMilliseconds(1500));
        await Assert.That(world.Clock.Execute(world.Runtime.Status, actor)).IsEqualTo(ActivityStatus.Failed);
    }

    [Test]
    public async Task A_context_of_another_content_is_a_qualified_refusal_and_changes_nothing()
    {
        var world = Scene();
        var foreign = NavWorld.Square().Load().Context("ground");
        await Assert.That(foreign.Value).IsEqualTo(world.Ground.Value);
        await Assert.That(foreign).IsNotEqualTo(world.Ground);
        var target = world.Actor(900, 900);
        var actor = world.Actor(300, 500);
        var other = world.Actor(300, 1500);
        var receipt = world.Acquire(actor);
        var walking = world.Go(other, world.At(800, 1500));
        var before = world.Mover(actor);

        foreach (var goal in new[]
        {
            NavDestination.At(new NavPoint(foreign, 500, 500)),
            NavDestination.Disc(new NavPoint(foreign, 500, 500), 50),
            NavDestination.Disc(world.At(0, 0), 50).RelativeTo(target, foreign),
        })
        {
            await Assert.That(world.Navigation.IsValid(goal)).IsFalse();
            await Assert.That(world.Edit(c => world.Navigation.Resolve(c, goal, out _))).IsEqualTo(RouteStatus.InvalidGoal);
            await Assert.That(world.Edit(c => world.Navigation.Plan(
                c, 0, world.At(300, 500), goal, new NavigationQuery(), new NavigationCorridor()))).IsEqualTo(RouteStatus.InvalidGoal);
            var refused = world.Clock.Execute(world.Movement.Destination, new MoveDestination(receipt, goal));
            await Assert.That(refused.Reason).IsEqualTo(MovementRejection.Invalid);
        }

        var away = new NavPoint(foreign, 300, 500);
        await Assert.That(world.Edit(c => world.Navigation.Plan(
            c, 0, away, world.At(500, 500), new NavigationQuery(), new NavigationCorridor()))).IsEqualTo(RouteStatus.InvalidStart);
        await Assert.That(world.Movement.EstimateCoarse(0, away, new NavPoint(foreign, 500, 500)).IsKnown).IsFalse();
        await Assert.That(world.Mover(actor)).IsEqualTo(before);
        world.Run(8);
        await Assert.That(world.Inspect(walking).Status).IsEqualTo(MovementStatus.Arrived);
    }

    [Test]
    public async Task The_oracle_sees_a_crossing_that_endpoints_miss()
    {
        SweptOracle.Track East(uint collides) => new(30, collides, 1, [(0, 0, 0), (1, 400, 0)]);
        SweptOracle.Track North(uint collides) => new(30, collides, 1, [(0, 200, -200), (1, 200, 200)]);

        // Both ends are far apart; at half time the two are on one spot.
        await Assert.That(SweptOracle.Penetration([East(1), North(1)], 0, 1)).IsEqualTo(60);
        await Assert.That(SweptOracle.Penetration([East(2), North(2)], 0, 1)).IsEqualTo(double.MinValue);

        // Already overlapping and only parting is allowed.
        SweptOracle.Track still = new(30, 1, 1, [(0, 0, 0)]);
        SweptOracle.Track leaving = new(30, 1, 1, [(0, 20, 0), (1, 200, 0)]);
        await Assert.That(SweptOracle.Penetration([still, leaving], 0, 1)).IsLessThanOrEqualTo(0);

        // Back in again after parting is not: the second stretch starts clear of each other.
        SweptOracle.Track back = new(30, 1, 1, [(0, 20, 0), (0.5, 200, 0), (1, 20, 0)]);
        await Assert.That(SweptOracle.Penetration([still, back], 0, 1)).IsEqualTo(40);

        // A path past a square whose ends are both clear of it.
        await Assert.That(SweptOracle.IntoSquare(East(1), (200, 30), 20, 0, 1)).IsEqualTo(20);
    }

    [Test]
    [Arguments("searching")]
    [Arguments("sampling")]
    public async Task Accepted_trajectories_of_crossing_crowds_never_penetrate_at_any_equal_time(string policy)
    {
        // Half second steps, so that whole crossings happen inside one batch.
        var world = Scene(intervalMs: 500);
        var paths = new Dictionary<EntityId, (double At, double X, double Z)[]>();
        world.Movement.Accepted = path => paths[path.Actor] = path.Points;

        // Different radii and categories: ghosts (8) are kept apart from nobody and name nobody.
        var actors = new List<(EntityId Id, int Radius, uint Collides, uint Categories)>();
        void Add(int x, int z, int gx, int gz, string definition, uint categories, uint collides, int radius)
        {
            var id = world.Actor(x, z, definition: definition, collides: collides);
            world.Interact(id, collides, radius);
            actors.Add((id, radius, collides, categories));
            world.Go(id, world.At(gx, gz), policy);
        }

        for (var i = 0; i < 4; i++)
        {
            Add(300, 420 + (i * 75), 900, 640 - (i * 75), "red", 2, 2 | 4, 30);
            Add(900, 430 + (i * 75), 300, 650 - (i * 75), "blue", 4, 2 | 4, i % 2 == 0 ? 20 : 30);
        }

        // Two that start inside one another, and two posts that only maps keep others off.
        Add(400, 800, 900, 800, "red", 2, 2 | 4, 30);
        Add(430, 800, 200, 800, "blue", 4, 2 | 4, 30);
        (double X, double Z)[] posts = [(600, 500), (520, 800)];
        foreach (var (px, pz) in posts)
        {
            world.Passive((int)px, (int)pz, definition: "blue");
        }

        Add(600, 200, 600, 900, "person", 1, 8, 30);
        Add(610, 900, 610, 200, "person", 1, 8, 30);

        var worst = double.MinValue;
        var through = false;
        var inside = double.MinValue;
        for (var step = 0; step < 60; step++)
        {
            var at = actors.Select(a => world.Position(a.Id)).ToArray();
            paths.Clear();
            var from = (world.Clock.Now - default(SimulationInstant)).Microseconds / 1e6;
            world.Run(0.5);
            var to = (world.Clock.Now - default(SimulationInstant)).Microseconds / 1e6;
            var tracks = actors.Select((a, i) => new SweptOracle.Track(
                a.Radius, a.Collides, a.Categories,
                paths.TryGetValue(a.Id, out var points) ? points : [(from, at[i].X, at[i].Z)])).ToList();

            // Every accepted path joins the committed pose before the step to the one after it.
            for (var i = 0; i < actors.Count; i++)
            {
                if (paths.TryGetValue(actors[i].Id, out var points))
                {
                    await Assert.That(((int)points[0].X, (int)points[0].Z)).IsEqualTo(at[i]);
                    await Assert.That(((int)points[^1].X, (int)points[^1].Z)).IsEqualTo(world.Position(actors[i].Id));
                }
                else
                {
                    await Assert.That(world.Position(actors[i].Id)).IsEqualTo(at[i]);
                }
            }

            worst = Math.Max(worst, SweptOracle.Penetration(tracks, from, to));
            foreach (var track in tracks.Where(t => (t.Collides & 4) != 0))
            {
                foreach (var post in posts)
                {
                    inside = Math.Max(inside, SweptOracle.IntoSquare(track, post, 20, from, to));
                }
            }
            through |= SweptOracle.Penetration(
                [.. tracks.Select(t => t with { Collides = uint.MaxValue, Categories = uint.MaxValue })], from, to) > 1;
        }

        await Assert.That(worst).IsLessThanOrEqualTo(1e-6);

        // Somebody came up to a post, and nobody into it.
        await Assert.That(inside).IsBetween(-10, 1e-6);

        // The unprotected pairs did pass through, so the oracle had something to find.
        await Assert.That(through).IsTrue();
    }
}
