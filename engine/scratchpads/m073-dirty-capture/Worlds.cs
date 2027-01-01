using System.Runtime.CompilerServices;
using Engine.Simulation;

namespace M073.DirtyCapture;

// Fixtures over the real stores. Every mutation goes through the coordinator and an operation with a declared
// access; every capture runs in the boundary persistence uses (SimulationCoordinator.Persist).

internal interface IPayload<T>
    where T : unmanaged, IPayload<T>
{
    static abstract void Change(ref T value);

    static abstract long Stamp(in T value);
}

#pragma warning disable CA1051 // Plain data: every field is part of the copied record.
internal struct P8 : IPayload<P8>
{
    public long A;

    public static void Change(ref P8 value) => value.A++;

    public static long Stamp(in P8 value) => value.A;
}

internal struct P32 : IPayload<P32>
{
    public long A, B, C, D;

    public static void Change(ref P32 value) => value.A++;

    public static long Stamp(in P32 value) => value.A;
}

internal struct P128 : IPayload<P128>
{
    public long A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P;

    public static void Change(ref P128 value) => value.A++;

    public static long Stamp(in P128 value) => value.A;
}
#pragma warning restore CA1051

public enum Pattern
{
    /// <summary>One run of neighbouring keys.</summary>
    Contiguous,

    /// <summary>Random keys, written in ascending order.</summary>
    Scattered,

    /// <summary>The same random keys, written in random order.</summary>
    Shuffled,
}

public enum Write
{
    /// <summary>One <c>Set</c> per key, each its own commit.</summary>
    Immediate,

    /// <summary>The same writes inside one atomic scope: journal, prepare, publish.</summary>
    Atomic,

    /// <summary><c>Update</c> over the whole store; the body changes the selected keys only.</summary>
    Bulk,

    /// <summary><c>Update</c> under a claim on just the selected range. Contiguous selections only.</summary>
    BulkRange,
}

/// <summary>Which keys a step changes.</summary>
internal sealed class Selection
{
    private Selection(int[] keys, int population)
    {
        Keys = keys;
        Mask = new byte[population];
        foreach (var key in keys)
        {
            Mask[key] = 1;
        }

        Range = keys.Length == 0 ? new KeyRange(0, 0) : new KeyRange(keys.Min(), keys.Max() + 1);
    }

    public int[] Keys { get; }

    public byte[] Mask { get; }

    public KeyRange Range { get; }

    public int Repeats { get; set; } = 1;

    public int Distinct => Keys.Length;

    public static Selection Exactly(int[] keys, int population) => new(keys, population);

    public static int CountOf(int population, double proportion) => Math.Max(1, (int)Math.Round(population * proportion));

    public static Selection Of(int population, double proportion, Pattern pattern, int seed = 47)
    {
        var count = CountOf(population, proportion);
        if (pattern == Pattern.Contiguous)
        {
            var first = Math.Min(population / 3, population - count);
            return new([.. Enumerable.Range(first, count)], population);
        }

        var all = Enumerable.Range(0, population).ToArray();
        new Random(seed).Shuffle(all);
        var keys = all[..count];
        if (pattern == Pattern.Scattered)
        {
            Array.Sort(keys);
        }

        return new(keys, population);
    }
}

/// <summary>The part of a fixture that does not depend on the value type.</summary>
internal abstract class Fixture
{
    private readonly Action _capture;
    private DirtyKeys? _list;
    private DirtyKeys? _flags;

    protected Fixture()
    {
        World = new SimulationWorld();
        _capture = () =>
        {
            Buffer.Reset();
            Tracked.Capture(Buffer);
        };
    }

    public SimulationWorld World { get; }

    public SimulationCoordinator Clock { get; private set; } = null!;

    public CaptureBuffer Buffer { get; } = new();

    public abstract Store Tracked { get; }

    public DirtyKeys? Keys => Tracked.Keys;

