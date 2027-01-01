using System.Runtime.InteropServices;
using Engine.Simulation;

namespace M073.DirtyCapture;

// Functional checks of the prototype: a shadow copy that is only ever updated from captures must equal the
// authoritative store after every cycle.
internal static class Verify
{
    private static int _checks;

    public static int Run()
    {
        foreach (var tracking in new[] { Tracking.List, Tracking.Flags })
        {
            Components(tracking);
            Dense(tracking);
            Sequences(tracking);
            Writes(tracking);
        }

        Console.WriteLine($"verify: {_checks} checks passed");
        return 0;
    }

    private static void Check(bool holds, string what)
    {
        _checks++;
        if (!holds)
        {
            throw new InvalidOperationException("verify failed: " + what);
        }
    }

    /// <summary>Every mutation path of the study changes state, marks each key once and is captured.</summary>
    private static void Writes(Tracking tracking)
    {
        const int n = 5_000;
        foreach (var fixture in new[] { EntityFixture.Component(32, n), EntityFixture.Dense(32, n) })
        {
            fixture.Use(tracking);
            var contiguous = Selection.Of(n, 0.1, Pattern.Contiguous);
            var scattered = Selection.Of(n, 0.1, Pattern.Shuffled);
            scattered.Repeats = 3;
            var writes = fixture is ComponentFixture<P32>
                ? new[] { (Write.Immediate, scattered), (Write.Atomic, scattered), (Write.Bulk, scattered), (Write.BulkRange, contiguous) }
                : [(Write.Immediate, scattered), (Write.Atomic, scattered), (Write.Bulk, scattered)];
            foreach (var (write, selection) in writes)
            {
                fixture.Capture();
                var before = fixture.Total();
                fixture.Mutate(write, selection);
                Check(fixture.Total() == before + ((long)selection.Distinct * selection.Repeats), $"{write} changes state");
                fixture.Capture();
                Check(fixture.Buffer.Records == selection.Distinct, $"{write} {tracking} captures each key once: {fixture.Buffer.Records}");
                fixture.Capture();
                Check(fixture.Buffer.Records == 0, "capture rotates the set");
            }
        }
    }

    private static void Components(Tracking tracking)
    {
        const int n = 3_000;
        var fixture = new ComponentFixture<P32>(n);
        var store = fixture.Store;
        fixture.Use(tracking);
        var shadow = new Dictionary<int, (uint Generation, P32 Value)>();
        fixture.Remark([.. Enumerable.Range(0, n)]);
        var ids = fixture.Ids.ToList();
        var random = new Random(61);
        var step = Operation.Action<int>("churn", AccessSet.Exclusive, (context, round) =>
        {
            var writer = context.Write(store);
            for (var i = 0; i < 200; i++)
            {
                var at = random.Next(ids.Count);
                var id = ids[at];
                switch (random.Next(8))
                {
                    case 0:
                        context.DestroyEntity(id);
                        ids.RemoveAt(at);
                        break;
                    case 1:
                        // Beyond the first capacity in the later rounds, so the tracker grows while attached.
                        for (var k = 0; k <= round / 4; k++)
                        {
                            var created = context.CreateEntity();
                            writer.Add(created, new P32 { A = round, D = i });
                            ids.Add(created);
                        }

                        break;
                    case 2 when writer.Has(id):
                        writer.Remove(id);
                        break;
                    case 3 when !writer.Has(id):
                        writer.Add(id, new P32 { B = i });
                        break;
                    case 4 when writer.Has(id):
                        // No change.
                        writer.Set(id, writer.Get(id));
                        break;
                    case 5 when writer.Has(id):
                        context.Atomic((id, store), static (inner, a) =>
                        {
                            var w = inner.Write(a.store);
                            var value = w.Get(a.id);
                            var changed = value;
                            changed.C++;
                            w.Set(a.id, changed);
                            w.Set(a.id, value);
                            return Decision.Commit;
                        });
                        break;
                    default:
                        if (writer.Has(id))
                        {
                            var value = writer.Get(id);
                            value.A += i + 1;
                            writer.Set(id, value);
                        }

                        break;
                }
            }
        });
        var rejected = Operation.Action<int>("rejected", AccessSet.Exclusive, (context, _) => context.Atomic(0, (inner, _) =>
        {
            var writer = inner.Write(store);
            foreach (var id in ids.Take(50))
            {
                if (writer.Has(id))
                {
                    writer.Set(id, new P32 { A = -1 });
                }
            }

            inner.DestroyEntity(ids[1]);
            writer.Add(inner.CreateEntity(), default);
            return Decision.Reject("no");
        }));

        for (var round = 0; round < 40; round++)
        {
            fixture.Clock.Execute(step, round);
            fixture.Capture();
            Apply(fixture.Buffer, shadow, Unsafe32);
            Compare(fixture, ids, shadow);
        }

        fixture.Clock.Execute(rejected, 0);
        fixture.Capture();
        Check(fixture.Buffer.Records == 0, "a rejected scope marks nothing");
        Check(fixture.Tracked.KeyCapacity > 4_096, "the store grew while tracked");
    }

