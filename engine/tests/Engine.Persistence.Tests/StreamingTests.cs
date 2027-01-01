using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>A world whose size and activity are chosen apart: many values lie still, some change.</summary>
internal sealed class Field : IPersistentGame
{
    private readonly ComponentStore<long> _values;
    private readonly SequenceStore<long> _lists;
    private readonly List<EntityId> _ids = [];

    public Field()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _values = world.RegisterComponent<long>("values");
        _lists = world.RegisterSequence<long>("lists");
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_values);
        save.Saved(_lists);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Field Add(int count)
    {
        Clock.Setup(context =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = context.CreateEntity();
                context.Write(_values).Add(id, i);
                _ids.Add(id);
            }

            return 0;
        });
        return this;
    }

    public void Change(int entity, long value) => Clock.Setup(context =>
    {
        context.Write(_values).Set(_ids[entity], value);
        return 0;
    });

    public void Destroy(int entity) => Clock.Setup(context => context.DestroyEntity(_ids[entity]));

    public void AppendMany(int entity, int count) => Clock.Setup(context =>
    {
        var lists = context.Write(_lists);
        if (!lists.Has(_ids[entity]))
        {
            lists.Attach(_ids[entity], count);
        }

        for (var i = 0; i < count; i++)
        {
            lists.Append(_ids[entity], i);
        }

        return 0;
    });

    public void Append(int entity, long value, int reserve = 0) => Clock.Setup(context =>
    {
        var lists = context.Write(_lists);
        if (!lists.Has(_ids[entity]))
        {
            lists.Attach(_ids[entity], reserve);
        }
        else if (reserve > 0)
        {
            lists.Reserve(_ids[entity], reserve);
        }

        lists.Append(_ids[entity], value);
        return 0;
    });
}

public class StreamingTests
{
    private static string Difference(Field expected, Field actual) =>
        Dumps.Differences(WorldDump.Of(expected.Clock), WorldDump.Of(actual.Clock));

    /// <summary>Calls until a point later than <paramref name="after"/> is written.</summary>
    private static StreamStatus Until(PersistenceSession session, Func<StreamStatus, bool> done, int budget = 64 * 1024)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var status = session.Stream(budget);
            if (done(status))
            {
                return status;
            }

            if (started.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new InvalidOperationException($"Not reached: {status}");
            }

