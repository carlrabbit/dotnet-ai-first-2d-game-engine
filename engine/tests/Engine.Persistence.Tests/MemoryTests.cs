using System.Diagnostics;
using System.Globalization;
using System.Text;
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

    // Each workload is warmed, then every one of a fixed number of samples is kept.
    private const int Warming = 100;
    private const int Samples = 200;
    private const int Rounds = 10;

    /// <summary>
    /// Bytes allocated per sample by the whole process, by the measuring thread and, between the starts of two
    /// captures, by the writer thread. Runs in a process of its own, where no other test allocates.
    /// </summary>
    internal static void Measure(string directory)
    {
        var report = new StringBuilder();
        var game = new Churn();
        var round = 0L;
        var writerBytes = new long[(Warming + Samples) * Rounds * 2];
        var captures = 0;
        void Write() => game.Write(++round);
        Sample("detached", Write);

        var options = new PersistenceOptions
        {
            RecoveryDirectory = Path.Combine(directory, "recovery"),
            Build = "child",
            CaptureInterval = TimeSpan.Zero,
            Probe = step =>
            {
                if (step == "write" && captures < writerBytes.Length)
                {
                    writerBytes[captures++] = GC.GetAllocatedBytesForCurrentThread();
                }
            },
        };
        using var session = PersistenceSession.Attach(game, options);
        void Capture()
        {
            game.Write(++round);
            game.Clock.AdvanceBy(Step);
            Commit(game.Clock, session);
        }

        // The first captures establish buffer and encoding capacity.
        for (var i = 0; i < 20 * Rounds; i++)
        {
            Capture();
        }

        Sample("attached", Write);
        Commit(game.Clock, session);
        var started = Stopwatch.GetTimestamp();
        Sample("captured", Capture, writer: true);

        // The control: as long as the captured samples took, with the session idle and nothing done. What it
        // allocates is the runtime's and the test host's.
        // It sleeps once a sample: short sleeps are rounded up.
        var pause = Stopwatch.GetElapsedTime(started) / (Warming + Samples);
        var idled = 0;
        Sample("idle", () =>
        {
            if (idled++ % Rounds == 0)
            {
                Thread.Sleep(pause);
            }
        });
        File.WriteAllText(Path.Combine(directory, "allocations.txt"), report.ToString());

        void Sample(string name, Action operation, bool writer = false)
        {
            var process = new long[Samples];
            var host = new long[Samples];
            var first = 0;
            for (var sample = -Warming; sample < Samples; sample++)
            {
                if (sample == 0)
                {
                    first = captures;
                }

                var all = GC.GetTotalAllocatedBytes(precise: true);
                var own = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < Rounds; i++)
                {
                    operation();
                }

                own = GC.GetAllocatedBytesForCurrentThread() - own;
                all = GC.GetTotalAllocatedBytes(precise: true) - all;
                if (sample >= 0)
                {
                    (process[sample], host[sample]) = (all, own);
                }
            }

            var written = writer ? writerBytes[captures - 1] - writerBytes[first] : 0;
            var count = writer ? captures - 1 - first : 0;
            report.AppendLine(CultureInfo.InvariantCulture, $"{name} samples={Samples} operations={Samples * Rounds} " +
                $"process.total={process.Sum()} process.nonzero={process.Count(v => v != 0)} process.max={process.Max()} " +
                $"host.total={host.Sum()} writer.total={written} writer.captures={count} " +
                $"values={string.Join(',', process.Where(v => v != 0).Order())}");
        }
    }

    [Test]
    public async Task Warmed_writes_and_captures_allocate_nothing()
    {
        using var folder = new Folder();
        ChildProcess.Run("allocations", folder.Root, seconds: 300);

        var report = await File.ReadAllLinesAsync(folder.File("allocations.txt"));
        Console.WriteLine(string.Join('\n', report));
        var results = report.Select(l => l.Split(' ')).ToDictionary(
            f => f[0],
            f => f.Skip(1).Select(p => p.Split('=')).Where(p => p[0] != "values")
                .ToDictionary(p => p[0], p => long.Parse(p[1], CultureInfo.InvariantCulture)));
        foreach (var name in (string[])["detached", "attached", "captured"])
        {
            var result = results[name];

            // The threads that mutate, capture and write allocate nothing at all.
            await Assert.That((name, result["host.total"], result["writer.total"])).IsEqualTo((name, 0L, 0L));

            // Anything else in the process is rare. An allocation that recurred with the work, even once in a
            // hundred operations and on any thread, would appear in far more samples than this.
            await Assert.That(result["process.nonzero"]).IsLessThanOrEqualTo(Samples / 20L);
        }

        await Assert.That(results["captured"]["writer.captures"]).IsGreaterThanOrEqualTo((Samples * Rounds) - 1L);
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
