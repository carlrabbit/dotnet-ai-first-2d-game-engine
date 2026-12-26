namespace Engine.Simulation.Tests;

/// <summary>What must hold at the edges of the authority: failed accesses, exposed metadata, administration and lifecycle.</summary>
public sealed class BoundaryTests
{
    private delegate void Access(SimContext context, Edge edge);

    [Test]
    [Arguments("reader address")]
    [Arguments("writer address")]
    [Arguments("set address")]
    [Arguments("layout resolves a foreign cell")]
    [Arguments("layout throws its own exception")]
    [Arguments("layout cannot name a cell during a bulk pass")]
    [Arguments("members change during enumeration")]
    [Arguments("no store")]
    [Arguments("in a nested scope")]
    public async Task ACaughtAccessFailureStillAbortsTheScope(string failure)
    {
        var edge = new Edge();
        using var evidence = edge.World.Subscribe(new MutationFilter { Outcomes = true });
        Access access = failure switch
        {
            "reader address" => static (c, e) => c.Read(e.Grid).Get(new CellAddress(2, 0)),
            "writer address" => static (c, e) => c.Write(e.Grid).Get(new CellAddress(0, -1)),
            "set address" => static (c, e) => c.Write(e.Grid).Set(new CellAddress(2, 0), 1),
            "layout resolves a foreign cell" => static (c, e) => c.Write(e.Odd).Set(Faulty.Foreign, 1),
            "layout throws its own exception" => static (c, e) => c.Write(e.Odd).Get(Faulty.Broken),
            "layout cannot name a cell during a bulk pass" => static (c, e) =>
                c.Write(e.Odd).Update(0, static (int _, ref int value, int _) => value++),
            "members change during enumeration" => static (c, e) =>
            {
                var marks = c.Write(e.Marks);
                foreach (var id in marks)
                {
                    marks.Remove(id);
                }
            },
            "no store" => static (c, _) => c.Read((ComponentStore<int>)null!),
            _ => static (c, e) => c.Atomic(e, static (inner, x) =>
            {
                try
                {
                    inner.Read(x.Grid).Get(new CellAddress(2, 0));
                }
                catch (SimulationException)
                {
                }

                return Decision.Commit;
            }),
        };
        var sloppy = Operation.Define<Edge, CommitResult>("sloppy", (context, e) => context.Atomic((e, access), static (tx, s) =>
        {
            tx.Write(s.e.Grid).Set(new CellAddress(0, 0), 7);
            try
            {
                s.access(tx, s.e);
            }
            catch (Exception)
            {
                // A body that carries on must not be able to commit what it already wrote.
            }

            return Decision.Commit;
        }));

        var result = edge.World.Execute(sloppy, edge);

        await Assert.That(result.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(result.Reason!).StartsWith("scope.aborted");
        await Assert.That(edge.State()).IsEqualTo((0, 0, 2));
        await Assert.That(evidence.Drain().Single().Kind).IsEqualTo(MutationKind.Rejected);
    }

    [Test]
    public async Task AnAccessFailureOutsideAScopeDoesNotAffectLaterScopes()
    {
        var edge = new Edge();
        var recovering = Operation.Define<Edge, (string, string, CommitResult)>("recovering", (context, e) =>
        {
            var outside = "none";
            var foreign = "none";
            try
            {
                context.Read(e.Grid).Get(new CellAddress(2, 0));
            }
            catch (SimulationException exception)
            {
                outside = exception.Code;
            }

            try
            {
                context.Read(e.Odd).Get(Faulty.Foreign);
            }
            catch (SimulationException exception)
            {
                foreign = exception.Code;
            }

            return (outside, foreign, context.Atomic(e, static (tx, x) =>
            {
                tx.Write(x.Grid).Set(new CellAddress(0, 0), 7);
                return Decision.Commit;
            }));
        });

        var (first, second, result) = edge.World.Execute(recovering, edge);

        await Assert.That((first, second, result.Status)).IsEqualTo(("address.invalid", "address.invalid", CommitStatus.Committed));
        await Assert.That(edge.State()).IsEqualTo((7, 0, 2));
    }

    [Test]
    public async Task DeclaredAccessCannotBeChangedThroughItsClaims()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var other = world.RegisterComponent<long>("other");
        var write = AccessSet.Of(Engine.Simulation.Access.Write(numbers));

        Tamper(write.Claims, new Claim(other, AccessMode.Read, KeyRange.All));

        var composed = AccessSet.Union(write, AccessSet.None);
        await Assert.That(composed.ConflictsWith(AccessSet.Of(Engine.Simulation.Access.Read(numbers)))).IsTrue();
        await Assert.That(write.Claims.Single().Store).IsEqualTo(numbers);
    }

