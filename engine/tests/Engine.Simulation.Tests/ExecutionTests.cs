using System.Reflection;

namespace Engine.Simulation.Tests;

public sealed class ExecutionTests
{
    [Test]
    public async Task DisjointPartitionsOfOneStoreMutateSimultaneously()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var ids = Populate(world, numbers, 1000);
        using var rendezvous = new Barrier(2);
        var ranges = KeyRange.Partition(world.EntityKeyBound, 2);
        using var batch = new ExecutionBatch();
        var progressedWhileBothActive = new int[2];
        for (var p = 0; p < 2; p++)
        {
            var part = p;
            batch.Add(
                Operation.Define<Unit, int>($"part{p}", AccessSet.Of(Access.Write(numbers, ranges[p])), (context, _) =>
                {
                    var writer = context.Write(numbers);
                    var written = 0;
                    foreach (var id in writer)
                    {
                        writer.Set(id, writer.Get(id) + 1);
                        if (++written == 1)
                        {
                            // Both are inside the admitted write path with work behind and ahead of them.
                            Wait.For(rendezvous);
                        }
                        else if (written == 250)
                        {
                            Wait.For(rendezvous);
                            progressedWhileBothActive[part] = written;
                        }
                    }

                    return written;
                }),
                default);
        }

        world.Run(batch).ThrowIfFailed();

