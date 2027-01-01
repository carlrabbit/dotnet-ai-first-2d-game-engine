using System.Diagnostics;
using System.Globalization;
using System.Text;
using Engine.Simulation;

namespace M073.DirtyCapture;

// The staged matrix, measured by phase: one step of mutation, then one capture. The tracking variants are
// interleaved round by round, so that drift of the shared machine reaches all of them alike. One JSON line per
// case keeps every sample.
internal static class Study
{
    private static readonly Tracking[] Variants = [Tracking.None, Tracking.List, Tracking.Flags];
    private static StreamWriter _out = null!;

    public static int Run(string path, string[] only)
    {
        _out = new StreamWriter(path, append: only.Length != 0) { NewLine = "\n" };
        using (_out)
        {
            Prime();
            var stages = new (string Name, Action Body)[]
            {
                ("scale", Scale), ("payload", Payload), ("pattern", Pattern_), ("repeat", Repeat), ("dense", Dense),
                ("sequence", Sequence), ("accumulate", Accumulate), ("churn", Churn), ("parallel", Parallel_),
                ("cold", Cold), ("idle", Idle), ("retention", Retention), ("fragmented", Fragmented),
            };
            foreach (var (name, body) in stages)
            {
                if (only.Length == 0 || only.Contains(name))
                {
                    var watch = Stopwatch.StartNew();
                    body();
                    Console.WriteLine($"{name}: {watch.Elapsed.TotalSeconds:F0} s");
                }
            }
        }

        return 0;
    }

    /// <summary>Lets tiered compilation settle before anything is timed.</summary>
    private static void Prime()
    {
        for (var pass = 0; pass < 2; pass++)
        {
            foreach (var payload in new[] { 8, 32, 128 })
            {
                foreach (var fixture in new[] { EntityFixture.Component(payload, 10_000), EntityFixture.Dense(payload, 10_000) })
                {
                    var selection = Selection.Of(10_000, 0.1, Pattern.Contiguous);
                    for (var i = 0; i < 60; i++)
                    {
                        foreach (var tracking in Variants)
                        {
                            fixture.Use(tracking);
                            foreach (var write in new[] { Write.Immediate, Write.Atomic, Write.Bulk })
                            {
                                fixture.Mutate(write, selection);
                            }

                            if (tracking != Tracking.None)
                            {
                                fixture.Capture();
                            }
                        }
                    }
                }
            }

            Thread.Sleep(500);
        }
    }

    // Stage 1: population and dirty proportion, 32 byte records, three write paths, random keys.
    private static void Scale()
    {
        foreach (var n in new[] { 10_000, 100_000, 1_000_000 })
        {
            var fixture = Fresh(() => EntityFixture.Component(32, n));
            foreach (var p in new[] { 0.001, 0.01, 0.1, 1.0 })
            {
                var selection = Selection.Of(n, p, Pattern.Scattered);
                foreach (var write in new[] { Write.Immediate, Write.Atomic, Write.Bulk })
                {
                    Measure("scale", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, 32, selection.Distinct, p, "Scattered");
                }
            }
        }
    }

    // Stage 2: record size.
    private static void Payload()
    {
        foreach (var payload in new[] { 8, 128 })
        {
            foreach (var n in new[] { 100_000, 1_000_000 })
            {
                var fixture = Fresh(() => EntityFixture.Component(payload, n));
                foreach (var p in new[] { 0.01, 0.1, 1.0 })
                {
                    var selection = Selection.Of(n, p, Pattern.Scattered);
                    foreach (var write in new[] { Write.Immediate, Write.Atomic, Write.Bulk })
                    {
                        Measure("payload", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, payload, selection.Distinct, p, "Scattered");
                    }
                }
            }
        }
    }

