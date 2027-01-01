using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Allocated and retained bytes of the whole process, which includes the writer thread.</summary>
[NotInParallel]
public class MemoryTests
{
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(1);

    // One warmed pass: values, sequences and the clock change, a point is closed and written.
    private static void Pass(Field game, PersistenceSession session, int round)
    {
        for (var i = 0; i < 20; i++)
        {
            game.Change(i * 900, (round * 100L) + i + 1);
        }

        game.Clock.AdvanceBy(Step);
        var target = game.Clock.Now;
        var status = session.Stream(64 * 1024);
        while (status.Point != target)
        {
            Thread.Yield();
            status = session.Stream(64 * 1024);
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

        public Churn()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            _values = world.RegisterComponent<long>("values");
            _lists = world.RegisterSequence<long>("lists");
            _pairs = world.RegisterRelationship<EntityId, EntityId, long>("pairs", EndpointPolicy.Historical, EndpointPolicy.Historical);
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

        public void Write(long round) => Clock.Execute(_write, round);

        public void Declare(SaveDeclaration save)
        {
            save.Saved(_values);
            save.Saved(_lists);
            save.Saved(_pairs);
        }

        public void AfterLoad(SimContext context)
        {
        }
    }

    private static long Least(Action measured)
    {
        var least = long.MaxValue;
        for (var attempt = 0; attempt < 5 && least > 0; attempt++)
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
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 16));
        void Passes()
        {
            for (var i = 0; i < 10; i++)
            {
                game.Write(++round);
                game.Clock.AdvanceBy(Step);
                var target = game.Clock.Now;
                var status = session.Stream(32 * 1024);
                while (status.Point != target)
                {
                    Thread.Yield();
                    status = session.Stream(32 * 1024);
                }
            }
        }

        for (var i = 0; i < 20; i++)
        {
            Passes();
        }

        await Assert.That(without).IsEqualTo(0);
        await Assert.That(Least(Write)).IsEqualTo(0);
        await Assert.That(Least(Passes)).IsEqualTo(0);
    }

    // Reported, not judged: what one pass copies and writes for a known change.
    [Test]
    public async Task The_bytes_of_one_pass_are_reported()
    {
        using var folder = new Folder();
        var game = new Field().Add(100_000);
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 64));
        var status = session.Stream(256 * 1024);
        long first = status.Copied, mostInOneCall = status.Copied;
        while (status.Point is null)
        {
            Thread.Sleep(1);
            status = session.Stream(256 * 1024);
            first += status.Copied;
            mostInOneCall = Math.Max(mostInOneCall, status.Copied);
        }

        long Wal() => new DirectoryInfo(folder.Recovery).GetFiles("*-wal").Sum(f => f.Length);

        // Let the log reach its steady size before measuring what one pass adds.
        const int Rows = 200;
        long copied = 0, written = 0, counted = 0;
        for (var pass = 0; pass < 20; pass++)
        {
            for (var i = 0; i < Rows; i++)
            {
                game.Change(i * 500, (pass * 1_000L) + i);
            }

            game.Clock.AdvanceBy(Step);
            var before = Wal();
            var bytes = 0L;
            do
            {
                status = session.Stream(256 * 1024);
                bytes += status.Copied;
                Thread.Yield();
            }
            while (status.Point != game.Clock.Now);

            if (Wal() > before)
            {
                (copied, written, counted) = (copied + bytes, written + Wal() - before, counted + 1);
            }
        }

        Console.WriteLine($"first point: {first} bytes copied, at most {mostInOneCall} in one call (budget {256 * 1024}, closing copy included)");
        Console.WriteLine(
            $"per pass of {Rows} changed 8 byte values: {copied / counted} bytes copied, {written / counted} bytes added to the log, " +
            $"{written / counted / (Rows * 8)} written per changed byte");
        await Assert.That(counted).IsGreaterThan(0);
    }

    [Test]
    public async Task Repeated_passes_retain_no_more_memory()
    {
        using var folder = new Folder();
        var game = new Field().Add(20_000);
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 16));
        for (var i = 0; i < 30; i++)
        {
            Pass(game, session, i);
        }

        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 30; i < 530; i++)
        {
            Pass(game, session, i);
        }

        var after = GC.GetTotalMemory(forceFullCollection: true);
        Console.WriteLine($"retained after 30 passes {before}, after 530 passes {after}");
        await Assert.That(after - before).IsLessThan(256 * 1024);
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
