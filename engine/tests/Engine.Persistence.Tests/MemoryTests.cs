using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Allocated and retained bytes of the whole process, which includes the writer thread.</summary>
[NotInParallel]
public class MemoryTests
{
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(1);

    // One warmed round: values and the clock change, the changes are captured and written.
    private static void Pass(Field game, PersistenceSession session, int round)
    {
        for (var i = 0; i < 20; i++)
        {
            game.Change(i * 900, (round * 100L) + i + 1);
        }

        game.Clock.AdvanceBy(Step);
        Commit(game.Clock, session);
    }

    // Until the current instant is committed and the capture is free again. Yields, so that waiting is not measured
    // as allocation of its own.
    private static void Commit(SimulationCoordinator clock, PersistenceSession session)
    {
        var status = session.Pump();
        while (status.Writer != WriterState.Idle || status.Instant != clock.Now)
        {
            if (status.Issue is { } issue)
            {
                throw new InvalidOperationException(issue.ToString());
            }

            Thread.Yield();
            status = session.Pump();
        }
    }

    // Writes of every kind through operations that themselves allocate nothing once warm.
    private sealed class Churn : IPersistentGame
    {
        private readonly ComponentStore<long> _values;
        private readonly SequenceStore<long> _lists;
        private readonly RelationshipStore<EntityId, EntityId, long> _pairs;
        private readonly Operation<long, CommitResult> _write;
        private readonly EntityId[] _ids = new EntityId[4_000];
        private readonly RequestQueue<long> _requests;
        private readonly ExecutionBatch _parallel = new();

        public Churn()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            _values = world.RegisterComponent<long>("values");
            _lists = world.RegisterSequence<long>("lists");
            _pairs = world.RegisterRelationship<EntityId, EntityId, long>("pairs", EndpointPolicy.Historical, EndpointPolicy.Historical);
            _requests = Clock.RegisterRequests<long>("requests");
            Clock.Handle(_requests, Operation.Define<long, CommitResult>(
                "churn.request", AccessSet.Of(), static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit)));
            foreach (var range in KeyRange.Partition(4_000, 4))
            {
                _parallel.Add(
                    Operation.Define<Unit, int>("churn.age", AccessSet.Of(Access.Write(_values, range)), (context, _) =>
                        context.Write(_values).Update(1L, static (EntityId _, ref long value, long by) => value += by)),
                    default);
            }