    // Stage 3: locality.
    private static void Pattern_()
    {
        foreach (var payload in new[] { 32, 128 })
        {
            foreach (var n in new[] { 100_000, 1_000_000 })
            {
                var fixture = Fresh(() => EntityFixture.Component(payload, n));
                foreach (var p in new[] { 0.01, 0.1 })
                {
                    foreach (var pattern in new[] { Pattern.Contiguous, Pattern.Scattered, Pattern.Shuffled })
                    {
                        var selection = Selection.Of(n, p, pattern);
                        var writes = pattern switch
                        {
                            Pattern.Contiguous => new[] { Write.Immediate, Write.Bulk, Write.BulkRange },
                            Pattern.Shuffled => [Write.Immediate, Write.Atomic],
                            _ => [Write.Immediate],
                        };
                        foreach (var write in writes)
                        {
                            Measure("pattern", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, payload, selection.Distinct, p, pattern.ToString());
                        }
                    }
                }
            }
        }
    }

    // Stage 4: the same keys written several times before the capture.
    private static void Repeat()
    {
        const int n = 100_000;
        var fixture = Fresh(() => EntityFixture.Component(32, n));
        foreach (var p in new[] { 0.01, 0.1, 1.0 })
        {
            foreach (var repeats in new[] { 1, 4, 16 })
            {
                var selection = Selection.Of(n, p, Pattern.Shuffled);
                selection.Repeats = repeats;
                foreach (var write in new[] { Write.Immediate, Write.Atomic })
                {
                    Measure("repeat", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, 32, selection.Distinct, p, "Shuffled", repeats);
                }
            }
        }
    }

    private static void Dense()
    {
        foreach (var payload in new[] { 8, 32 })
        {
            foreach (var n in new[] { 100_000, 1_000_000 })
            {
                var fixture = Fresh(() => EntityFixture.Dense(payload, n));
                foreach (var p in new[] { 0.001, 0.01, 0.1, 1.0 })
                {
                    var selection = Selection.Of(n, p, Pattern.Scattered);
                    foreach (var write in new[] { Write.Immediate, Write.Bulk })
                    {
                        Measure("dense", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, payload, selection.Distinct, p, "Scattered");
                    }
                }
            }
        }
    }

    // Stage 6: variable length sequences of 8 byte elements.
    private static void Sequence()
    {
        foreach (var (owners, length) in new[] { (10_000, 8), (10_000, 64), (10_000, 512), (100_000, 8), (100_000, 64) })
        {
            var fixture = Fresh(() => new SequenceFixture(owners, length));
            foreach (var p in new[] { 0.01, 0.1, 1.0 })
            {
                var selection = Selection.Of(owners, p, Pattern.Scattered);
                foreach (var write in new[] { SequenceWrite.ReplaceOne, SequenceWrite.TruncateAppend })
                {
                    Measure("sequence", fixture, write.ToString(), () => fixture.Mutate(write, selection), owners, length * 8, selection.Distinct, p, "Scattered");
                }
            }
        }
    }

    // Stage 5: several periodic steps of the coordinator, each changing other random keys, then one capture.
    private static void Accumulate()
    {
        foreach (var (n, payload) in new[] { (100_000, 32), (1_000_000, 32), (1_000_000, 128) })
        {
            var fixture = Periodic(payload, n);
            foreach (var rate in new[] { 0.001, 0.01 })
            {
                // Enough different sets that an interval of 100 steps does not repeat one.
                var moving = Enumerable.Range(0, 100).Select(i => Selection.Of(n, rate, Pattern.Scattered, 100 + i)).ToArray();
                foreach (var write in new[] { Write.Immediate, Write.Atomic, Write.Bulk })
                {
                    foreach (var interval in new[] { 1, 10, 100 })
                    {
                        Accumulated(fixture, n, payload, rate, write, interval, moving, "other keys");
                    }
                }

                // The same keys every step: everything after the first write coalesces.
                Accumulated(fixture, n, payload, rate, Write.Immediate, 100, [moving[0]], "same keys");
            }
        }
    }

