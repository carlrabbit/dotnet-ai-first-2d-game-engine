namespace Engine.Navigation.Tests;

/// <summary>The bounded local search by itself, over authored walls and observed bodies.</summary>
public class LocalSearchTests
{
    private const int Half = 12;

    /// <summary>Structure as a predicate over segments; the search and the policy see nothing else.</summary>
    private sealed class Walls(Func<double, double, double, double, bool> clear) : ILocalGeometry
    {
        public bool Clear(SimContext context, double x0, double z0, double x1, double z1) => clear(x0, z0, x1, z1);

        public LocalSearchOutcome Search(in LocomotionContext context) => throw new NotSupportedException();

        public void Count()
        {
        }
    }

    private sealed record Result(LocalSearchOutcome Outcome, List<(int X, int Z)> Path, long Work, bool Reconnect);

    private static LocalObservation Body(double x, double z, int radius = NavWorld.Radius) =>
        new(default, x, z, 0, 0, radius, 1, true);

    /// <summary>One search from the origin toward a goal, offered as the guidance would offer it.</summary>
    private static Result Solve(
        LocalGrid grid, (int X, int Z) goal, LocalObservation[] bodies, Func<double, double, double, double, bool>? clear = null,
        int limit = 1_000_000) =>
        new SimulationWorld().Coordinate().Setup(sim =>
        {
            var memory = new Maneuver();
            var geometry = new Walls(clear ?? (static (_, _, _, _) => true));
            var context = new LocomotionContext(sim, geometry, ref memory)
            {
                Radius = NavWorld.Radius,
                TargetX = goal.X,
                TargetZ = goal.Z,
                Observations = bodies,
            };
            var before = grid.Work;
            grid.Begin(in context, Half, limit);
            grid.Offer(in context, goal.X, goal.Z, 0, goal.X, goal.Z);
            var reach = grid.Reach - grid.Cell;
            var scale = Math.Min(1, reach / context.Distance);
            var outcome = grid.Solve(in context, goal.X * scale, goal.Z * scale);
            var path = Enumerable.Range(0, memory.Path.Count).Select(i => memory.Path[i]).ToList();
            return new Result(outcome, path, grid.Work - before, memory.Reconnect);
        });

    /// <summary>The least distance of the kept way from any body.</summary>
    private static double Clearance(List<(int X, int Z)> path, LocalObservation[] bodies)
    {
        var least = double.MaxValue;
        var (x, z) = (0, 0);
        foreach (var (nx, nz) in path)
        {
            for (var t = 0.0; t <= 1.0005; t += 0.001)
            {
                double px = x + ((nx - x) * t), pz = z + ((nz - z) * t);
                foreach (var body in bodies)
                {
                    least = Math.Min(least, Math.Sqrt(Math.Pow(px - body.X, 2) + Math.Pow(pz - body.Z, 2)) - body.Radius);
                }
            }

            (x, z) = (nx, nz);
        }

        return least;
    }

    [Test]
    public async Task A_complete_path_ends_at_an_offered_goal_and_a_window_proxy_is_only_partial()
    {
        var grid = new LocalGrid();
        LocalObservation[] bodies = [Body(120, 0)];

        var complete = Solve(grid, (240, 0), bodies);
        await Assert.That((complete.Outcome, complete.Reconnect, complete.Path[^1])).IsEqualTo((LocalSearchOutcome.Complete, true, (240, 0)));
        await Assert.That(Clearance(complete.Path, bodies)).IsGreaterThanOrEqualTo(NavWorld.Radius - 1e-6);

        // The goal lies far outside the window: whatever is kept toward it is no reconnection.
        var proxied = Solve(grid, (5000, 0), bodies);
        await Assert.That((proxied.Outcome, proxied.Reconnect)).IsEqualTo((LocalSearchOutcome.Partial, false));
        await Assert.That(proxied.Path[^1].X).IsGreaterThan(120);
    }