            _write = Operation.Define<long, CommitResult>(
                "churn",
                AccessSet.Of(Access.Structure(_values), Access.Structure(_lists), Access.Structure(_pairs)),
                (context, round) => context.Atomic((this, round), static (scope, s) =>
                {
                    var (game, round) = s;
                    var values = scope.Write(game._values);
                    var lists = scope.Write(game._lists);
                    var pairs = scope.Write(game._pairs);
                    for (var i = 0; i < game._ids.Length; i += 200)
                    {
                        var id = game._ids[i];
                        values.Set(id, round + i);
                        if (values.Has(game._ids[i + 1]))
                        {
                            values.Remove(game._ids[i + 1]);
                        }
                        else
                        {
                            values.Add(game._ids[i + 1], round);
                        }

                        if (lists.Count(id) > 3)
                        {
                            lists.Clear(id);
                        }

                        lists.Append(id, round);
                        if (pairs.Contains(id, game._ids[i + 2]))
                        {
                            pairs.Remove(id, game._ids[i + 2]);
                        }
                        else
                        {
                            pairs.Add(id, game._ids[i + 2], round);
                        }
                    }

                    return Decision.Commit;
                }));
            Clock.Setup(context =>
            {
                for (var i = 0; i < _ids.Length; i++)
                {
                    _ids[i] = context.CreateEntity();
                    context.Write(_values).Add(_ids[i], i);
                    context.Write(_lists).Attach(_ids[i], 8);
                }

                return 0;
            });
        }

        public SimulationCoordinator Clock { get; }

        public void Write(long round)
        {
            Clock.Execute(_write, round);
            Clock.Run(_parallel).ThrowIfFailed();

            // A request is scheduled, moved and withdrawn: its slot is reused with a new generation.
            var handle = Clock.Schedule(_requests, Clock.Now + SimulationDuration.FromSeconds(60), round);
            Clock.Reschedule(_requests, handle, Clock.Now + SimulationDuration.FromSeconds(90));
            Clock.Cancel(_requests, handle);
        }

        public void Declare(SaveDeclaration save)
        {
            save.Saved(_values);
            save.Saved(_lists);
            save.Saved(_pairs);
            save.Saved(_requests);
        }

        public void AfterLoad(SimContext context)
        {
        }
    }

    private static long Least(Action measured)
    {
        var least = long.MaxValue;
        // Workers of a parallel run are new threads now and then; the smallest of several rounds leaves that out.
        for (var attempt = 0; attempt < 20 && least > 0; attempt++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            measured();
            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        return least;
    }

    [Test]
    public async Task Warmed_writes_and_passes_allocate_nothing_with_persistence_attached()
    {
        using var folder = new Folder();
        var game = new Churn();
        var round = 0L;
        void Write()
        {
            for (var i = 0; i < 10; i++)
            {
                game.Write(++round);
            }
        }

        for (var i = 0; i < 20; i++)
        {
            Write();
        }

        var without = Least(Write);
        using var session = PersistenceSession.Attach(game, folder.Options());
        void Captures()
        {
            for (var i = 0; i < 10; i++)
            {
                game.Write(++round);
                game.Clock.AdvanceBy(Step);
                Commit(game.Clock, session);
            }
        }

        for (var i = 0; i < 20; i++)
        {
            Captures();
        }

        await Assert.That(without).IsEqualTo(0);
        await Assert.That(Least(Write)).IsEqualTo(0);
        await Assert.That(Least(Captures)).IsEqualTo(0);
    }

    [Test]
    public async Task Repeated_captures_retain_no_more_memory_and_no_more_rows()
    {
        using var folder = new Folder();
        var game = new Field().Add(20_000);
        using var session = PersistenceSession.Attach(game, folder.Options());
        for (var i = 0; i < 30; i++)
        {
            Pass(game, session, i);
        }

        var buffers = session.Status.BufferBytes;
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 30; i < 530; i++)
        {
            Pass(game, session, i);
        }

        var after = GC.GetTotalMemory(forceFullCollection: true);
        Console.WriteLine($"retained after 30 captures {before}, after 530 captures {after}, capture buffers {buffers}");
        await Assert.That(after - before).IsLessThan(256 * 1024);
        await Assert.That(session.Status.BufferBytes).IsEqualTo(buffers);

        var path = session.RecoveryPath;
        session.Dispose();
        using var connection = Sqlite.Open(path, Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly);

        // One row for each value and entity, however often each was written.
        await Assert.That(Sqlite.Scalar(connection, "SELECT count(*) FROM record")).IsEqualTo(40_000L);
    }

    [Test]
    public async Task A_load_leaves_no_second_copy_of_the_state()
    {
        using var folder = new Folder();
        const int Size = 300_000;
        var path = new Field().Add(Size).SaveOnce(folder);

        // A game composed and populated the ordinary way holds the ids of its entities beside the stores.
        var start = GC.GetTotalMemory(forceFullCollection: true);
        var original = new Field().Add(Size);
        var ordinary = GC.GetTotalMemory(forceFullCollection: true) - start;
        GC.KeepAlive(original);
        original = null;

        start = GC.GetTotalMemory(forceFullCollection: true);
        var loaded = Saves.Loaded(path, () => new Field());
        var retained = GC.GetTotalMemory(forceFullCollection: true) - start;
        GC.KeepAlive(loaded);

        Console.WriteLine($"retained: populated {ordinary}, loaded {retained}");
        await Assert.That(retained).IsLessThan(ordinary + (ordinary / 5));
    }
}