    private static EntityFixture Periodic(int payload, int n) => Fresh<EntityFixture>(() => payload switch
    {
        32 => new ComponentFixture<P32>(n, periodic: true),
        _ => new ComponentFixture<P128>(n, periodic: true),
    });

    private static void Accumulated(EntityFixture fixture, int n, int payload, double rate, Write write, int interval, Selection[] moving, string keys)
    {
        var step = fixture switch
        {
            ComponentFixture<P32> f => Bind(f, write),
            ComponentFixture<P128> f => Bind(f, write),
            _ => throw new InvalidOperationException(),
        };
        var cycles = interval >= 100 ? 5 : 15;
        var steps = Variants.ToDictionary(v => v, _ => new List<double>());
        var captures = Variants.ToDictionary(v => v, _ => new List<double>());
        var records = 0;
        var bytes = 0;
        for (var cycle = -2; cycle < cycles; cycle++)
        {
            foreach (var tracking in Rotated(cycle + 2))
            {
                fixture.Use(tracking);
                for (var i = 0; i < interval; i++)
                {
                    var selection = moving[i % moving.Length];
                    var from = Stopwatch.GetTimestamp();
                    step(selection);
                    var elapsed = Ns(from);
                    if (cycle >= 0)
                    {
                        steps[tracking].Add(elapsed);
                    }
                }

                if (tracking != Tracking.None)
                {
                    var from = Stopwatch.GetTimestamp();
                    fixture.Capture();
                    var elapsed = Ns(from);
                    if (cycle >= 0)
                    {
                        captures[tracking].Add(elapsed);
                        (records, bytes) = (fixture.Buffer.Records, fixture.Buffer.Length);
                    }
                }
            }
        }

        var line = new StringBuilder($"{{\"stage\":\"accumulate\",\"n\":{n},\"payload\":{payload},\"rate\":{F(rate)},\"write\":\"{write}\",\"interval\":{interval},\"keys\":\"{keys}\",\"records\":{records},\"bytes\":{bytes}");
        foreach (var v in Variants)
        {
            line.Append(CultureInfo.InvariantCulture, $",\"{v}\":{{\"step\":{Summary(steps[v])},\"capture\":{Summary(captures[v])}}}");
        }

        Emit(line.Append('}').ToString());
    }

    private static Action<Selection> Bind<T>(ComponentFixture<T> fixture, Write write)
        where T : unmanaged, IPayload<T> => selection =>
    {
        fixture.StepWrite = write;
        fixture.StepSelection = selection;
        fixture.Step();
    };

    // Destruction and creation: tombstones, and reused indices that coalesce with them.
    private static void Churn()
    {
        foreach (var n in new[] { 10_000, 100_000 })
        {
            foreach (var p in new[] { 0.01, 0.1 })
            {
                var fixture = Fresh(() => (ComponentFixture<P32>)EntityFixture.Component(32, n));
                var store = fixture.Store;
                var places = Selection.Of(n, p, Pattern.Scattered).Keys;
                var destroy = Operation.Action<int>("destroy", AccessSet.Exclusive, (c, _) => c.Atomic(0, (inner, _) =>
                {
                    foreach (var at in places)
                    {
                        inner.DestroyEntity(fixture.Ids[at]);
                    }

                    return Decision.Commit;
                }));
                var create = Operation.Action<int>("create", AccessSet.Exclusive, (c, _) => c.Atomic(0, (inner, _) =>
                {
                    var writer = inner.Write(store);
                    foreach (var at in places)
                    {
                        fixture.Ids[at] = inner.CreateEntity();
                        writer.Add(fixture.Ids[at], default);
                    }

                    return Decision.Commit;
                }));

                // Measured as two steps that only make sense together, so each restores for the other.
                Measure("churn", fixture, "destroy", () => fixture.Clock.Execute(destroy, 0), n, 32, places.Length, p, "Scattered", restore: () => fixture.Clock.Execute(create, 0));
                fixture.Clock.Execute(destroy, 0);
                Measure("churn", fixture, "create", () => fixture.Clock.Execute(create, 0), n, 32, places.Length, p, "Scattered", restore: () => fixture.Clock.Execute(destroy, 0));
            }
        }
    }

