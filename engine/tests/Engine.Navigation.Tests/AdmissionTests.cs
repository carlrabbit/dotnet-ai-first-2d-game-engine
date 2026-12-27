namespace Engine.Navigation.Tests;

/// <summary>
/// The invalidation participant keeps one buffer between collecting and publishing. Admission is what makes
/// that safe: a commit that touches either input excludes every other one.
/// </summary>
public class AdmissionTests
{
    private const int Region = 400;

    private static int inside;
    private static int most;

    [Test]
    public async Task A_writer_claiming_only_part_of_an_input_store_cannot_write_it()
    {
        var world = new NavWorld(NavWorld.Square(), options: new NavigationOptions(Region));
        var crates = new[] { world.Structure("crate", 200, 200), world.Structure("crate", 1800, 1800) };
        var members = world.Navigation.Members;

        // Disjoint key ranges would be admitted together, so neither may mutate.
        foreach (var crate in crates)
        {
            var part = AccessSet.Of(Access.Write(members, new KeyRange(crate.Index, crate.Index + 1)), Access.Read(world.Bodies));
            var write = Composed.Atomic<EntityId>("test.part", part, (context, id) =>
            {
                context.Write(members).Set(id, world.Navigation.Structural(world.Ground));
                return Decision.Commit;
            });
            var code = string.Empty;
            try
            {
                code = world.Clock.Execute(write, crate).Reason ?? string.Empty;
            }
            catch (SimulationException exception)
            {
                code = exception.Code;
            }

            await Assert.That(code).IsEqualTo("access.undeclared");
        }
    }

    [Test]
    public async Task Parallel_writers_of_either_input_never_overlap_and_lose_no_invalidation()
    {
        var world = new NavWorld(NavWorld.Square(3200), options: new NavigationOptions(Region));
        var members = world.Navigation.Members;
        var crates = Enumerable.Range(0, 8).Select(i => world.Structure("crate", 200 + (i * Region), 200)).ToArray();
        world.Find(world.At(100, 600), world.At(3100, 600));
        foreach (var i in Enumerable.Range(0, 8))
        {
            world.Find(world.At(100 + (i * Region), 100), world.At(100 + (i * Region), 100));
        }

        // Even writers change poses, odd writers change associations; every third one is rolled back.
        Operation<(int, EntityId), CommitResult> Writer(bool bodies) => Composed.Atomic<(int Index, EntityId Id)>(
            bodies ? "test.bodies" : "test.members",
            AccessSet.Of(
                bodies ? Access.Write(world.Bodies) : Access.Read(world.Bodies),
                bodies ? Access.Read(members) : Access.Write(members)),
            (context, args) =>
            {
                var now = Interlocked.Increment(ref inside);
                int seen;
                while ((seen = Volatile.Read(ref most)) < now && Interlocked.CompareExchange(ref most, now, seen) != seen)
                {
                }

                if (bodies)
                {
                    var store = context.Write(world.Bodies);
                    var body = store.Get(args.Id);
                    store.Set(args.Id, body with { Position = body.Position with { Z = body.Position.Z + 50 } });
                }
                else
                {
                    context.Write(members).Set(args.Id, world.Navigation.Actor(world.Ground));
                }

                Thread.Sleep(5);
                Interlocked.Decrement(ref inside);
                return args.Index % 3 == 2 ? Decision.Reject("test.rollback") : Decision.Commit;
            });

        var (moves, detaches) = (Writer(true), Writer(false));
        (inside, most) = (0, 0);
        var before = world.Navigation.Statistics.RegionsInvalidated;
        using var batch = new ExecutionBatch();
        for (var i = 0; i < crates.Length; i++)
        {
            batch.Add(i % 2 == 0 ? moves : detaches, (i, crates[i]));
        }

        var result = world.Clock.Run(batch, default, ExecutionMode.Parallel);

        await Assert.That(result.Failed).IsEqualTo(0);
        await Assert.That(most).IsEqualTo(1);

        // Six commits (2 and 5 are rolled back), each in its own column of regions.
        await Assert.That(world.Navigation.Statistics.RegionsInvalidated - before).IsGreaterThanOrEqualTo(6);
        for (var i = 0; i < crates.Length; i++)
        {
            // A detached crate no longer obstructs; a moved or rolled back one still does where it is.
            var z = world.Position(crates[i]).Z;
            var detached = i % 2 == 1 && i % 3 != 2;
            await Assert.That(world.Clear(200 + (i * Region), z, 200 + (i * Region), z)).IsEqualTo(detached);
        }
    }
}
