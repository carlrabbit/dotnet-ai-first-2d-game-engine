using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Persistence;
using Engine.Simulation;
using SQLitePCL;

namespace Engine.Benchmarks;

/// <summary>
/// The persistence pipeline measured as a whole, with the writer thread and native SQLite. Timings are
/// diagnostic: they depend on the machine and on what else it does. Run with
/// <c>dotnet run -c Release --project benchmarks/Engine.Benchmarks -- persistence [--out FILE]</c>.
/// </summary>
internal static class PersistenceMeasurement
{
    private const int Samples = 40;
    private const int Warmup = 10;
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(1);
    private static readonly StringBuilder Report = new();

    private readonly record struct Body(long A, long B, long C, long D);

    private sealed class World : IPersistentGame
    {
        public readonly ComponentStore<Body> Bodies;
        public readonly SequenceStore<long> Lists;
        public EntityId[] Ids = [];

        public World()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            Bodies = world.RegisterComponent<Body>("bodies");
            Lists = world.RegisterSequence<long>("lists");
        }

        public SimulationCoordinator Clock { get; }

        public void Declare(SaveDeclaration save)
        {
            save.Saved(Bodies);
            save.Saved(Lists);
        }

        public void AfterLoad(SimContext context)
        {
        }

        public World Add(int count)
        {
            Ids = new EntityId[count];
            for (var from = 0; from < count; from += 50_000)
            {
                Clock.Setup(context =>
                {
                    var bodies = context.Write(Bodies);
                    for (var i = from; i < Math.Min(count, from + 50_000); i++)
                    {
                        Ids[i] = context.CreateEntity();
                        bodies.Add(Ids[i], new(i, 0, 0, 0));
                    }

                    return 0;
                });
            }

            return this;
        }

        // Removes and adds again in a random order, so that the dense order no longer follows the keys.
        public World Fragment()
        {
            var order = Enumerable.Range(0, Ids.Length).ToArray();
            new Random(1).Shuffle(order);
            for (var from = 0; from < order.Length; from += 50_000)
            {
                var part = order.AsMemory(from, Math.Min(50_000, order.Length - from));
                Clock.Setup(context =>
                {
                    var bodies = context.Write(Bodies);
                    foreach (var i in part.Span)
                    {
                        bodies.Remove(Ids[i]);
                    }

                    foreach (var i in part.Span)
                    {
                        bodies.Add(Ids[i], new(i, 0, 0, 0));
                    }

                    return 0;
                });
            }

            return this;
        }