    // Partitions of one store written at the same time: the list variant shares a counter.
    private static void Parallel_()
    {
        const int n = 1_000_000;
        const int parts = 4;
        var fixture = Fresh(() => (ComponentFixture<P32>)EntityFixture.Component(32, n));
        var store = fixture.Store;
        foreach (var p in new[] { 0.01, 0.1, 1.0 })
        {
            var mask = Selection.Of(n, p, Pattern.Scattered);
            var batch = new ExecutionBatch();
            for (var i = 0; i < parts; i++)
            {
                var range = new KeyRange(n / parts * i, i == parts - 1 ? n : n / parts * (i + 1));
                batch.Add(
                    Operation.Action<byte[]>($"part{i}", AccessSet.Of(Access.Write(store, range)), (c, m) =>
                        c.Write(store).Update(m, static (EntityId id, ref P32 value, byte[] selected) =>
                        {
                            if (selected[id.Index] != 0)
                            {
                                value.A++;
                            }
                        })),
                    mask.Mask);
            }

            foreach (var mode in new[] { ExecutionMode.Serial, ExecutionMode.Parallel })
            {
                Measure("parallel", fixture, mode.ToString(), () => fixture.Clock.Run(batch, mode: mode).ThrowIfFailed(), n, 32, mask.Distinct, p, "Scattered", processWide: true);
            }
        }
    }

    // The capture after the caches were taken by other work, as it would be at the end of a frame.
    private static void Cold()
    {
        foreach (var payload in new[] { 32, 128 })
        {
            foreach (var n in new[] { 100_000, 1_000_000 })
            {
                var fixture = Fresh(() => EntityFixture.Component(payload, n));
                foreach (var p in new[] { 0.01, 0.1, 1.0 })
                {
                    var selection = Selection.Of(n, p, Pattern.Scattered);
                    Measure("cold", fixture, "Immediate", () => fixture.Mutate(Write.Immediate, selection), n, payload, selection.Distinct, p, "Scattered", evict: true);
                }
            }
        }
    }

    // Slots no longer follow keys, as after a long life of removals: both capture orders then jump in memory.
    private static void Fragmented()
    {
        foreach (var payload in new[] { 32, 128 })
        {
            foreach (var n in new[] { 10_000, 100_000, 1_000_000 })
            {
                var fixture = Fresh(() => EntityFixture.Component(payload, n));
                if (fixture is ComponentFixture<P32> small)
                {
                    small.Fragment();
                }
                else
                {
                    ((ComponentFixture<P128>)fixture).Fragment();
                }

                foreach (var p in new[] { 0.01, 0.1, 1.0 })
                {
                    var selection = Selection.Of(n, p, Pattern.Scattered);
                    foreach (var write in new[] { Write.Immediate, Write.Bulk })
                    {
                        Measure("fragmented", fixture, write.ToString(), () => fixture.Mutate(write, selection), n, payload, selection.Distinct, p, "Scattered");
                    }
                }
            }
        }
    }

