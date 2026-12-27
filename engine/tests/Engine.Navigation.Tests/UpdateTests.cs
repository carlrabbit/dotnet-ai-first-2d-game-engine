namespace Engine.Navigation.Tests;

public class UpdateTests
{
    /// <summary>One 100 cm wide doorway through a wall at x 1000.</summary>
    private static Manifest Doorway() => NavWorld.Square()
        .Restrict("ground", 1000, 0, 1100, 1000)
        .Restrict("ground", 1000, 1100, 1100, 3000);

    private static (NavWorld World, NavPoint A, NavPoint B) Scene()
    {
        var world = new NavWorld(Doorway(), options: new NavigationOptions(NavWorld.Small));
        return (world, world.At(500, 1050), world.At(1600, 1050));
    }

    private static bool Current(NavWorld world, NavigationQuery query) =>
        world.Edit(c => world.Navigation.IsCurrent(c, 0, query.Dependencies));

    [Test]
    public async Task Closing_and_reopening_changes_the_next_route_and_stales_the_held_one()
    {
        var (world, a, b) = Scene();
        var (before, held) = world.Find(a, b);
        var crate = world.Structure("crate", 1050, 1050);
        var closed = world.Navigation.Statistics.SummariesDropped;
        await Assert.That(before).IsEqualTo(RouteStatus.Success);
        await Assert.That(Current(world, held)).IsFalse();
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);