    [Test]
    public async Task A_way_with_more_corners_than_are_kept_is_partial_and_its_end_is_nearer()
    {
        // A serpentine: three walls, open alternately above and below, between the start and the goal.
        static bool Clear(double x0, double z0, double x1, double z1)
        {
            for (var t = 0.0; t <= 1.0005; t += 0.02)
            {
                double x = x0 + ((x1 - x0) * t), z = z0 + ((z1 - z0) * t);
                if ((x is > 40 and < 50 && z < 150) || (x is > 130 and < 140 && z > -150) || (x is > 220 and < 230 && z < 150) ||
                    Math.Abs(z) > 200 || x < -10)
                {
                    return false;
                }
            }

            return true;
        }

        var found = Solve(new LocalGrid(), (330, 0), [], Clear);

        await Assert.That((found.Outcome, found.Reconnect)).IsEqualTo((LocalSearchOutcome.Partial, false));
        await Assert.That(found.Path.Count).IsEqualTo(LocalPath.Capacity);
        var (x, z) = found.Path[^1];
        await Assert.That(Math.Sqrt(Math.Pow(330 - x, 2) + (z * z))).IsLessThan(300);
        var (fx, fz) = (0, 0);
        foreach (var (nx, nz) in found.Path)
        {
            await Assert.That(Clear(fx, fz, nx, nz)).IsTrue();
            (fx, fz) = (nx, nz);
        }
    }

    [Test]
    public async Task An_edge_crossing_a_body_is_refused_although_both_its_ends_are_open()
    {
        // Structure leaves one way: out, one diagonal step, and up to the goal. A body sits beside the diagonal.
        static bool Clear(double x0, double z0, double x1, double z1) =>
            ((double, double, double, double))(x0, z0, x1, z1) is (0, 0, 30, 0) or (30, 0, 60, 30) or (60, 30, 60, 60) ||
            (x0 == x1 && z0 == z1);
        var body = Body(86.5, -26.5);
        foreach (var (x, z) in new[] { (30.0, 0.0), (60.0, 30.0), (60.0, 60.0) })
        {
            await Assert.That(Math.Sqrt(Math.Pow(x - body.X, 2) + Math.Pow(z - body.Z, 2))).IsGreaterThan(61);
        }

        await Assert.That(Solve(new LocalGrid(), (60, 60), [], Clear).Outcome).IsEqualTo(LocalSearchOutcome.Complete);
        var refused = Solve(new LocalGrid(), (60, 60), [body], Clear);
        await Assert.That(refused.Outcome).IsNotEqualTo(LocalSearchOutcome.Complete);
        await Assert.That(Clearance(refused.Path, [body])).IsGreaterThanOrEqualTo(NavWorld.Radius - 1e-6);
    }

    [Test]
    public async Task No_allowance_is_ever_passed_and_every_kept_way_is_clear_of_every_body()
    {
        var grid = new LocalGrid();
        var random = new Random(7);
        var outcomes = new HashSet<LocalSearchOutcome>();
        for (var i = 0; i < 400; i++)
        {
            var bodies = new LocalObservation[random.Next(0, 80)];
            for (var b = 0; b < bodies.Length; b++)
            {
                var (x, z) = (random.Next(-300, 301), random.Next(-300, 301));
                bodies[b] = Body((x * x) + (z * z) < 3700 ? x + 120 : x, z);
            }

            var limit = i % 3 == 0 ? random.Next(1, 200) : i % 3 == 1 ? random.Next(200, 3000) : random.Next(3000, 40_000);
            var result = Solve(grid, (random.Next(150, 350), random.Next(-200, 201)), bodies, limit: limit);
            outcomes.Add(result.Outcome);
            await Assert.That(result.Work).IsLessThanOrEqualTo(limit);
            if (result.Path.Count > 0)
            {
                // Whole centimetre corners of cells and goals: no body nearer than physical authority allows.
                await Assert.That(Clearance(result.Path, bodies)).IsGreaterThanOrEqualTo(NavWorld.Radius - 0.01);
            }
        }

        await Assert.That(outcomes).Contains(LocalSearchOutcome.Complete);
        await Assert.That(outcomes).Contains(LocalSearchOutcome.Partial);
        await Assert.That(outcomes).Contains(LocalSearchOutcome.Exhausted);
    }
}