    // Discovery when nothing or almost nothing changed. The coordinator boundary alone is the baseline.
    private static void Idle()
    {
        const int calls = 200;
        foreach (var n in new[] { 10_000, 100_000, 1_000_000 })
        {
            var fixture = Fresh(() => EntityFixture.Component(32, n));
            Action nothing = static () => { };
            foreach (var dirty in new[] { 0, 1, 100 })
            {
                var keys = Selection.Of(n, (double)Math.Max(1, dirty) / n, Pattern.Scattered).Keys;
                var samples = new Dictionary<string, List<double>> { ["Boundary"] = [], ["List"] = [], ["Flags"] = [] };
                for (var round = -3; round < 21; round++)
                {
                    foreach (var name in samples.Keys)
                    {
                        if (name != "Boundary")
                        {
                            fixture.Use(Enum.Parse<Tracking>(name));
                        }

                        var from = Stopwatch.GetTimestamp();
                        for (var i = 0; i < calls; i++)
                        {
                            if (name == "Boundary")
                            {
                                fixture.Clock.Persist(nothing);
                                continue;
                            }

                            if (dirty != 0)
                            {
                                fixture.Remark(keys);
                            }

                            fixture.Capture();
                        }

                        if (round >= 0)
                        {
                            samples[name].Add(Ns(from) / calls);
                        }
                    }
                }

                var body = string.Join(',', samples.Select(s => $"\"{s.Key}\":{Summary(s.Value)}"));
                Emit($"{{\"stage\":\"idle\",\"n\":{n},\"capacity\":{fixture.Tracked.KeyCapacity},\"dirty\":{dirty},{body}}}");
            }
        }
    }

    // What stays resident, and what the first capture into empty buffers costs.
    private static void Retention()
    {
        foreach (var payload in new[] { 8, 32, 128 })
        {
            foreach (var n in new[] { 10_000, 100_000, 1_000_000 })
            {
                var before = Settled();
                var fixture = Fresh(() => EntityFixture.Component(payload, n));
                var state = Settled() - before;
                var all = Selection.Of(n, 1, Pattern.Contiguous);
                foreach (var tracking in new[] { Tracking.List, Tracking.Flags })
                {
                    var empty = Settled();
                    var attach = GC.GetAllocatedBytesForCurrentThread();
                    var keys = new DirtyKeys(tracking, fixture.Tracked.KeyCapacity);
                    attach = GC.GetAllocatedBytesForCurrentThread() - attach;
                    var tracker = Settled() - empty;
                    GC.KeepAlive(keys);

                    fixture.Use(tracking);
                    var cold = new List<double>();
                    var warm = new List<double>();
                    long coldBytes = 0, warmBytes = 0;
                    for (var round = 0; round < 7; round++)
                    {
                        fixture.Buffer.Release();
                        GC.Collect();
                        fixture.Remark(all.Keys);
                        var allocated = GC.GetAllocatedBytesForCurrentThread();
                        var from = Stopwatch.GetTimestamp();
                        fixture.Capture();
                        cold.Add(Ns(from));
                        coldBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;

                        fixture.Remark(all.Keys);
                        allocated = GC.GetAllocatedBytesForCurrentThread();
                        from = Stopwatch.GetTimestamp();
                        fixture.Capture();
                        warm.Add(Ns(from));
                        warmBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                    }

                    Emit($"{{\"stage\":\"retention\",\"n\":{n},\"payload\":{payload},\"tracking\":\"{tracking}\",\"capacity\":{fixture.Tracked.KeyCapacity},\"stateBytes\":{state},\"trackerBytes\":{tracker},\"trackerAllocated\":{attach},\"bufferLength\":{fixture.Buffer.Length},\"bufferCapacity\":{fixture.Buffer.Capacity},\"firstCapture\":{Summary(cold)},\"firstAllocated\":{coldBytes},\"warmedCapture\":{Summary(warm)},\"warmedAllocated\":{warmBytes}}}");
                }
            }
        }
    }