    private static int Unsafe32 => 32;

    private static void Apply(CaptureBuffer buffer, Dictionary<int, (uint, P32)> shadow, int size)
    {
        var bytes = buffer.Bytes;
        var seen = new HashSet<int>();
        var records = 0;
        for (var at = 0; at < bytes.Length; records++)
        {
            var key = MemoryMarshal.Read<int>(bytes[at..]);
            var generation = MemoryMarshal.Read<uint>(bytes[(at + 4)..]);
            var present = bytes[at + 8] == 1;
            at += 9;
            Check(seen.Add(key), "one record per key");
            if (present)
            {
                shadow[key] = (generation, MemoryMarshal.Read<P32>(bytes[at..]));
                at += size;
            }
            else
            {
                shadow.Remove(key);
            }
        }

        Check(records == buffer.Records, "record count");
    }

    private static void Compare(ComponentFixture<P32> fixture, List<EntityId> ids, Dictionary<int, (uint Generation, P32 Value)> shadow)
    {
        var members = 0;
        var read = Operation.Action<int>("compare", AccessSet.Of(Access.Read(fixture.Store)), (context, _) =>
        {
            var reader = context.Read(fixture.Store);
            foreach (var id in ids)
            {
                if (!reader.TryGet(id, out var value))
                {
                    continue;
                }

                members++;
                Check(shadow.TryGetValue(id.Index, out var copy), "member is in the copy");
                Check(copy.Generation == id.Generation, "generation");
                Check(copy.Value.A == value.A && copy.Value.B == value.B && copy.Value.C == value.C && copy.Value.D == value.D, "value");
            }
        });
        fixture.Clock.Execute(read, 0);
        Check(members == shadow.Count, $"no record of a removed member remains: {members} vs {shadow.Count}");
    }

    private static void Dense(Tracking tracking)
    {
        const int n = 4_000;
        var fixture = (DenseFixture<P8>)EntityFixture.Dense(8, n);
        fixture.Use(tracking);
        var copy = new long[n];
        var random = new Random(62);
        for (var round = 0; round < 20; round++)
        {
            var selection = Selection.Of(n, random.NextDouble() * 0.3, Pattern.Shuffled, round);
            fixture.Mutate((Write)(round % 3), selection);
            fixture.Capture();
            var bytes = fixture.Buffer.Bytes;
            for (var at = 0; at < bytes.Length; at += 12)
            {
                copy[MemoryMarshal.Read<int>(bytes[at..])] = MemoryMarshal.Read<long>(bytes[(at + 4)..]);
            }

            Check(fixture.Buffer.Records == selection.Distinct, "dense records");
            Check(copy.Sum() == fixture.Total(), "dense values");
        }
    }

