namespace Engine.Simulation.Tests;

/// <summary>The lifetime of the reentrancy marker and what marking an admitted execution costs.</summary>
public sealed class AdmissionCostTests
{
    /// <summary>
    /// What one admitted execution or batch node allocates for a caller without ambient values: its token and
    /// the execution context that carries it. Pins current behaviour; not an accepted performance budget.
    /// </summary>
    private const long Marking = 96;

    private static readonly Operation<int, int> Echo = Operation.Define<int, int>("echo", AccessSet.None, static (_, n) => n);

    [Test]
    public async Task ATaskLeftOverFromAnEndedExecutionIsAcceptedWhileTheNextOneRuns()
    {
        var world = new SimulationWorld();
        using var nextRunning = new ManualResetEventSlim();
        Task<int>? leftOver = null;
        var first = Operation.Define<Unit, Unit>("first", AccessSet.None, (_, _) =>
        {
            leftOver = Task.Factory.StartNew(
                () =>
                {
                    Wait.For(nextRunning);
                    return world.Execute(Echo, 5);
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            return default;
        });
        var next = Operation.Define<Unit, int>("next", AccessSet.None, (_, _) =>
        {
            nextRunning.Set();
            Wait.For(leftOver!);
            return leftOver!.Result;
        });

        world.Execute(first, default);

        await Assert.That(world.Execute(next, default)).IsEqualTo(5);
    }

    [Test]
    public async Task WorkStartedBeforeAnExecutionIsAcceptedWhileItRuns()
    {
        var world = new SimulationWorld();
        using var running = new ManualResetEventSlim();
        var independent = Task.Factory.StartNew(
            () =>
            {
                Wait.For(running);
                return world.Execute(Echo, 5);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        var waiting = Operation.Define<Unit, int>("waiting", AccessSet.None, (_, _) =>
        {
            running.Set();
            Wait.For(independent);
            return independent.Result;
        });

        await Assert.That(world.Execute(waiting, default)).IsEqualTo(5);
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task AmbientValuesPassThroughAnExecutionAsThroughACall(bool change, bool fail)
    {
        var world = new SimulationWorld();
        var ambient = new AsyncLocal<string?> { Value = "caller" };
        var seen = "";
        var refused = "";
        var body = Operation.Define<Unit, Unit>("ambient", AccessSet.None, (_, _) =>
        {
            seen = ambient.Value!;
            if (change)
            {
                ambient.Value = "body";
            }

            // Changing an ambient value must not lose the marker.
            refused = Wait.CodeOf(() => world.Execute(Echo, 1));
            return fail ? throw new InvalidDataException("body") : default;
        });

        try
        {
            world.Execute(body, default);
        }
        catch (InvalidDataException)
        {
        }

        var after = ambient.Value;
        var next = world.Execute(Echo, 5);

        await Assert.That((seen, refused)).IsEqualTo(("caller", "operation.reentrant"));
        await Assert.That(after).IsEqualTo(change ? "body" : "caller");
        await Assert.That(next).IsEqualTo(5);
    }

    [Test]
    public async Task ACallerThatSuppressesFlowCanStillExecute()
    {
        var world = new SimulationWorld();
        var body = Operation.Define<Unit, string>("direct", AccessSet.None, (_, _) => Wait.CodeOf(() => world.Execute(Echo, 1)));
        var results = OnCleanThread(() =>
        {
            using var suppressed = ExecutionContext.SuppressFlow();
            return (world.Execute(body, default), world.Execute(Echo, 5));
        });

        await Assert.That(results).IsEqualTo(("operation.reentrant", 5));
    }

    [Test]
    [Arguments(0, Marking)]
    [Arguments(1, 112L)]
    [Arguments(2, 128L)]
    public async Task AnAdmittedExecutionAllocatesOnlyItsMarker(int ambientValues, long expected)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(numbers).Add(e, 0);
            return e;
        });
        var write = Operation.Define<EntityId, Unit>("write", AccessSet.Of(Access.Write(numbers)), (context, e) =>
        {
            var values = context.Write(numbers);
            values.Set(e, values.Get(e) + 1);
            return default;
        });

        var each = OnCleanThread(() =>
        {
            for (var i = 0; i < ambientValues; i++)
            {
                new AsyncLocal<string>().Value = "host";
            }

            return AllocatedPerCall(() => world.Execute(write, id));
        });

        await Assert.That(each).IsEqualTo(expected);
    }

    [Test]
    public async Task ASerialBatchAllocatesOnlyTheMarkersOfItsNodes()
    {
        var world = new SimulationWorld();
        using var batch = Batch();

        var each = OnCleanThread(() => AllocatedPerCall(() => world.Run(batch, default, ExecutionMode.Serial)));

        await Assert.That(each).IsEqualTo(batch.Nodes.Count * Marking);
    }

    /// <summary>
    /// Workers allocate on their own threads, so this counts the whole process and runs alone. The smallest of
    /// several rounds discards unrelated background allocation; the margin is far below one object per run.
    /// </summary>
    [Test]
    [NotInParallel]
    public async Task AParallelBatchAllocatesOnlyTheMarkersOfItsNodes()
    {
        const int Runs = 2000;
        var world = new SimulationWorld();
        using var batch = Batch();
        for (var i = 0; i < Runs; i++)
        {
            world.Run(batch);
        }

        var least = long.MaxValue;
        for (var round = 0; round < 5; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < Runs; i++)
            {
                world.Run(batch);
            }

            least = Math.Min(least, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(least / (double)Runs).IsBetween(batch.Nodes.Count * Marking, (batch.Nodes.Count * Marking) + 8);
    }

    /// <summary>Independent nodes, exclusive nodes that have to wait for them, and an order edge.</summary>
    private static ExecutionBatch Batch()
    {
        var batch = new ExecutionBatch();
        var first = batch.Add(Echo, 1);
        batch.Add(Echo, 2);
        batch.Add(Operation.Define<int, int>("alone", static (_, n) => n), 3);
        batch.Add(Echo, 4, first);
        return batch;
    }

    /// <summary>Runs on a thread that inherits no ambient values, such as those of the test runner.</summary>
    private static T OnCleanThread<T>(Func<T> work)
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
        thread.UnsafeStart();
        thread.Join();
        return failure is null ? result! : throw new InvalidOperationException("The measured work failed.", failure);
    }

    private static long AllocatedPerCall(Action call)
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

        return (GC.GetAllocatedBytesForCurrentThread() - before) / Calls;
    }
}