    private static long Settled()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return GC.GetTotalMemory(forceFullCollection: true);
    }

    private static T Fresh<T>(Func<T> create)
    {
        GC.Collect();
        var fixture = create();
        GC.Collect();
        return fixture;
    }

    private static void Measure(
        string stage, Fixture fixture, string write, Action mutate, int n, int payload, int dirty, double proportion, string pattern,
        int repeats = 1, Action? restore = null, bool evict = false, bool processWide = false)
    {
        var rounds = n >= 1_000_000 ? 11 : 25;
        const int warm = 4;
        var mutation = Variants.ToDictionary(v => v, _ => new List<double>());
        var capture = Variants.ToDictionary(v => v, _ => new List<double>());
        var mutationAlloc = Variants.ToDictionary(v => v, _ => new List<double>());
        var captureAlloc = Variants.ToDictionary(v => v, _ => new List<double>());
        int records = 0, bytes = 0, tombstones = 0;
        long payloadBytes = 0;

        // Anything left over from the previous case would be captured with this one.
        foreach (var tracking in new[] { Tracking.List, Tracking.Flags })
        {
            fixture.Use(tracking);
            fixture.Keys!.Clear();
        }

        long Allocated() => processWide ? GC.GetTotalAllocatedBytes(precise: true) : GC.GetAllocatedBytesForCurrentThread();

        for (var round = -warm; round < rounds; round++)
        {
            foreach (var tracking in Rotated(round + warm))
            {
                fixture.Use(tracking);
                var a0 = Allocated();
                var t0 = Stopwatch.GetTimestamp();
                mutate();
                var m = Ns(t0);
                var a1 = Allocated();
                if (evict)
                {
                    Memory.Evict();
                }

                double c = 0;
                long a2 = 0, a3 = 0;
                if (tracking != Tracking.None)
                {
                    a2 = Allocated();
                    var t1 = Stopwatch.GetTimestamp();
                    fixture.Capture();
                    c = Ns(t1);
                    a3 = Allocated();
                    (records, bytes, tombstones, payloadBytes) = (fixture.Buffer.Records, fixture.Buffer.Length, fixture.Buffer.Tombstones, fixture.Buffer.Payload);
                    if (records != dirty)
                    {
                        throw new InvalidOperationException($"{stage} {write} {tracking}: captured {records}, expected {dirty}.");
                    }
                }

                if (restore is not null)
                {
                    restore();
                    fixture.Keys?.Clear();
                }

                if (round >= 0)
                {
                    mutation[tracking].Add(m);
                    mutationAlloc[tracking].Add(a1 - a0);
                    if (tracking != Tracking.None)
                    {
                        capture[tracking].Add(c);
                        captureAlloc[tracking].Add(a3 - a2);
                    }
                }
            }
        }

        var line = new StringBuilder($"{{\"stage\":\"{stage}\",\"write\":\"{write}\",\"n\":{n},\"payload\":{payload},\"proportion\":{F(proportion)},\"dirty\":{dirty},\"pattern\":\"{pattern}\",\"repeats\":{repeats},\"records\":{records},\"bytes\":{bytes},\"payloadBytes\":{payloadBytes},\"metadataBytes\":{bytes - payloadBytes},\"tombstones\":{tombstones}");
        foreach (var v in Variants)
        {
            line.Append(CultureInfo.InvariantCulture, $",\"{v}\":{{\"mutate\":{Summary(mutation[v])},\"mutateAlloc\":{Summary(mutationAlloc[v])},\"capture\":{Summary(capture[v])},\"captureAlloc\":{Summary(captureAlloc[v])}}}");
        }

        Emit(line.Append('}').ToString());
    }

    private static Tracking[] Rotated(int round) => [Variants[round % 3], Variants[(round + 1) % 3], Variants[(round + 2) % 3]];

    private static double Ns(long from) => Stopwatch.GetElapsedTime(from).TotalNanoseconds;

    private static string F(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Summary(List<double> samples)
    {
        if (samples.Count == 0)
        {
            return "null";
        }

        var sorted = samples.Order().ToArray();
        double At(double q) => sorted[(int)Math.Round(q * (sorted.Length - 1))];
        return $"{{\"median\":{F(At(0.5))},\"p25\":{F(At(0.25))},\"p75\":{F(At(0.75))},\"min\":{F(sorted[0])},\"max\":{F(sorted[^1])},\"samples\":[{string.Join(',', samples.Select(F))}]}}";
    }

    private static void Emit(string line)
    {
        _out.WriteLine(line);
        _out.Flush();
    }
}