    private static void Sequences(Tracking tracking)
    {
        const int owners = 500;
        var fixture = new SequenceFixture(owners, 8);
        fixture.Use(tracking);
        var shadow = new Dictionary<int, long[]>();
        fixture.Remark([.. fixture.Ids.Select(i => i.Index)]);
        var random = new Random(63);
        var alive = fixture.Ids.ToList();
        var churn = Operation.Action<int>("sequence-churn", AccessSet.Exclusive, (context, round) => context.Atomic(0, (inner, _) =>
        {
            var writer = inner.Write(fixture.Store);
            for (var i = 0; i < 60; i++)
            {
                var at = random.Next(alive.Count);
                var id = alive[at];
                switch (random.Next(6))
                {
                    case 0:
                        inner.DestroyEntity(id);
                        alive.RemoveAt(at);
                        break;
                    case 1 when writer.Has(id):
                        writer.Remove(id);
                        break;
                    case 2 when !writer.Has(id):
                        writer.Attach(id, 2);
                        break;
                    case 3 when writer.Has(id):
                        // Growth past the capacity moves the block.
                        writer.Append(id, round + i);
                        writer.Append(id, round - i);
                        break;
                    case 4 when writer.Has(id):
                        writer.Truncate(id, writer.Count(id) / 2);
                        break;
                    default:
                        var created = inner.CreateEntity();
                        writer.Attach(created, 4);
                        writer.Append(created, i);
                        alive.Add(created);
                        break;
                }
            }

            return Decision.Commit;
        }));
        for (var round = 0; round < 30; round++)
        {
            if (round > 0)
            {
                fixture.Clock.Execute(churn, round);
            }

            fixture.Mutate(round % 2 == 0 ? SequenceWrite.ReplaceOne : SequenceWrite.TruncateAppend, new SelectionOfAttached(fixture, alive, random).Value);
            fixture.Capture();
            var bytes = fixture.Buffer.Bytes;
            for (var at = 0; at < bytes.Length;)
            {
                var key = MemoryMarshal.Read<int>(bytes[at..]);
                var present = bytes[at + 8] == 1;
                var count = MemoryMarshal.Read<int>(bytes[(at + 9)..]);
                at += 13;
                if (present)
                {
                    shadow[key] = MemoryMarshal.Cast<byte, long>(bytes.Slice(at, count * 8)).ToArray();
                }
                else
                {
                    shadow.Remove(key);
                }

                at += count * 8;
            }

            var attached = 0;
            var read = Operation.Action<int>("compare", AccessSet.Of(Access.Read(fixture.Store)), (context, _) =>
            {
                var reader = context.Read(fixture.Store);
                Span<long> items = stackalloc long[256];
                foreach (var id in alive)
                {
                    if (!reader.Has(id))
                    {
                        continue;
                    }

                    attached++;
                    Check(reader.CopyTo(id, items, out var length), "room");
                    Check(shadow.TryGetValue(id.Index, out var held) && items[..length].SequenceEqual(held), "sequence values");
                }
            });
            fixture.Clock.Execute(read, 0);
            Check(attached == shadow.Count, "removed sequences are gone");
        }
    }

    /// <summary>A few attached owners to rewrite, by their place in the fixture.</summary>
    private sealed class SelectionOfAttached(SequenceFixture fixture, List<EntityId> alive, Random random)
    {
        public Selection Value
        {
            get
            {
                var attached = new HashSet<EntityId>();
                var store = fixture.Store;
                var read = Operation.Action<int>("attached", AccessSet.Of(Access.Read(store)), (context, _) =>
                {
                    var reader = context.Read(store);
                    foreach (var id in alive)
                    {
                        if (reader.Has(id) && reader.Count(id) == 8)
                        {
                            attached.Add(id);
                        }
                    }
                });
                fixture.Clock.Execute(read, 0);
                var places = Enumerable.Range(0, fixture.Ids.Length).Where(i => attached.Contains(fixture.Ids[i]) && random.Next(10) == 0).ToArray();
                return Selection.Exactly(places, fixture.Ids.Length);
            }
        }
    }
}
