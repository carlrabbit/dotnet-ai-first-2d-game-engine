namespace Engine.Simulation.Tests;

/// <summary>Warmed, unobserved admission, scheduling and access allocate nothing.</summary>
public sealed class AllocationTests
{
    [Test]
    public async Task IndependentOperationsAllocateNothing()
    {
        var state = new State();

        var allocated = OnOwnThread(() => Allocated(() => state.World.Execute(state.Trade, 8)));

        await Assert.That(allocated).IsEqualTo(0L);
    }

    [Test]
    public async Task ASerialBatchAllocatesNothing()
    {
        var state = new State();
        using var batch = state.Tick();

        var allocated = OnOwnThread(() => Allocated(() => state.World.Run(batch, default, ExecutionMode.Serial).ThrowIfFailed()));

        await Assert.That(allocated).IsEqualTo(0L);
    }

    /// <summary>
    /// Workers allocate on their own threads, so this counts the whole process and runs alone. The smallest of
    /// several rounds discards unrelated background allocation and the first use of a new pool thread; what
    /// remains is far below one object per run.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task AParallelBatchAllocatesNothing()
    {
        const int Runs = 2000;
        var state = new State();
        using var batch = state.Tick();
        for (var i = 0; i < Runs; i++)
        {
            state.World.Run(batch).ThrowIfFailed();
        }

        var least = long.MaxValue;
        for (var round = 0; round < 10; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < Runs; i++)
            {
                state.World.Run(batch).ThrowIfFailed();
            }

            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least).IsLessThan(Runs);
    }

    private static T OnOwnThread<T>(Func<T> work)
    {
        var result = default(T);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        });
        thread.Start();
        thread.Join();
        return failure is null ? result! : throw new InvalidOperationException("The measured work failed.", failure);
    }

    private static long Allocated(Action call)
    {
        const int Calls = 1000;
        for (var i = 0; i < Calls; i++)
        {
            call();
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Calls; i++)
        {
            call();
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    /// <summary>A small tick: two partitions, a dense pass, then atomic scopes that wait for the partitions.</summary>
    private sealed class State
    {
        private readonly AtomicBody<int> _exchange;
        private readonly ComponentStore<int> _numbers;
        private readonly DenseStore<CellAddress, int> _grid;
        private readonly EntityId[] _ids;

        public State()
        {
            _numbers = World.RegisterComponent<int>("number");
            _grid = World.RegisterStore("grid", new GridLayout(8, 8), 0);
            _ids = World.Setup(s =>
            {
                var created = new EntityId[64];
                for (var i = 0; i < created.Length; i++)
                {
                    created[i] = s.CreateEntity();
                    s.Write(_numbers).Add(created[i], 0);
                }

                return created;
            });
            _exchange = (context, i) =>
            {
                var values = context.Write(_numbers);
                values.Set(_ids[i], values.Get(_ids[i]) - 1);
                values.Set(_ids[i + 1], values.Get(_ids[i + 1]) + 1);
                return Decision.Commit;
            };
            Trade = Operation.Define<int, int>("trade", AccessSet.Of(Access.Write(_numbers)), (context, count) =>
            {
                for (var i = 0; i < count; i++)
                {
                    context.Atomic(i, _exchange);
                }

                return count;
            });
        }

        public SimulationWorld World { get; } = new();

        public Operation<int, int> Trade { get; }

        public ExecutionBatch Tick()
        {
            var batch = new ExecutionBatch();
            var partitions = KeyRange.Partition(_ids.Length, 2)
                .Select(range => (BatchNode)batch.Add(
                    Operation.Define<Unit, int>("age", AccessSet.Of(Access.Write(_numbers, range)), (context, _) =>
                        context.Write(_numbers).Update(1, static (EntityId _, ref int value, int by) => value += by)),
                    default))
                .ToArray();
            batch.Add(
                Operation.Define<Unit, int>("grow", AccessSet.Of(Access.Write(_grid)), (context, _) =>
                    context.Write(_grid).Update(0, static (CellAddress _, ref int stage, int _) => stage++)),
                default);
            batch.Add(Trade, 8, partitions);
            return batch;
        }
    }
}
