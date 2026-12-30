namespace Engine.Navigation.Tests;

/// <summary>A crossing is a traversal boundary of a route, whatever the shape of the walk around it.</summary>
public class JourneyTests
{
    private readonly struct Takes(int? seconds) : IConnectionDurations
    {
        public SimulationDuration? Duration(int connection) =>
            seconds is { } s ? SimulationDuration.FromSeconds(s) : null;
    }

    // Walls cross the strip, so that only the links lead on; everything lies on one straight line.
    private static NavWorld Walled(bool twice)
    {
        var manifest = new Manifest()
            .Domain("land", "ground", Manifest.Box(0, 0, 1000, 1000))
            .Restrict("ground", 500, 0, 510, 1000)
            .Connect("over", "ground", (400, 500), "ground", (600, 500));
        if (twice)
        {
            manifest.Restrict("ground", 700, 0, 710, 1000).Connect("again", "ground", (600, 500), "ground", (800, 500));
        }

        string[] links = twice ? ["over", "again"] : ["over"];
        return new NavWorld(manifest, [NavWorld.Walker(connections: links)]);
    }

    private static (Journey Journey, RouteWaypoint[] Route) Timed(NavWorld world, int from, int to, int? crossing)
    {
        var found = world.Find(world.At(from, 500), world.At(to, 500));
        if (found.Status != RouteStatus.Success)
        {
            throw new InvalidOperationException($"{found.Status}");
        }

        var route = found.Query.Waypoints.ToArray();
        return (world.Movement.EstimateRoute(0, world.At(from, 500), route, new Takes(crossing)), route);
    }

    [Test]
    public async Task A_collinear_crossing_keeps_both_ends_and_counts_its_duration_once()
    {
        var world = Walled(twice: false);
        var (journey, route) = Timed(world, 100, 900, 3);
        await Assert.That(route.Select(p => (p.X, p.Connection)).ToArray())
            .IsEquivalentTo(new[] { (400d, 0), (600d, -1), (900d, -1) });
        await Assert.That((journey.Basis, journey.Length, journey.Duration))
            .IsEqualTo((JourneyBasis.Route, 600d, SimulationDuration.FromSeconds(9)));
        await Assert.That(Timed(world, 100, 900, null).Journey.IsKnown).IsFalse();
        await Assert.That(Timed(world, 100, 900, -1).Journey.IsKnown).IsFalse();

        // Ending where the crossing ends, and ending before it: the one is crossed, the other is not.
        await Assert.That(Timed(world, 100, 600, 3).Journey.Duration).IsEqualTo(SimulationDuration.FromSeconds(6));
        await Assert.That(Timed(world, 100, 400, null).Journey.Duration).IsEqualTo(SimulationDuration.FromSeconds(3));
    }

    [Test]
    public async Task Consecutive_crossings_are_each_counted_and_an_incomplete_one_is_unknown()
    {
        var world = Walled(twice: true);
        var (journey, route) = Timed(world, 100, 900, 3);
        await Assert.That(route.Select(p => p.X).ToArray()).IsEquivalentTo(new[] { 400d, 600d, 800d, 900d });
        await Assert.That(journey.Duration).IsEqualTo(SimulationDuration.FromSeconds(3 + 3 + 3 + 1));

        var start = world.At(100, 500);
        RouteWaypoint[] entryOnly = [route[0]];
        RouteWaypoint[] wrongExit = [route[0], route[3]];
        await Assert.That(world.Movement.EstimateRoute(0, start, entryOnly, new Takes(3)).IsKnown).IsFalse();
        await Assert.That(world.Movement.EstimateRoute(0, start, wrongExit, new Takes(3)).IsKnown).IsFalse();
    }

    [Test]
    public async Task Walking_still_stops_at_the_entry_and_goes_on_from_the_exit()
    {
        var world = Walled(twice: false);
        var actor = world.Actor(100, 500);
        var receipt = world.Go(actor, world.At(900, 500));
        world.Run(5);
        var state = world.Inspect(receipt);
        await Assert.That((state.Status, world.Position(actor))).IsEqualTo((MovementStatus.AwaitingTransition, (400, 500)));
        await Assert.That(world.Clock.Execute(
            world.Movement.CompleteTransition, new TransitionCompletion(receipt, state.Transition)).IsCommitted).IsTrue();
        await Assert.That(world.Position(actor)).IsEqualTo((600, 500));
        world.Run(5);
        await Assert.That((world.Inspect(receipt).Status, world.Position(actor))).IsEqualTo((MovementStatus.Arrived, (900, 500)));
    }
}
