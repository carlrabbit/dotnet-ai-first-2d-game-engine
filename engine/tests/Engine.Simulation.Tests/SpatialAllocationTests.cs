namespace Engine.Simulation.Tests;

/// <summary>Warmed local queries and movement, including commit and caller work, allocate nothing.</summary>
public sealed class SpatialAllocationTests
{
    private const int Count = 200;

    [Test]
    public async Task QueriesPlacementChecksAndEveryMovementPathAllocateNothing()
    {
        var yard = new Yard(cellSize: 100);
        var ids = Enumerable.Range(0, Count).Select(i => yard.Spawn(Yard.At("crate", i % 20 * 150, i / 20 * 150))).ToArray();
        var results = new SpatialResults();
        var turn = 0;

        // Bodies sweep back and forth, so that cells are emptied, reclaimed and occupied again.
        SpatialBody Target(int i, int step) => Yard.At("crate", (i % 20 * 150) + (step % 8 * 90) - 300, (i / 20 * 150) + (step % 3 * 70), step % 7 * 33);

        var move = Operation.Define<int, int>("move", AccessSet.Of(Access.Write(yard.Bodies)), (context, step) =>
        {
            var bodies = context.Write(yard.Bodies);
            for (var i = 0; i < 20; i++)
            {
                bodies.Set(ids[(i + step) % Count], Target((i + step) % Count, step));
            }

            return 0;
        });
        AtomicBody<(int Step, SpatialResults Results)> placeBody = (context, args) =>
        {
            var at = args.Step % Count;
            var wanted = Target(at, args.Step + 1);
            var reader = context.Spatial(yard.Bodies);
            reader.FindOverlaps(in wanted, Yard.Solid, Yard.Solid, args.Results, ids[at]);
            context.Write(yard.Bodies).Set(ids[at], wanted);
            reader.QueryRadius(wanted.Position, 500, args.Results);
            return Decision.Commit;
        };
        var place = Operation.Define<(int, SpatialResults), CommitResult>(
            "place", AccessSet.Of(Access.Write(yard.Bodies)), (context, args) => context.Atomic(args, placeBody));
        UpdateBody<SpatialBody, int> nudge = static (EntityId _, ref SpatialBody body, int by) =>
            body = body with { Position = body.Position with { Y = by } };
        var sweep = Operation.Define<int, int>(
            "sweep", AccessSet.Of(Access.Write(yard.Bodies)), (context, y) => context.Write(yard.Bodies).Update(y, nudge));
        var query = Operation.Define<SpatialResults, int>("query", AccessSet.Of(Access.Read(yard.Bodies)), (context, into) =>
        {
            var reader = context.Spatial(yard.Bodies);
            reader.Query(new SpatialArea(0, 0, 600, 600), into);
            reader.QueryRadius(new WorldPosition(900, 0, 400), 350, into);
            reader.FindOverlaps(Yard.At("ell", 700, 300, 15), Yard.Solid, Yard.Solid, into);
            reader.Query(new SpatialArea(-1_000_000, -1_000_000, 1_000_000, 1_000_000), into); // walks bodies
            return into.Count;
        });

        void Tick()
        {
            for (var i = 0; i < 100; i++, turn++)
            {
                yard.World.Execute(move, turn);
                yard.World.Execute(place, (turn, results));
                yard.World.Execute(query, results);
                if (turn % 10 == 0)
                {
                    yard.World.Execute(sweep, turn % 40);
                }
            }
        }

        // One thread, so that its pooled frames and boundary stack are the measured ones.
        long allocated = -1;
        var thread = new Thread(() =>
        {
            for (var warm = 0; warm < 30; warm++)
            {
                Tick();
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var round = 0; round < 10; round++)
            {
                Tick();
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });
        thread.Start();
        thread.Join();

        await Assert.That(allocated).IsEqualTo(0L);
        await Assert.That(results.Count).IsEqualTo(Count);
    }
}