        world.Edit(c =>
        {
            c.Write(world.Bodies).Set(crate, c.Read(world.Bodies).Get(crate) with { Position = new WorldPosition(2500, 0, 2500) });
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
        var after = world.Navigation.Statistics;

        // Only regions near the doorway and the new place are dropped, of the 64 covering the square.
        await Assert.That(closed).IsBetween(1, 6);
        await Assert.That(after.SummariesDropped - closed).IsBetween(1, 12);
    }

    [Test]
    public async Task State_membership_context_and_destruction_updates_are_seen()
    {
        var (world, a, b) = Scene();
        var gate = world.Structure("gate", 1025, 1050);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);

        void Shut(int state) => world.Edit(c =>
        {
            c.Write(world.Bodies).Set(gate, c.Read(world.Bodies).Get(gate) with { State = state, Position = new WorldPosition(1025, 0, 750) });
            return true;
        });
        Shut(1);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);
        world.Edit(c =>
        {
            c.Write(world.Navigation.Members).Remove(gate);
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
        world.Edit(c =>
        {
            c.Write(world.Navigation.Members).Add(gate, world.Navigation.Structural(world.Ground));
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);
        world.Edit(c =>
        {
            c.DestroyEntity(gate);
            return true;
        });
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task A_rolled_back_change_leaves_geometry_and_held_routes_alone()
    {
        var (world, a, b) = Scene();
        var (_, held) = world.Find(a, b);
        var before = world.Navigation.Statistics;
        var failed = false;
        try
        {
            world.Edit<bool>(c =>
            {
                var id = c.CreateEntity();
                c.Write(world.Bodies).Add(id, new SpatialBody(new WorldPosition(1050, 0, 1050), default, NavWorld.Catalog.Id("crate")));
                c.Write(world.Navigation.Members).Add(id, world.Navigation.Structural(world.Ground));
                throw new InvalidOperationException("undo");
            });
        }
        catch (InvalidOperationException)
        {
            failed = true;
        }

        await Assert.That(failed && Current(world, held)).IsTrue();
        await Assert.That(world.Navigation.Statistics.SummariesDropped).IsEqualTo(before.SummariesDropped);
    }

    [Test]
    public async Task Moving_actors_and_unrelated_categories_never_rebuild()
    {
        var (world, a, b) = Scene();
        var actor = world.Actor(1050, 1050);
        var (_, held) = world.Find(a, b);
        var before = world.Navigation.Statistics;
        world.Edit(c =>
        {
            c.Write(world.Bodies).Set(actor, c.Read(world.Bodies).Get(actor) with { Position = new WorldPosition(1500, 0, 1500) });
            return true;
        });
        var after = world.Find(a, b).Query;
        await Assert.That(Current(world, held)).IsTrue();
        await Assert.That(world.Navigation.Statistics.SummariesDropped).IsEqualTo(before.SummariesDropped);
        await Assert.That(world.Navigation.Statistics.SummariesBuilt).IsEqualTo(before.SummariesBuilt);
    }

    [Test]
    public async Task A_committed_query_refuses_staged_structural_changes()
    {
        var (world, a, b) = Scene();
        var crate = world.Structure("crate", 2500, 2500);
        var code = string.Empty;
        try
        {
            world.Edit(c =>
            {
                c.Write(world.Bodies).Set(crate, c.Read(world.Bodies).Get(crate) with { Position = new WorldPosition(1050, 0, 1050) });
                c.Write(world.Navigation.Members);
                return world.Navigation.Find(c, 0, a, b, new NavigationQuery());
            });
        }
        catch (SimulationException exception)
        {
            code = exception.Code;
        }

        await Assert.That(code).IsEqualTo("navigation.staged");
    }

    [Test]
    public async Task A_writer_of_one_participating_store_must_claim_the_others()
    {
        var (world, _, _) = Scene();
        var crate = world.Structure("crate", 2500, 2500);
        var blind = Composed.Atomic<EntityId>("test.blind", AccessSet.Of(Access.Write(world.Bodies)), (context, id) =>
        {
            var bodies = context.Write(world.Bodies);
            bodies.Set(id, bodies.Get(id) with { Position = new WorldPosition(1050, 0, 1050) });
            return Decision.Commit;
        });
        var result = string.Empty;
        try
        {
            result = world.Clock.Execute(blind, crate).Reason ?? string.Empty;
        }
        catch (SimulationException exception)
        {
            result = exception.Code;
        }

        await Assert.That(result).IsEqualTo("access.undeclared");
        await Assert.That(world.Position(crate)).IsEqualTo((2500, 2500));
    }

    [Test]
    public async Task A_direct_and_a_bulk_write_both_invalidate()
    {
        var (world, a, b) = Scene();
        var crate = world.Structure("crate", 2500, 2500);
        world.Find(a, b);
        var access = AccessSet.Union(AccessSet.Of(Access.Write(world.Bodies)), AccessSet.Of(Access.Read(world.Navigation.Members)));
        var direct = Operation.Define<EntityId, bool>("test.direct", access, (context, id) =>
        {
            var bodies = context.Write(world.Bodies);
            bodies.Set(id, bodies.Get(id) with { Position = new WorldPosition(1050, 0, 1050) });
            return true;
        });
        world.Clock.Execute(direct, crate);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Unreachable);

        var bulk = Operation.Define<int, bool>("test.bulk", access, (context, x) =>
        {
            context.Write(world.Bodies).Update(x, static (EntityId _, ref SpatialBody body, int x) =>
                body = body with { Position = new WorldPosition(x, 0, 2500) });
            return true;
        });
        world.Clock.Execute(bulk, 2500);
        await Assert.That(world.Find(a, b).Status).IsEqualTo(RouteStatus.Success);
    }

    [Test]
    public async Task Concurrent_readers_agree()
    {
        var (world, a, b) = Scene();
        world.Structure("crate", 1500, 1500);
        var (_, expected) = world.Find(a, b);
        var route = expected.Waypoints.ToArray();
        world.Structure("crate", 2500, 2500); // Regions are rebuilt under contention too.
        var find = Operation.Define<NavigationQuery, RouteStatus>(
            "test.find", world.Navigation.ReadAccess, (context, query) => world.Navigation.Find(context, 0, a, b, query));
        var queries = Enumerable.Range(0, 32).Select(_ => new NavigationQuery()).ToArray();
        using var batch = new ExecutionBatch();
        foreach (var query in queries)
        {
            batch.Add(find, query);
        }

        var result = world.Clock.Run(batch, default, ExecutionMode.Parallel);
        await Assert.That(result.Succeeded).IsEqualTo(queries.Length);
        await Assert.That(queries.All(q => q.Waypoints.SequenceEqual(route))).IsTrue();
    }
}