    [Test]
    public async Task FieldDescriptorsCannotBeReplaced()
    {
        var world = new SimulationWorld();
        var store = world.RegisterComponent<Inventory>("inventory");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(store).Add(e, new Inventory(1, 1));
            return e;
        });

        // With the second descriptor gone, a change of Credits alone would no longer count as a change.
        Tamper(store.Fields, store.Fields[0]);
        using var evidence = world.Subscribe(new MutationFilter());
        var status = world.Execute(
            Operation.Define<EntityId, WriteStatus>("earn", AccessSet.Of(Engine.Simulation.Access.Write(store)), (context, e) =>
                context.Write(store).Set(e, new Inventory(1, 2))),
            id);

        await Assert.That(store.Fields.Select(f => f.Name)).IsEquivalentTo(["Apples", "Credits"]);
        await Assert.That(status).IsEqualTo(WriteStatus.Committed);
        await Assert.That(evidence.Drain().Single().Field!.Name).IsEqualTo("Credits");
    }

    [Test]
    public async Task SubscriptionFiltersCannotBeChangedAfterSubscribing()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(numbers).Add(e, 0);
            return e;
        });
        using var byStore = world.Subscribe(new MutationFilter { Stores = [numbers], Subjects = [id] });
        using var byField = world.Subscribe(new MutationFilter { Fields = [numbers.Field("Value")] });

        Tamper(byStore.Filter.Stores!, null!);
        Tamper(byStore.Filter.Subjects!, default);
        Tamper(byField.Filter.Fields!, null!);
        world.Execute(
            Operation.Define<EntityId, WriteStatus>("one", AccessSet.Of(Engine.Simulation.Access.Write(numbers)), (context, e) =>
                context.Write(numbers).Set(e, 1)),
            id);

        await Assert.That((byStore.Count, byField.Count)).IsEqualTo((1, 1));
        await Assert.That((byStore.Filter.Stores!.Count, byStore.Filter.Subjects!.Count, byField.Filter.Fields!.Count)).IsEqualTo((1, 1, 1));
    }

    [Test]
    public async Task BatchNodesCannotBeRemovedThroughTheList()
    {
        var world = new SimulationWorld();
        using var batch = new ExecutionBatch();
        var node = batch.Add(Operation.Define<Unit, int>("answer", AccessSet.None, (_, _) => 42), default);

        Tamper(batch.Nodes, null!);
        var result = world.Run(batch);

        await Assert.That((batch.Nodes.Count, result.Succeeded, node.Result)).IsEqualTo((1, 1, 42));
    }

    [Test]
    [Arguments("execute")]
    [Arguments("execute from a task")]
    [Arguments("setup")]
    [Arguments("run")]
    [Arguments("subscribe")]
    [Arguments("unsubscribe")]
    [Arguments("register")]
    [Arguments("require")]
    public async Task AnInvariantBeingRegisteredCannotReenterTheWorld(string call)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        world.Setup(s =>
        {
            s.Write(numbers).Add(s.CreateEntity(), 1);
            return 0;
        });
        var subscription = world.Subscribe(new MutationFilter());
        var nothing = Operation.Define<Unit, int>("nothing", AccessSet.None, (_, _) => 0);
        using var batch = new ExecutionBatch();
        batch.Add(nothing, default);
        Action reenter = call switch
        {
            "execute" => () => world.Execute(nothing, default),
            "execute from a task" => () => Wait.Start(() => world.Execute(nothing, default)).GetAwaiter().GetResult(),
            "setup" => () => world.Setup(_ => 0),
            "run" => () => world.Run(batch),
            "subscribe" => () => world.Subscribe(new MutationFilter()),
            "unsubscribe" => subscription.Dispose,
            "register" => () => world.RegisterComponent<long>("late"),
            _ => () => numbers.Require("inner", static (in int _) => true),
        };

        var code = "none";
        // A deadlock must fail the test, not hang the run.
        Wait.For(Wait.Start(() => code = Wait.CodeOf(() => numbers.Require("reenters", (in int _) =>
        {
            reenter();
            return true;
        }))));

        await Assert.That(code).IsEqualTo("operation.reentrant");
        await Assert.That(world.Admission).IsEqualTo((0, 0));

        // The refused invariant was not added and the world stays usable.
        await Assert.That(world.Execute(nothing, default)).IsEqualTo(0);
        world.Setup(s =>
        {
            s.Write(numbers).Add(s.CreateEntity(), 2);
            return 0;
        });
    }

    [Test]
    public async Task AnAddressLayoutCannotReenterTheWorldDuringRegistration()
    {
        var world = new SimulationWorld();
        var layout = new Faulty { OnCount = () => world.Setup(_ => 0) };
        var code = "none";

        Wait.For(Wait.Start(() => code = Wait.CodeOf(() => world.RegisterStore("odd", layout, 0))));

        await Assert.That(code).IsEqualTo("operation.reentrant");
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }

    [Test]
    [Arguments("commit")]
    [Arguments("reject")]
    [Arguments("throw")]
    public async Task EntityCountsShowOnlyCommittedLifecycleChanges(string outcome)
    {
        var world = new SimulationWorld();
        var first = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.CreateEntity();
            return e;
        });
        using var staged = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var inside = (Count: 0, KeyBound: 0, ScopeKeyBound: 0);
        var churn = Operation.Define<Unit, CommitResult>("churn", (context, _) => context.Atomic(0, (tx, _) =>
        {
            // Enough creations to grow the entity table.
            for (var i = 0; i < 20; i++)
            {
                tx.CreateEntity();
            }

            tx.DestroyEntity(first);
            inside = (world.EntityCount, world.EntityKeyBound, tx.EntityKeyBound);
            staged.Set();
            Wait.For(release);
            return outcome switch
            {
                "commit" => Decision.Commit,
                "reject" => Decision.Reject("no"),
                _ => throw new InvalidDataException("no"),
            };
        }));

        var running = Wait.Start(() =>
        {
            try
            {
                world.Execute(churn, default);
            }
            catch (InvalidDataException)
            {
            }
        });
        Wait.For(staged);
        var outside = (world.EntityCount, world.EntityKeyBound);
        release.Set();
        Wait.For(running);

        await Assert.That(outside).IsEqualTo((2, 2));
        await Assert.That(inside).IsEqualTo((2, 2, 22));
        await Assert.That((world.EntityCount, world.EntityKeyBound)).IsEqualTo(outcome == "commit" ? (21, 22) : (2, 2));
    }

    [Test]
    public async Task EachImmediateLifecycleCommitIsVisibleAtOnce()
    {
        var world = new SimulationWorld();
        var seen = world.Execute(
            Operation.Define<Unit, (int, int, int)>("immediate", (context, _) =>
            {
                var id = context.CreateEntity();
                var created = world.EntityCount;
                context.DestroyEntity(id);
                return (created, world.EntityCount, world.EntityKeyBound);
            }),
            default);

        await Assert.That(seen).IsEqualTo((1, 0, 1));
    }

    [Test]
    public async Task KeyRangesRestrictLifecycleRecords()
    {
        var world = new SimulationWorld();
        var marks = world.RegisterComponent<int>("mark");
        var delivered = new List<MutationRecord>();
        var second = new KeyRange(1, 2);
        using var everything = world.Subscribe(new MutationFilter { Keys = second }, records => delivered.AddRange(records.Span));
        using var lifecycleAndStore = world.Subscribe(new MutationFilter { Keys = second, Stores = [marks], EntityLifecycle = true });
        using var lifecycleOnly = world.Subscribe(new MutationFilter { Keys = second, Stores = [], EntityLifecycle = true });
        using var nothing = world.Subscribe(new MutationFilter { Keys = new KeyRange(1, 1) });

        var ids = world.Setup(s =>
        {
            var created = new[] { s.CreateEntity(), s.CreateEntity(), s.CreateEntity() };
            foreach (var id in created)
            {
                s.Write(marks).Add(id, 1);
            }

            return created;
        });
        world.Execute(
            Operation.Define<EntityId[], Unit>("destroy", (context, all) =>
            {
                foreach (var id in all)
                {
                    context.DestroyEntity(id);
                }

                return default;
            }),
            ids);

        MutationKind[] expected =
        [
            MutationKind.EntityCreated, MutationKind.ComponentAdded, MutationKind.ComponentRemoved, MutationKind.EntityDestroyed,
        ];
        await Assert.That(everything.Snapshot().Select(r => r.Kind)).IsEquivalentTo(expected);
        await Assert.That(lifecycleAndStore.Snapshot().Select(r => r.Kind)).IsEquivalentTo(expected);
        await Assert.That(lifecycleOnly.Snapshot().Select(r => r.Kind)).IsEquivalentTo([MutationKind.EntityCreated, MutationKind.EntityDestroyed]);
        await Assert.That(everything.Snapshot().Concat(lifecycleOnly.Snapshot()).Concat(delivered).All(r => r.Key == 1 && r.Subject == ids[1])).IsTrue();
        await Assert.That(delivered.Count).IsEqualTo(4);
        await Assert.That(nothing.Count).IsEqualTo(0);
    }

    [Test]
    public async Task WarmedAccessAndFilterMatchingAllocateNothing()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var grid = world.RegisterStore("grid", new GridLayout(8, 8), 0);
        var ids = world.Setup(s =>
        {
            var created = new[] { s.CreateEntity(), s.CreateEntity() };
            s.Write(numbers).Add(created[0], 0);
            s.Write(numbers).Add(created[1], 0);
            return created;
        });
        using var evidence = world.Subscribe(new MutationFilter { Fields = [numbers.Field("Value")], Subjects = [ids[0]], Keys = new KeyRange(0, 1) });
        var measure = Operation.Define<int, long>("measure", (context, writes) =>
        {
            var component = context.Write(numbers);
            var cells = context.Write(grid);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < writes; i++)
            {
                component.Set(ids[0], component.Get(ids[0]) + 1); // Selected and retained.
                component.Set(ids[1], component.Get(ids[1]) + 1); // Matched against the filter and skipped.
                var address = new CellAddress(i % 8, 0);
                cells.Set(address, cells.Get(address) + 1);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        });

        // Establishes retention capacity, which Clear keeps.
        world.Execute(measure, 1000);
        evidence.Clear();
        var allocated = world.Execute(measure, 1000);

        await Assert.That(evidence.Count).IsEqualTo(1000);
        await Assert.That(allocated).IsEqualTo(0L);
    }

    /// <summary>Overwrites or empties an exposed collection if it hands out anything writable.</summary>
    private static void Tamper<T>(IEnumerable<T> exposed, T replacement)
    {
        switch (exposed)
        {
            case T[] array:
                Array.Fill(array, replacement);
                break;
            case ICollection<T> { IsReadOnly: false } collection:
                collection.Clear();
                break;
        }
    }

    /// <summary>A layout that misbehaves for particular addresses.</summary>
    private sealed class Faulty : AddressLayout<int>
    {
        public const int Foreign = 100;
        public const int Broken = 101;

        public Action? OnCount { get; init; }

        public override int Count
        {
            get
            {
                OnCount?.Invoke();
                return 4;
            }
        }

        public override int IndexOf(int address) => address == Broken ? throw new KeyNotFoundException() : address;

        public override int AddressOf(int index) => index == 2 ? throw new InvalidDataException("unnamed cell") : index;
    }

    private sealed class Edge
    {
        public Edge()
        {
            Grid = World.RegisterStore("grid", new GridLayout(2, 2), 0);
            Odd = World.RegisterStore("odd", new Faulty(), 0);
            Marks = World.RegisterComponent<int>("mark");
            World.Setup(s =>
            {
                s.Write(Marks).Add(s.CreateEntity(), 1);
                s.Write(Marks).Add(s.CreateEntity(), 1);
                return 0;
            });
        }

        public SimulationWorld World { get; } = new();

        public DenseStore<CellAddress, int> Grid { get; }

        public DenseStore<int, int> Odd { get; }

        public ComponentStore<int> Marks { get; }

        /// <summary>The first cell of each dense store and the number of marked entities.</summary>
        public (int Cell, int Odd, int Marks) State() => World.Execute(
            Operation.Define<Unit, (int, int, int)>("state", (context, _) =>
            {
                var marks = 0;
                foreach (var id in context.Read(Marks))
                {
                    marks++;
                }

                return (context.Read(Grid).Get(new CellAddress(0, 0)), context.Read(Odd).Get(0), marks);
            }),
            default);
    }
}