        public void Change(int count, int stride, long value) => Clock.Setup(context =>
        {
            var bodies = context.Write(Bodies);
            for (var i = 0; i < count; i++)
            {
                bodies.Set(Ids[(int)((long)i * stride % Ids.Length)], new(value, i, 0, 0));
            }

            return 0;
        });
    }

    public static void Run(string? output)
    {
        var folder = Path.Combine(Path.GetTempPath(), "engine-persistence-measure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Line($"# Persistence measurements, {DateTime.UtcNow:yyyy-MM-dd} UTC");
            Line($"{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {Environment.ProcessorCount} logical processors, " +
                $"{(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")} GC. A shared machine: times are diagnostic.");
            Line($"Medians (and the 95th percentile) of {Samples} warmed captures of a component of {System.Runtime.CompilerServices.Unsafe.SizeOf<Body>()} bytes.");
            Matrix(folder);
            Traversal();
            Accumulation(folder);
            Sequence(folder);
            Sustained(folder);
            Blocked(folder);
            Initial(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        if (output is not null)
        {
            File.WriteAllText(output, Report.ToString());
        }
    }

    private static void Line(string text)
    {
        Console.WriteLine(text);
        Report.AppendLine(text);
    }

    private static PersistenceOptions Options(string folder, Action<string>? probe = null) => new()
    {
        RecoveryDirectory = Path.Combine(folder, "recovery"),
        Build = "measure",
        CaptureInterval = TimeSpan.Zero,
        Probe = probe,
    };

    private static void Commit(PersistenceSession session, SimulationCoordinator clock)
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

    private static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);

    private static double High(List<double> values) => values.Order().ElementAt(values.Count * 95 / 100);

    // One capture after another: what the host pays, until the commit, and what the process allocates and writes.
    private static void Measure(string name, World game, PersistenceSession session, Action<int> change)
    {
        for (var i = 0; i < Warmup; i++)
        {
            change(i);
            game.Clock.AdvanceBy(Step);
            Commit(session, game.Clock);
        }

        var capture = new List<double>(Samples);
        var commit = new List<double>(Samples);
        var records = 0;
        long bytes = 0, allocated = 0, written = 0;
        var collections = GC.CollectionCount(0);
        for (var i = 0; i < Samples; i++)
        {
            change(Warmup + i);
            game.Clock.AdvanceBy(Step);
            var writtenBefore = Written();
            var before = GC.GetTotalAllocatedBytes(precise: true);
            var started = Stopwatch.GetTimestamp();
            var status = session.Pump();
            (records, bytes) = (status.CapturedRecords, status.CapturedBytes);
            capture.Add(status.CaptureTime.TotalMilliseconds);
            Commit(session, game.Clock);
            commit.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            allocated += GC.GetTotalAllocatedBytes(precise: true) - before;
            written += Written() - writtenBefore;
        }

        Line(string.Create(CultureInfo.InvariantCulture,
            $"| {name} | {records} | {bytes} | {Median(capture):F3} ({High(capture):F3}) | {Median(commit):F2} ({High(commit):F2}) | " +
            $"{allocated / Samples} | {GC.CollectionCount(0) - collections} | {written / Samples} | {session.Status.BufferBytes} |"));
    }

    private static void Matrix(string folder)
    {
        Line("");
        Line("## Dirty set against world size");
        Line("| case | records | captured bytes | capture ms | pump to committed ms | allocated bytes per capture (includes the measuring) | gen0 collections | bytes written to files per capture | capture buffers |");
        Line("|---|---|---|---|---|---|---|---|---|");
        foreach (var size in (int[])[10_000, 100_000])
        {
            foreach (var fragmented in (bool[])[false, true])
            {
                var game = new World().Add(size);
                if (fragmented)
                {
                    game.Fragment();
                }

                using var session = PersistenceSession.Attach(game, Options(folder));
                Commit(session, game.Clock);
                var layout = $"{size / 1000}k{(fragmented ? " fragmented" : "")}";
                Measure($"{layout}, 200 scattered", game, session, i => game.Change(200, size / 200 + 1, i));
                Measure($"{layout}, 200 adjacent", game, session, i => game.Change(200, 1, i));
                Measure($"{layout}, half", game, session, i => game.Change(size / 2, 2, i));
                Measure($"{layout}, all", game, session, i => game.Change(size, 1, i));
                session.End();
            }
        }
    }

    // The engine copies in key order. The alternative walks the dense slots and asks for each whether its key is
    // dirty; it cannot see removals and visits every slot.
    private static void Traversal()
    {
        Line("");
        Line("## Traversal of one store: by key (delivered) against by dense slot (comparison only)");
        Line("| case | dirty | by key ms | by slot ms |");
        Line("|---|---|---|---|");
        foreach (var size in (int[])[100_000, 1_000_000])
        {
            foreach (var fragmented in (bool[])[false, true])
            {
                var game = new World().Add(size);
                if (fragmented)
                {
                    game.Fragment();
                }

                var store = game.Bodies;
                var slots = new int[size];

                // A copy of the values in slot order stands in for the store's own array, which nothing outside sees.
                var values = new Body[size];
                for (var key = 0; key < store.KeyCapacity; key++)
                {
                    if (store.SlotOf(key) is var slot and >= 0)
                    {
                        slots[slot] = key;
                        values[slot] = new(key, 0, 0, 0);
                    }
                }

                var pool = new SegmentPool(64 * 1024);
                var buffer = new SegmentBuffer(pool);
                foreach (var (name, dirty) in (ReadOnlySpan<(string, int)>)[("200 scattered", 200), ("1 %", size / 100), ("half", size / 2), ("all", size)])
                {
                    store.Track();
                    var flags = store.Dirty!;
                    Array.Clear(flags);
                    var stride = size / dirty;
                    for (var i = 0; i < dirty; i++)
                    {
                        flags[game.Ids[i * stride].Index] = 1;
                    }

                    var byKey = new List<double>();
                    var bySlot = new List<double>();
                    for (var round = 0; round < Warmup + Samples; round++)
                    {
                        buffer.Clear();
                        var started = Stopwatch.GetTimestamp();
                        store.CaptureDirty(buffer);
                        var first = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

                        buffer.Clear();
                        started = Stopwatch.GetTimestamp();
                        for (var slot = 0; slot < slots.Length; slot++)
                        {
                            var key = slots[slot];
                            if (flags[key] != 0)
                            {
                                buffer.Record(key, 4 + 32);
                                buffer.Value(1u);
                                buffer.Value(in values[slot]);
                            }
                        }

                        var second = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                        if (round >= Warmup)
                        {
                            byKey.Add(first);
                            bySlot.Add(second);
                        }
                    }

                    Line(string.Create(CultureInfo.InvariantCulture,
                        $"| {size / 1000}k{(fragmented ? " fragmented" : "")}, {name} | {dirty} | {Median(byKey):F3} ({High(byKey):F3}) | {Median(bySlot):F3} ({High(bySlot):F3}) |"));
                    store.Untrack();
                }
            }
        }
    }

    private static void Accumulation(string folder)
    {
        Line("");
        Line("## Repeated writes of the same 200 keys between two captures");
        Line("| writes of each key | records | captured bytes | capture ms |");
        Line("|---|---|---|---|");
        var game = new World().Add(100_000);
        using var session = PersistenceSession.Attach(game, Options(folder));
        Commit(session, game.Clock);
        foreach (var writes in (int[])[1, 10, 100])
        {
            var capture = new List<double>();
            var status = session.Status;
            for (var i = 0; i < Warmup + Samples; i++)
            {
                for (var write = 0; write < writes; write++)
                {
                    game.Change(200, 501, (i * 1_000) + write);
                }

                game.Clock.AdvanceBy(Step);
                status = session.Pump();
                if (i >= Warmup)
                {
                    capture.Add(status.CaptureTime.TotalMilliseconds);
                }

                Commit(session, game.Clock);
            }

            Line(string.Create(CultureInfo.InvariantCulture,
                $"| {writes} | {status.CapturedRecords} | {status.CapturedBytes} | {Median(capture):F3} |"));
        }

        session.End();
    }

    private static void Sequence(string folder)
    {
        Line("");
        Line("## One long sequence: one record, whole, and the buffers afterwards");
        var game = new World().Add(1_000);
        using var session = PersistenceSession.Attach(game, Options(folder) with { IdleRelease = TimeSpan.FromMilliseconds(200) });
        Commit(session, game.Clock);
        var before = session.Status.BufferBytes;
        game.Clock.Setup(context =>
        {
            var lists = context.Write(game.Lists);
            lists.Attach(game.Ids[0], 1_000_000);
            for (var i = 0; i < 1_000_000; i++)
            {
                lists.Append(game.Ids[0], i);
            }

            return 0;
        });
        var status = session.Pump();
        var (bytes, time) = (status.CapturedBytes, status.CaptureTime);
        Commit(session, game.Clock);
        var held = session.Status.BufferBytes;
        var native = raw.sqlite3_memory_used();
        for (var i = 0; i < 10; i++)
        {
            game.Change(10, 1, i);
            game.Clock.AdvanceBy(Step);
            Commit(session, game.Clock);
        }

        var after8 = session.Status.BufferBytes;
        Thread.Sleep(300);
        session.Pump();
        Line(string.Create(CultureInfo.InvariantCulture,
            $"1,000,000 longs: {bytes} bytes captured in {time.TotalMilliseconds:F2} ms. Capture buffers: {before} before, {held} after it, " +
            $"{after8} after 10 small captures, {session.Status.BufferBytes} after being idle. Native SQLite memory after it: {native} bytes."));
        session.End();
    }

    private static void Sustained(string folder)
    {
        Line("");
        Line("## Writer throughput: 300 captures of 10,000 changed records one after another, 100k world");
        var game = new World().Add(100_000);
        using var session = PersistenceSession.Attach(game, Options(folder));
        Commit(session, game.Clock);
        long writtenBefore = Written(), native = 0, wal = 0;
        var started = Stopwatch.GetTimestamp();
        var host = 0.0;
        for (var i = 0; i < 300; i++)
        {
            game.Change(10_000, 10, i);
            game.Clock.AdvanceBy(Step);
            host += session.Pump().CaptureTime.TotalMilliseconds;
            Commit(session, game.Clock);
            native = Math.Max(native, raw.sqlite3_memory_used());
            wal = Math.Max(wal, new DirectoryInfo(Path.Combine(folder, "recovery")).GetFiles("*-wal").Sum(f => f.Length));
        }

        var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        Line(string.Create(CultureInfo.InvariantCulture,
            $"{300 / seconds:F0} captures per second, {3_000_000 / seconds:F0} records per second; {host / 300:F3} ms of each on the host. " +
            $"{(Written() - writtenBefore) / 300} bytes written to files per capture. Largest log file {wal} bytes (its length, not bytes written); " +
            $"largest native SQLite memory {native} bytes; capture buffers {session.Status.BufferBytes} bytes."));
        session.End();
    }

    private static void Blocked(string folder)
    {
        Line("");
        Line("## A writer that is stalled for 200 steps, 100k world");
        using var release = new ManualResetEventSlim(true);
        var game = new World().Add(100_000);
        using var session = PersistenceSession.Attach(game, Options(folder, step =>
        {
            if (step == "write")
            {
                release.Wait();
            }
        }));
        Commit(session, game.Clock);
        release.Reset();
        game.Change(10_000, 10, 1);
        game.Clock.AdvanceBy(Step);
        session.Pump();
        var memory = GC.GetTotalMemory(forceFullCollection: true);
        var frames = new List<double>();
        for (var i = 0; i < 200; i++)
        {
            var started = Stopwatch.GetTimestamp();
            game.Change(1_000, 100, i);
            game.Clock.AdvanceBy(Step);
            session.Pump();
            frames.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        var status = session.Status;
        var grown = GC.GetTotalMemory(forceFullCollection: true) - memory;
        release.Set();
        var caught = Stopwatch.GetTimestamp();
        Commit(session, game.Clock);
        Line(string.Create(CultureInfo.InvariantCulture,
            $"200 steps of 1,000 writes: median step with pump {Median(frames):F3} ms, lag {status.Lag.Microseconds / 1000} ms of 200, paused {status.Paused}, " +
            $"managed memory grew {grown} bytes, capture buffers {status.BufferBytes} bytes. After release: caught up in " +
            $"{Stopwatch.GetElapsedTime(caught).TotalMilliseconds:F1} ms with {session.Status.CapturedRecords} records."));
        session.End();
    }

    private static void Initial(string folder)
    {
        Line("");
        Line("## First point, explicit save and load (allocation is permitted here)");
        Line("| world | first capture ms | first commit ms | file bytes | save of it ms | load ms | retained after load | largest managed heap while loading | retained when built directly |");
        Line("|---|---|---|---|---|---|---|---|---|");
        foreach (var size in (int[])[10_000, 100_000, 1_000_000])
        {
            var empty = GC.GetTotalMemory(forceFullCollection: true);
            var game = new World().Add(size);
            game.Ids = [];
            var direct = GC.GetTotalMemory(forceFullCollection: true) - empty;
            var path = Path.Combine(folder, $"{size}.save");
            double capture, commit, save;
            using (var session = PersistenceSession.Attach(game, Options(folder)))
            {
                var started = Stopwatch.GetTimestamp();
                capture = session.Pump().CaptureTime.TotalMilliseconds;
                Commit(session, game.Clock);
                commit = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                started = Stopwatch.GetTimestamp();
                var ticket = session.Save(path);
                if (!session.Finish(ticket, TimeSpan.FromMinutes(2)) || ticket.State != SaveState.Saved)
                {
                    throw new InvalidOperationException($"{ticket.State} {ticket.Error}");
                }

                save = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                session.End();
            }

            game = null;
            var before = GC.GetTotalMemory(forceFullCollection: true);
            long peak = before;
            using var done = new ManualResetEventSlim();
            var sampler = new Thread(() =>
            {
                while (!done.Wait(1))
                {
                    peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: false));
                }
            });
            sampler.Start();
            var loading = Stopwatch.GetTimestamp();
            var result = SavedGame.Load(path, () => new World());
            var load = Stopwatch.GetElapsedTime(loading).TotalMilliseconds;
            done.Set();
            sampler.Join();
            var retained = GC.GetTotalMemory(forceFullCollection: true) - before;
            if (result.Game is null)
            {
                throw new InvalidOperationException(string.Join('\n', result.Issues));
            }

            Line(string.Create(CultureInfo.InvariantCulture,
                $"| {size} | {capture:F1} | {commit:F0} | {new FileInfo(path).Length} | {save:F0} | {load:F0} | {retained} | {peak - before} | {direct} |"));
            GC.KeepAlive(result.Game);
        }
    }

    private static long Written() => GetProcessIoCounters(Process.GetCurrentProcess().Handle, out var counters) ? (long)counters.WriteBytes : 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong Reads;
        public ulong Writes;
        public ulong Others;
        public ulong ReadBytes;
        public ulong WriteBytes;
        public ulong OtherBytes;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessIoCounters(nint process, out IoCounters counters);
}