        await Assert.That(progressedWhileBothActive).IsEquivalentTo([250, 250]);
        await Assert.That(Values(world, numbers, ids).All(v => v == 1)).IsTrue();
    }

    [Test]
    public async Task ReadOnlyEvaluationsOverlap()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        Populate(world, numbers, 10);
        using var rendezvous = new Barrier(3);
        var sum = Operation.Define<Unit, int>("sum", AccessSet.Of(Access.Read(numbers)), (context, _) =>
        {
            Wait.For(rendezvous);
            var reader = context.Read(numbers);
            var total = 0;
            foreach (var id in reader)
            {
                total += reader.Get(id) + 1;
            }

            return total;
        });
        using var batch = new ExecutionBatch();
        var a = batch.Add(sum, default);
        var b = batch.Add(sum, default);
        var c = batch.Add(sum, default);

        world.Run(batch).ThrowIfFailed();

        await Assert.That((a.Result, b.Result, c.Result)).IsEqualTo((10, 10, 10));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ConflictingAccessNeverOverlaps(bool broadReadFirst)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var ids = Populate(world, numbers, 100);
        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var entered = 0;
        var broadRead = Operation.Define<bool, int>("broad", AccessSet.Of(Access.Read(numbers)), (context, hold) =>
        {
            Interlocked.Increment(ref entered);
            Hold(hold, holding, release);
            return context.Read(numbers).Get(ids[5]);
        });
        var narrowWrite = Operation.Define<bool, int>("narrow", AccessSet.Of(Access.Write(numbers, new KeyRange(5, 6))), (context, hold) =>
        {
            Interlocked.Increment(ref entered);
            Hold(hold, holding, release);
            context.Write(numbers).Set(ids[5], 7);
            return 7;
        });
        var (first, second) = broadReadFirst ? (broadRead, narrowWrite) : (narrowWrite, broadRead);
        var seen = -1;

        var one = Wait.Start(() => world.Execute(first, true));
        Wait.For(holding);
        var two = Wait.Start(() => seen = world.Execute(second, false));
        Wait.Until(() => world.Admission.Waiting == 1);

        await Assert.That(world.Admission.Running).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref entered)).IsEqualTo(1);
        release.Set();
        Wait.For(one);
        Wait.For(two);
        await Assert.That(entered).IsEqualTo(2);
        await Assert.That(seen).IsEqualTo(7);
    }

    [Test]
    public async Task ConflictModelCoversRangesModesAndExclusivity()
    {
        var world = new SimulationWorld();
        var a = world.RegisterComponent<int>("a");
        var b = world.RegisterComponent<int>("b");
        static AccessSet Set(params Claim[] claims) => AccessSet.Of(claims);
        bool Conflicts(AccessSet x, AccessSet y) => x.ConflictsWith(y) && y.ConflictsWith(x);

        await Assert.That(Conflicts(Set(Access.Read(a)), Set(Access.Read(a)))).IsFalse();
        await Assert.That(Conflicts(Set(Access.Write(a)), Set(Access.Write(b)))).IsFalse();
        await Assert.That(Conflicts(Set(Access.Write(a, new(0, 10))), Set(Access.Write(a, new(10, 20))))).IsFalse();
        await Assert.That(Conflicts(Set(Access.Write(a, new(0, 11))), Set(Access.Write(a, new(10, 20))))).IsTrue();
        await Assert.That(Conflicts(Set(Access.Write(a, new(3, 4))), Set(Access.Read(a)))).IsTrue();
        await Assert.That(Conflicts(Set(Access.Write(a)), Set(Access.Write(a)))).IsTrue();
        await Assert.That(Conflicts(Set(Access.Structure(a)), Set(Access.Read(a, new(0, 0))))).IsTrue();
        await Assert.That(Conflicts(Set(Access.Structure(a)), Set(Access.Write(b)))).IsFalse();
        await Assert.That(Conflicts(AccessSet.Exclusive, AccessSet.None)).IsTrue();
        await Assert.That(Conflicts(AccessSet.Union(Set(Access.Read(a)), Set(Access.Write(b))), Set(Access.Read(b)))).IsTrue();
        await Assert.That(Operation.Define<int, int>("undeclared", static (_, x) => x).Access.IsExclusive).IsTrue();
    }

    [Test]
    public async Task UndeclaredAccessIsRefusedBeforeItMutates()
    {
        var world = new SimulationWorld();
        var a = world.RegisterComponent<int>("a");
        var b = world.RegisterComponent<int>("b");
        var ids = Populate(world, a, 10);
        world.Setup(s =>
        {
            s.Write(b).Add(ids[0], 1);
            return 0;
        });
        var nested = Operation.Define<Unit, Unit>("writes-b", AccessSet.Of(Access.Write(b)), (context, _) =>
        {
            context.Write(b).Set(ids[0], 99);
            return default;
        });
        string Run(AccessSet access, OperationAction<int> body) =>
            Wait.CodeOf(() => world.Execute(Operation.Action("probe", access, body), 0));
        var onlyA = AccessSet.Of(Access.Write(a));
        var lowA = AccessSet.Of(Access.Write(a, new(0, 5)), Access.Read(a, new(5, 8)));

        await Assert.That(Run(onlyA, (c, _) => nested.Invoke(c, default))).IsEqualTo("access.undeclared");
        await Assert.That(Run(onlyA, (c, _) => c.Read(b).Has(ids[0]))).IsEqualTo("access.undeclared");
        await Assert.That(Run(AccessSet.Of(Access.Read(a)), (c, _) => c.Write(a))).IsEqualTo("access.undeclared");
        await Assert.That(Run(lowA, (c, _) => c.Write(a).Set(ids[5], 99))).IsEqualTo("access.undeclared");
        await Assert.That(Run(lowA, (c, _) => c.Read(a).Get(ids[8]))).IsEqualTo("access.undeclared");
        await Assert.That(Run(lowA, (c, _) => c.Write(a).Get(ids[7]))).IsEqualTo("none");
        await Assert.That(Run(onlyA, (c, _) => c.Write(a).Remove(ids[0]))).IsEqualTo("access.structure");
        await Assert.That(Run(onlyA, (c, _) => c.CreateEntity())).IsEqualTo("access.exclusive");
        await Assert.That(Run(onlyA, (c, _) => c.DestroyEntity(ids[0]))).IsEqualTo("access.exclusive");
        await Assert.That(world.Setup(s => (s.Read(a).Get(ids[0]), s.Read(a).Get(ids[5]), s.Read(b).Get(ids[0])))).IsEqualTo((0, 0, 1));

        // Enumeration covers the claimed range, not merely what a query would return.
        var visited = world.Execute(Operation.Define<Unit, int>("count", lowA, (c, _) =>
        {
            var n = 0;
            foreach (var id in c.Write(a))
            {
                n++;
            }

            return n;
        }), default);
        await Assert.That(visited).IsEqualTo(5);

        // The declared union of a composed operation is enough for its parts.
        var composed = Operation.Define<Unit, Unit>("composed", AccessSet.Union(onlyA, nested.Access), (c, _) => nested.Invoke(c, default));
        world.Execute(composed, default);
        await Assert.That(world.Setup(s => s.Read(b).Get(ids[0]))).IsEqualTo(99);
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }

    [Test]
    public async Task MembershipCannotChangeUnderARunningEnumeration()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var ids = Populate(world, numbers, 50);
        using var midway = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var enumerate = Operation.Define<Unit, int>("enumerate", AccessSet.Of(Access.Read(numbers, new(0, 25))), (context, _) =>
        {
            var count = 0;
            foreach (var id in context.Read(numbers))
            {
                if (++count == 3)
                {
                    midway.Set();
                    Wait.For(release);
                }
            }

            return count;
        });
        // Removing a key outside the enumerated range still moves entries inside the shared sparse set.
        var remove = Operation.Define<Unit, WriteStatus>("remove", AccessSet.Of(Access.Structure(numbers)), (context, _) =>
            context.Write(numbers).Remove(ids[40]));
        var count = 0;

        var reading = Wait.Start(() => count = world.Execute(enumerate, default));
        Wait.For(midway);
        var removing = Wait.Start(() => world.Execute(remove, default));
        Wait.Until(() => world.Admission.Waiting == 1);
        await Assert.That(removing.IsCompleted).IsFalse();
        release.Set();
        Wait.For(reading);
        Wait.For(removing);
        await Assert.That(count).IsEqualTo(25);

        // Inside one operation the change is detected instead.
        var selfModify = Operation.Action<int>("self", AccessSet.Of(Access.Structure(numbers)), (context, _) =>
        {
            var writer = context.Write(numbers);
            foreach (var id in writer)
            {
                writer.Remove(id);
            }
        });
        await Assert.That(Wait.CodeOf(() => world.Execute(selfModify, 0))).IsEqualTo("enumeration.modified");
    }

    [Test]
    public async Task AWaitingExclusiveRequestIsNotOvertaken()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        using var holding = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var order = new List<string>();
        var read = Operation.Define<(string Name, bool Hold), int>("read", AccessSet.Of(Access.Read(numbers)), (_, args) =>
        {
            lock (order)
            {
                order.Add(args.Name);
            }

            Hold(args.Hold, holding, release);
            return 0;
        });
        var exclusive = Operation.Define<Unit, int>("exclusive", (_, _) =>
        {
            lock (order)
            {
                order.Add("exclusive");
            }

            return 0;
        });

        var first = Wait.Start(() => world.Execute(read, ("first", true)));
        Wait.For(holding);
        var second = Wait.Start(() => world.Execute(exclusive, default));
        Wait.Until(() => world.Admission.Waiting == 1);
        var third = Wait.Start(() => world.Execute(read, ("late", false)));
        Wait.Until(() => world.Admission.Waiting == 2);
        release.Set();
        Wait.For(first);
        Wait.For(second);
        Wait.For(third);

        await Assert.That(order.SequenceEqual(["first", "exclusive", "late"])).IsTrue();
    }

    [Test]
    public async Task AnUnrelatedReleaseDoesNotLetALaterReaderOvertakeAWaitingWriter()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var other = world.RegisterComponent<int>("other");
        using var readHolding = new ManualResetEventSlim();
        using var readRelease = new ManualResetEventSlim();
        using var otherHolding = new ManualResetEventSlim();
        using var otherRelease = new ManualResetEventSlim();
        var unrelated = Operation.Define<Unit, int>("unrelated", AccessSet.Of(Access.Write(other)), (_, _) =>
        {
            Hold(true, otherHolding, otherRelease);
            return 0;
        });
        var read = Operation.Define<bool, int>("read", AccessSet.Of(Access.Read(numbers)), (_, hold) =>
        {
            Hold(hold, readHolding, readRelease);
            return 0;
        });
        var write = Operation.Define<Unit, int>("write", AccessSet.Of(Access.Write(numbers)), static (_, _) => 0);

        var first = Wait.Start(() => world.Execute(read, true));
        Wait.For(readHolding);
        var side = Wait.Start(() => world.Execute(unrelated, default));
        Wait.For(otherHolding);
        var writer = Wait.Start(() => world.Execute(write, default));
        Wait.Until(() => world.Admission.Waiting == 1);
        var late = Wait.Start(() => world.Execute(read, false));
        Wait.Until(() => world.Admission.Waiting == 2);

        // This release rescans the queue while the writer is still blocked by the first reader.
        otherRelease.Set();
        Wait.For(side);
        await Assert.That(world.Admission).IsEqualTo((1, 2));
        await Assert.That(late.IsCompleted).IsFalse();

        readRelease.Set();
        Wait.For(first);
        Wait.For(writer);
        Wait.For(late);
    }

    [Test]
    public async Task DependenciesOrderWorkThatDoesNotConflict()
    {
        var world = new SimulationWorld();
        var order = new List<int>();
        using var batch = new ExecutionBatch();
        Operation<int, int> Step() => Operation.Define<int, int>("step", AccessSet.None, (_, n) =>
        {
            lock (order)
            {
                order.Add(n);
            }

            return n;
        });
        var third = batch.Add(Step(), 3);
        var second = batch.Add(Step(), 2);
        var first = batch.Add(Step(), 1);
        batch.Order(first, second);
        batch.Order(second, third);

        for (var i = 0; i < 20; i++)
        {
            order.Clear();
            var result = world.Run(batch, default, i % 2 == 0 ? ExecutionMode.Parallel : ExecutionMode.Serial);
            await Assert.That(result.Succeeded).IsEqualTo(3);
            await Assert.That(order.SequenceEqual([1, 2, 3])).IsTrue();
        }
    }

    [Test]
    public async Task CyclesAndForeignDependenciesAreRefusedBeforeAnythingRuns()
    {
        var world = new SimulationWorld();
        var ran = 0;
        var step = Operation.Define<int, int>("step", AccessSet.None, (_, n) => Interlocked.Increment(ref ran));
        using var batch = new ExecutionBatch();
        using var other = new ExecutionBatch();
        var a = batch.Add(step, 0);
        var b = batch.Add(step, 0, a);
        batch.Add(step, 0);
        batch.Order(b, a);

        await Assert.That(Wait.CodeOf(() => world.Run(batch))).IsEqualTo("batch.cycle");
        await Assert.That(Wait.CodeOf(() => other.Add(step, 0, a))).IsEqualTo("batch.dependency");
        await Assert.That(ran).IsEqualTo(0);
    }

    [Test]
    public async Task AFailedNodeSkipsItsDependentsOnlyAndTheWorldRemainsUsable()
    {
        foreach (var mode in new[] { ExecutionMode.Serial, ExecutionMode.Parallel })
        {
            var t = new TradeWorld();
            var fail = Operation.Define<Unit, CommitResult>("fail", t.Exchange.Access, (context, _) =>
                context.Atomic(0, (tx, _) =>
                {
                    tx.Write(t.Inventories).Set(t.Seller, default);
                    throw new InvalidDataException("node failure");
                }));
            using var batch = new ExecutionBatch();
            var failed = batch.Add(fail, default);
            var dependent = batch.Add(t.Exchange, t.ThreeApplesForTwoCredits, failed);
            var transitive = batch.Add(t.Exchange, t.ThreeApplesForTwoCredits, dependent);
            var independent = batch.Add(t.Exchange, t.ThreeApplesForTwoCredits);

            var result = t.World.Run(batch, default, mode);

            await Assert.That((result.Succeeded, result.Failed, result.Skipped)).IsEqualTo((1, 1, 2));
            await Assert.That((failed.Status, dependent.Status, transitive.Status, independent.Status))
                .IsEqualTo((NodeStatus.Failed, NodeStatus.Skipped, NodeStatus.Skipped, NodeStatus.Succeeded));
            await Assert.That(result.ThrowIfFailed).Throws<AggregateException>();
            await Assert.That(t.Read()).IsEqualTo((new Inventory(7, 2), new Inventory(3, 6), 1));
            await Assert.That(t.World.Admission).IsEqualTo((0, 0));
        }
    }

    [Test]
    public async Task OperationsAndTasksTheyStartCannotScheduleButLaterWorkCan()
    {
        var world = new SimulationWorld();
        var inner = Operation.Define<int, int>("inner", AccessSet.None, static (_, n) => n);
        var direct = "";
        var fromTask = "";
        Task<int>? later = null;
        using var operationEnded = new ManualResetEventSlim();
        var outer = Operation.Define<int, int>("outer", (context, n) =>
        {
            direct = Wait.CodeOf(() => world.Execute(inner, n));
            var child = Task.Run(() => Wait.CodeOf(() => world.Execute(inner, n)));
            child.Wait(Wait.Limit);
            fromTask = child.Result;

            // Started inside, submitting after the operation returned: ordinary follow-up work.
            later = Task.Run(() =>
            {
                Wait.For(operationEnded);
                return world.Execute(inner, 5);
            });
            return n;
        });

        world.Execute(outer, 1);
        operationEnded.Set();

        await Assert.That((direct, fromTask)).IsEqualTo(("operation.reentrant", "operation.reentrant"));
        await Assert.That(await later!).IsEqualTo(5);
    }

    [Test]
    public async Task ScopesCannotOutliveTheirExecution()
    {
        // The context and every view are by-ref-like, so the compiler rejects storing them in a field,
        // capturing them in a lambda or task, or returning them from an operation.
        Type[] scopes =
        [
            typeof(SimContext), typeof(ComponentReader<>), typeof(ComponentWriter<>), typeof(DenseReader<,>),
            typeof(DenseWriter<,>), typeof(EntityEnumerator<>),
        ];
        await Assert.That(scopes.All(t => t.IsByRefLike)).IsTrue();
        var publicScopes = typeof(SimContext).Assembly.GetExportedTypes()
            .Where(t => t.GetConstructors(BindingFlags.Public | BindingFlags.Instance).Length == 0 && t.IsByRefLike);
        await Assert.That(publicScopes).IsEquivalentTo(scopes);
    }

    [Test]
    public async Task SerialAndParallelRunsReachTheSameResults()
    {
        var serial = Simulate(ExecutionMode.Serial);
        var parallel = Simulate(ExecutionMode.Parallel);
        await Assert.That(parallel.SequenceEqual(serial)).IsTrue();
        await Assert.That(serial.Sum()).IsEqualTo(Enumerable.Range(0, 5000).Sum(i => (i % 7) + 30));

        static int[] Simulate(ExecutionMode mode)
        {
            var world = new SimulationWorld();
            var hunger = world.RegisterComponent<int>("hunger");
            var ids = Populate(world, hunger, 5000);
            world.Setup(s =>
            {
                for (var i = 0; i < ids.Length; i++)
                {
                    s.Write(hunger).Set(ids[i], i % 7);
                }

                return 0;
            });
            using var batch = new ExecutionBatch();
            foreach (var range in KeyRange.Partition(world.EntityKeyBound, 4))
            {
                batch.Add(
                    Operation.Define<Unit, int>("metabolism", AccessSet.Of(Access.Write(hunger, range)), (context, _) =>
                        context.Write(hunger).Update(1, static (EntityId _, ref int value, int by) => value += by)),
                    default);
            }

            for (var tick = 0; tick < 30; tick++)
            {
                world.Run(batch, ExecutionStamp.AtTick(tick), mode).ThrowIfFailed();
            }

            return Values(world, hunger, ids);
        }
    }

    [Test]
    public async Task TheSimulationReferencesNoNativeOrLegacyLibrary()
    {
        var references = typeof(SimulationWorld).Assembly.GetReferencedAssemblies().Select(a => a.Name!);
        await Assert.That(references.All(n => n.StartsWith("System.", StringComparison.Ordinal))).IsTrue();
    }

    private static void Hold(bool hold, ManualResetEventSlim holding, ManualResetEventSlim release)
    {
        if (hold)
        {
            holding.Set();
            Wait.For(release);
        }
    }

    private static int[] Values(SimulationWorld world, ComponentStore<int> store, EntityId[] ids) => world.Setup(s =>
    {
        var values = new int[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            values[i] = s.Read(store).Get(ids[i]);
        }

        return values;
    });

    private static EntityId[] Populate(SimulationWorld world, ComponentStore<int> store, int count) => world.Setup(s =>
    {
        var ids = new EntityId[count];
        for (var i = 0; i < count; i++)
        {
            ids[i] = s.CreateEntity();
            s.Write(store).Add(ids[i], 0);
        }

        return ids;
    });
}