    public void Use(Tracking tracking) => Tracked.Keys = tracking switch
    {
        Tracking.List => _list ??= new(Tracking.List, Tracked.KeyCapacity),
        Tracking.Flags => _flags ??= new(Tracking.Flags, Tracked.KeyCapacity),
        _ => null,
    };

    /// <summary>The synchronous cost under study: discovery, copy and rotation, at a settled instant.</summary>
    public void Capture() => Clock.Persist(_capture);

    /// <summary>Marks without writing, for benchmarks that need the same dirty set again.</summary>
    public void Remark(int[] keys)
    {
        var dirty = Tracked.Keys!;
        foreach (var key in keys)
        {
            dirty.Mark(key);
        }
    }

    protected void Coordinate() => Clock = World.Coordinate();
}

internal abstract class EntityFixture : Fixture
{
    protected const int Chunk = 1 << 16;

    public abstract void Mutate(Write write, Selection selection);

    /// <summary>Sum of the stamps of every record, to prove that a write changed authoritative state.</summary>
    public abstract long Total();

    public static EntityFixture Component(int payload, int population) => payload switch
    {
        8 => new ComponentFixture<P8>(population),
        32 => new ComponentFixture<P32>(population),
        128 => new ComponentFixture<P128>(population),
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    public static EntityFixture Dense(int payload, int population) => payload switch
    {
        8 => new DenseFixture<P8>(population),
        32 => new DenseFixture<P32>(population),
        128 => new DenseFixture<P128>(population),
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };
}

internal sealed class ComponentFixture<T> : EntityFixture
    where T : unmanaged, IPayload<T>
{
    private readonly ComponentStore<T> _store;
    private readonly Operation<Selection, Unit> _immediate;
    private readonly Operation<Selection, Unit> _atomic;
    private readonly Operation<Selection, Unit> _bulk;
    private readonly Dictionary<Selection, Operation<Selection, Unit>> _ranges = [];
    private readonly Operation<PeriodicTick, CommitResult> _step;

    public ComponentFixture(int population, bool periodic = false)
    {
        _store = World.RegisterComponent<T>("records");
        Ids = new EntityId[population];
        Coordinate();
        for (var first = 0; first < population; first += Chunk)
        {
            var from = first;
            Clock.Setup(context =>
            {
                var writer = context.Write(_store);
                for (var i = from; i < Math.Min(from + Chunk, Ids.Length); i++)
                {
                    Ids[i] = context.CreateEntity();
                    writer.Add(Ids[i], default);
                }

                return 0;
            });
        }

        _immediate = Operation.Action<Selection>("immediate", AccessSet.Of(Access.Write(_store)), (c, s) => Set(c, s));
        _atomic = Operation.Action<Selection>("atomic", AccessSet.Of(Access.Write(_store)), (c, s) =>
            c.Atomic((this, s), static (inner, a) =>
            {
                a.Item1.Set(inner, a.s);
                return Decision.Commit;
            }));
        _bulk = Operation.Action<Selection>("bulk", AccessSet.Of(Access.Write(_store)), (c, s) => Update(c, s));
        _step = Operation.Define<PeriodicTick, CommitResult>("step", AccessSet.Of(Access.Write(_store)), (c, _) =>
        {
            if (StepWrite == Write.Atomic)
            {
                return c.Atomic((this, StepSelection!), static (inner, a) =>
                {
                    a.Item1.Set(inner, a.Item2);
                    return Decision.Commit;
                });
            }

            if (StepWrite == Write.Bulk)
            {
                Update(c, StepSelection!);
            }
            else
            {
                Set(c, StepSelection!);
            }

            return default;
        });
        if (periodic)
        {
            Clock.AddFixedStep(_step, Interval, SimulationInstant.Zero + Interval);
        }
    }

    public static SimulationDuration Interval { get; } = SimulationDuration.FromMilliseconds(10);

    public EntityId[] Ids { get; }

    public override Store Tracked => _store;

    public ComponentStore<T> Store => _store;

    public Selection? StepSelection { get; set; }

    public Write StepWrite { get; set; }

    /// <summary>One periodic occurrence through the coordinator.</summary>
    public void Step()
    {
        var result = Clock.AdvanceBy(Interval);
        if (result.Status != AdvanceStatus.Reached || result.Dispatched != 1)
        {
            throw new InvalidOperationException($"Step did not run: {result}.");
        }
    }

    public override void Mutate(Write write, Selection selection)
    {
        var operation = write switch
        {
            Write.Immediate => _immediate,
            Write.Atomic => _atomic,
            Write.Bulk => _bulk,
            _ => Range(selection),
        };
        Clock.Execute(operation, selection);
    }

    /// <summary>Removes and adds every component again in random order, so that slot order is unrelated to key order.</summary>
    public void Fragment()
    {
        var random = new Random(71);
        var order = (EntityId[])Ids.Clone();
        random.Shuffle(order);
        for (var first = 0; first < order.Length; first += Chunk)
        {
            var part = order[first..Math.Min(first + Chunk, order.Length)];
            Clock.Setup(context =>
            {
                var writer = context.Write(_store);
                foreach (var id in part)
                {
                    writer.Remove(id);
                }

                random.Shuffle(part);
                foreach (var id in part)
                {
                    writer.Add(id, default);
                }

                return 0;
            });
        }
    }

    public override long Total()
    {
        long total = 0;
        var sum = Operation.Action<int>("sum", AccessSet.Of(Access.Read(_store)), (c, _) =>
        {
            var reader = c.Read(_store);
            foreach (var id in Ids)
            {
                total += T.Stamp(reader.Get(id));
            }
        });
        Clock.Execute(sum, 0);
        return total;
    }

    private Operation<Selection, Unit> Range(Selection selection)
    {
        if (!_ranges.TryGetValue(selection, out var operation))
        {
            operation = Operation.Action<Selection>("bulk-range", AccessSet.Of(Access.Write(_store, selection.Range)), (c, s) => Update(c, s));
            _ranges.Add(selection, operation);
        }

        return operation;
    }

    private void Set(SimContext context, Selection selection)
    {
        var writer = context.Write(_store);
        for (var repeat = 0; repeat < selection.Repeats; repeat++)
        {
            foreach (var key in selection.Keys)
            {
                var id = Ids[key];
                var value = writer.Get(id);
                T.Change(ref value);
                writer.Set(id, in value);
            }
        }
    }

    private void Update(SimContext context, Selection selection)
    {
        var writer = context.Write(_store);
        for (var repeat = 0; repeat < selection.Repeats; repeat++)
        {
            writer.Update(selection.Mask, static (EntityId id, ref T value, byte[] mask) =>
            {
                if (mask[id.Index] != 0)
                {
                    T.Change(ref value);
                }
            });
        }
    }
}

internal sealed class DenseFixture<T> : EntityFixture
    where T : unmanaged, IPayload<T>
{
    private const int Width = 100;

    private readonly DenseStore<CellAddress, T> _store;
    private readonly Operation<Selection, Unit> _immediate;
    private readonly Operation<Selection, Unit> _atomic;
    private readonly Operation<Selection, Unit> _bulk;

    public DenseFixture(int population)
    {
        _store = World.RegisterStore<CellAddress, T>("cells", new GridLayout(Width, population / Width));
        Coordinate();
        var access = AccessSet.Of(Access.Write(_store));
        _immediate = Operation.Action<Selection>("immediate", access, (c, s) => Set(c, s));
        _atomic = Operation.Action<Selection>("atomic", access, (c, s) =>
            c.Atomic((this, s), static (inner, a) =>
            {
                a.Item1.Set(inner, a.s);
                return Decision.Commit;
            }));
        _bulk = Operation.Action<Selection>("bulk", access, (c, s) =>
        {
            var writer = c.Write(_store);
            for (var repeat = 0; repeat < s.Repeats; repeat++)
            {
                writer.Update(s.Mask, static (CellAddress at, ref T value, byte[] mask) =>
                {
                    if (mask[(at.Y * Width) + at.X] != 0)
                    {
                        T.Change(ref value);
                    }
                });
            }
        });
    }

    public override Store Tracked => _store;

    public override void Mutate(Write write, Selection selection) => Clock.Execute(
        write switch { Write.Immediate => _immediate, Write.Atomic => _atomic, _ => _bulk },
        selection);

    public override long Total()
    {
        long total = 0;
        var sum = Operation.Action<int>("sum", AccessSet.Of(Access.Read(_store)), (c, _) =>
        {
            var reader = c.Read(_store);
            for (var i = 0; i < _store.Layout.Count; i++)
            {
                total += T.Stamp(reader.Get(_store.Layout.AddressOf(i)));
            }
        });
        Clock.Execute(sum, 0);
        return total;
    }

    private void Set(SimContext context, Selection selection)
    {
        var writer = context.Write(_store);
        for (var repeat = 0; repeat < selection.Repeats; repeat++)
        {
            foreach (var key in selection.Keys)
            {
                var at = _store.Layout.AddressOf(key);
                var value = writer.Get(at);
                T.Change(ref value);
                writer.Set(at, in value);
            }
        }
    }
}

public enum SequenceWrite
{
    /// <summary>Inside one atomic scope: copy out, change one element, replace.</summary>
    ReplaceOne,