            Thread.Sleep(1);
        }
    }

    /// <summary>The point the recovery file of a session would load, read from a session that ended like a crash.</summary>
    private static Field Recovered(Folder folder)
    {
        var file = SavedFile.FindRecovery(folder.Recovery).Single();
        return Saves.Loaded(file.Path, () => new Field());
    }

    private static void Advance(Field field) => field.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));

    [Test]
    public async Task A_closed_point_equals_the_instant_whatever_changed_during_the_pass()
    {
        using var folder = new Folder();
        var game = new Field();
        var session = PersistenceSession.Attach(game, folder.Options(buffers: 4));
        Until(session, s => s.Point is not null);

        // Empty when attached, growing now, and far more than four buffers hold.
        game.Add(60_000);
        game.Append(1, 10);
        Advance(game);
        var first = session.Stream(16 * 1024);
        await Assert.That(first.Copied).IsGreaterThan(0);

        // Changes in blocks already copied and in blocks still to come, between the calls of one pass.
        game.Change(0, -1);
        game.Change(59_999, -2);
        session.Stream(16 * 1024);
        game.Change(1, -3);
        game.Destroy(2);
        game.Destroy(50_000);
        game.Add(5_000);
        game.Append(1, 11, reserve: 200);
        game.Append(40_000, 12);
        session.Stream(16 * 1024);
        game.Change(0, -4);
        Advance(game);

        Until(session, s => s.Point == game.Clock.Now);
        session.Dispose();

        await Assert.That(Difference(game, Recovered(folder))).IsEqualTo("");
    }

    [Test]
    public async Task Changes_of_every_kind_of_store_between_the_calls_reach_the_point()
    {
        using var folder = new Folder();
        var game = new Depot().Populate();
        var session = PersistenceSession.Attach(game, folder.Options(buffers: 4));
        Until(session, s => s.Point is not null);

        // One block a call, and something else changes before each next one.
        for (var i = 0; i < 40; i++)
        {
            game.Churn(i);
            session.Stream(1);
        }

        game.Advance(100);
        Until(session, s => s.Point == game.Clock.Now && !s.Held, budget: 1);
        session.Dispose();
        var loaded = Saves.Loaded(SavedFile.FindRecovery(folder.Recovery).Single().Path, () => new Depot());

        await Assert.That(loaded.Describe()).IsEqualTo(game.Describe());
        await Assert.That(Dumps.Differences(WorldDump.Of(game.Clock), WorldDump.Of(loaded.Clock))).IsEqualTo("");
    }

    [Test]
    public async Task Before_the_first_point_the_lag_counts_from_the_attach()
    {
        using var folder = new Folder();
        using var gate = new ManualResetEventSlim(false);
        var game = new Field().Add(100);
        Advance(game);
        using var session = PersistenceSession.Attach(game, folder.Options(probe: _ => gate.Wait()));
        Advance(game);
        var status = session.Stream(64 * 1024);
        Advance(game);
        var later = session.Stream(64 * 1024);
        gate.Set();

        await Assert.That(status.Point).IsNull();
        await Assert.That(status.Lag).IsEqualTo(SimulationDuration.FromSeconds(1));
        await Assert.That(later.Lag).IsEqualTo(SimulationDuration.FromSeconds(2));
        await Assert.That(status.Copied).IsGreaterThan(0);
        await Assert.That(later.Copied).IsEqualTo(0);
        await Assert.That(status.Error).IsNull();
    }

    [Test]
    public async Task A_world_that_does_not_change_writes_nothing()
    {
        using var folder = new Folder();
        var writes = 0;
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options(probe: step => writes += step == "write" ? 1 : 0));
        var point = Until(session, s => s.Point is not null).Point;
        var after = writes;

        for (var i = 0; i < 20; i++)
        {
            Advance(game);
            await Assert.That(session.Stream(64 * 1024).Copied).IsEqualTo(0);
        }

        var status = session.Stream(64 * 1024);
        await Assert.That(writes).IsEqualTo(after);
        await Assert.That(status.Point).IsEqualTo(point);
        await Assert.That(status.Lag).IsEqualTo(game.Clock.Now - point!.Value);
        await Assert.That(status.Remaining).IsEqualTo(0);
    }

    [Test]
    public async Task Passes_keep_the_pause_between_them()
    {
        using var folder = new Folder();
        var game = new Field().Add(100);
        using var session = PersistenceSession.Attach(game, folder.Options() with { PassPause = TimeSpan.FromMinutes(5) });
        var point = Until(session, s => s.Point is not null).Point;

        Advance(game);
        game.Change(3, 1);
        var status = session.Stream(64 * 1024);

        await Assert.That(status.Copied).IsEqualTo(0);
        await Assert.That(status.Point).IsEqualTo(point);
        await Assert.That(status.Remaining).IsGreaterThan(0);
    }

    [Test]
    public async Task A_blocked_writer_never_stops_the_simulation()
    {
        using var folder = new Folder();
        using var gate = new ManualResetEventSlim(true);
        var game = new Field().Add(100_000);
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 4, probe: _ => gate.Wait()));
        Until(session, s => s.Point is not null && !s.Held);
        var point = session.Stream(0).Point;

        gate.Reset();
        var copied = 0L;
        for (var i = 0; i < 200; i++)
        {
            game.Change(i * 400, -i);
            await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);
            var status = session.Stream(64 * 1024);
            copied += status.Copied;
            await Assert.That(status.Held).IsFalse();
        }

        var blocked = session.Stream(64 * 1024);
        await Assert.That(copied).IsLessThanOrEqualTo(4 * 64 * 1024);
        await Assert.That(blocked.Lag).IsGreaterThan(SimulationDuration.Zero);
        await Assert.That(blocked.Lag).IsEqualTo(game.Clock.Now - blocked.Point!.Value);
        gate.Set();
        Until(session, s => s.Point == game.Clock.Now);
        await Assert.That(point).IsNotNull();
        await Assert.That(session.Buffers).IsEqualTo(4);
    }

    [Test]
    public async Task A_call_copies_no_more_than_its_budget_or_one_block()
    {
        using var folder = new Folder();
        var game = new Field().Add(200_000);
        using var session = PersistenceSession.Attach(game, folder.Options(buffers: 8));

        await Assert.That(session.Stream(0).Copied).IsEqualTo(0);
        for (var i = 0; i < 20; i++)
        {
            var status = session.Stream(100_000);
            await Assert.That(status.Copied).IsLessThanOrEqualTo(100_000);
            Thread.Sleep(5);
        }

        // A budget below one block still makes progress.
        var one = session.Stream(1);
        await Assert.That(one.Copied).IsLessThanOrEqualTo(16 * 1024 + 4 * 1024);
    }

    [Test]
    public async Task The_closing_copy_follows_the_change_and_not_the_size_of_the_world()
    {
        async Task<long> Closing(int size)
        {
            using var folder = new Folder();
            var game = new Field().Add(size);
            using var session = PersistenceSession.Attach(game, folder.Options(buffers: 8));
            Until(session, s => s.Point is not null && !s.Held);

            // The same activity on both: twelve values in blocks apart.
            for (var i = 0; i < 12; i++)
            {
                game.Change(i * 1_500, -i);
            }

            Advance(game);
            var status = session.Stream(1);
            var copied = status.Copied;
            while (status.Point != game.Clock.Now)
            {
                Thread.Sleep(1);
                status = session.Stream(0);
                copied += status.Copied;
            }

            await Assert.That(status.Held).IsFalse();
            return copied;
        }

        await Assert.That(await Closing(20_000)).IsEqualTo(await Closing(200_000));
    }

    [Test]
    public async Task Repeated_passes_keep_one_version_of_every_block()
    {
        using var folder = new Folder();
        var game = new Field().Add(20_000);
        var session = PersistenceSession.Attach(game, folder.Options());
        Until(session, s => s.Point is not null);

        long Blocks()
        {
            session.Dispose();
            using var connection = Sqlite.Open(SavedFile.FindRecovery(folder.Recovery).Single().Path, Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly);
            var count = (long)Sqlite.Scalar(connection, "SELECT count(*) FROM block")!;
            var distinct = (long)Sqlite.Scalar(connection, "SELECT count(*) FROM (SELECT DISTINCT store, block FROM block)")!;
            return count == distinct ? count : -1;
        }

        var before = Blocks();
        SavedFile.FindRecovery(folder.Recovery).Single().Delete();
        session = PersistenceSession.Attach(game, folder.Options());
        Until(session, s => s.Point is not null);
        for (var i = 0; i < 50; i++)
        {
            game.Change(i * 37, -i - 1);
            Advance(game);
            Until(session, s => s.Point == game.Clock.Now);
        }

        await Assert.That(Blocks()).IsEqualTo(before);
    }

    [Test]
    public async Task One_block_larger_than_all_buffers_grows_the_pool_once()
    {
        using var folder = new Folder();
        var game = new Field().Add(10);
        var session = PersistenceSession.Attach(game, folder.Options(buffers: 4));
        Until(session, s => s.Point is not null);
        await Assert.That(session.Buffers).IsEqualTo(4);

        // 100,000 numbers of one owner are one block of 800 KB; four buffers are 256 KB.
        game.AppendMany(3, 100_000);
        Advance(game);
        Until(session, s => s.Point == game.Clock.Now);
        var grown = session.Buffers;
        await Assert.That(grown).IsGreaterThan(4);

        for (var i = 0; i < 5; i++)
        {
            game.Append(3, i);
            Advance(game);
            Until(session, s => s.Point == game.Clock.Now);
        }

        await Assert.That(session.Buffers).IsEqualTo(grown);
        session.Dispose();
        await Assert.That(Difference(game, Recovered(folder))).IsEqualTo("");
    }
}