    /// <summary>Drop the last element and append one, each its own commit. The length stays.</summary>
    TruncateAppend,
}

/// <summary>One sequence of 8 byte elements per entity; the logical record is the whole sequence.</summary>
internal sealed class SequenceFixture : Fixture
{
    private readonly SequenceStore<long> _store;
    private readonly EntityId[] _ids;
    private readonly long[] _scratch;
    private readonly Operation<Selection, Unit> _replace;
    private readonly Operation<Selection, Unit> _append;
    private long _next;

    public SequenceFixture(int owners, int length)
    {
        _store = World.RegisterSequence<long>("sequences");
        _ids = new EntityId[owners];
        _scratch = new long[length];
        Coordinate();
        const int chunk = 4096;
        for (var first = 0; first < owners; first += chunk)
        {
            var from = first;
            Clock.Setup(context =>
            {
                var writer = context.Write(_store);
                for (var i = from; i < Math.Min(from + chunk, owners); i++)
                {
                    _ids[i] = context.CreateEntity();
                    writer.Attach(_ids[i], length);
                    writer.AppendRange(_ids[i], _scratch);
                }

                return 0;
            });
        }

        var access = AccessSet.Of(Access.Write(_store));
        _replace = Operation.Action<Selection>("replace-one", access, (c, s) =>
            c.Atomic((this, s), static (inner, a) =>
            {
                a.Item1.Replace(inner, a.s);
                return Decision.Commit;
            }));
        _append = Operation.Action<Selection>("truncate-append", access, (c, s) =>
        {
            var writer = c.Write(_store);
            foreach (var key in s.Keys)
            {
                var id = _ids[key];
                writer.Truncate(id, _scratch.Length - 1);
                writer.Append(id, ++_next);
            }
        });
    }

    public override Store Tracked => _store;

    public EntityId[] Ids => _ids;

    public SequenceStore<long> Store => _store;

    public void Mutate(SequenceWrite write, Selection selection) =>
        Clock.Execute(write == SequenceWrite.ReplaceOne ? _replace : _append, selection);

    private void Replace(SimContext context, Selection selection)
    {
        var writer = context.Write(_store);
        foreach (var key in selection.Keys)
        {
            var id = _ids[key];
            writer.CopyTo(id, _scratch, out _);
            _scratch[0] = ++_next;
            writer.Replace(id, _scratch);
        }
    }
}

internal static class Memory
{
    private static readonly byte[] Other = new byte[64 << 20];

    /// <summary>Stands for the rest of a frame: touches more than the last level cache holds.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Evict()
    {
        var other = Other;
        for (var i = 0; i < other.Length; i += 64)
        {
            other[i]++;
        }
    }
}
