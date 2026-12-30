namespace Engine.Simulation.Tests;

public sealed class SpatialTests
{
    private static SpatialBody At(string definition, int x, int z, float yaw = 0, int y = 0, int state = 0) =>
        Yard.At(definition, x, z, yaw, y, state);

    [Test]
    public async Task YawIsCanonicalFiniteAndRightHanded()
    {
        await Assert.That(new Yaw(-90).Degrees).IsEqualTo(270f);
        await Assert.That(new Yaw(720).Degrees).IsEqualTo(0f);
        await Assert.That(new Yaw(-1e-9f).Degrees).IsEqualTo(0f);
        await Assert.That(float.IsNegative(new Yaw(-0f).Degrees)).IsFalse();
        await Assert.That(() => new Yaw(float.NaN)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => new Yaw(float.PositiveInfinity)).Throws<ArgumentOutOfRangeException>();

        // The closed door runs toward +X; turned 90 degrees it runs toward -Z.
        var yard = new Yard();
        var door = yard.Spawn(At("door", 0, 0, 90));
        await Assert.That(yard.Near(12, -90)).IsEquivalentTo([door]);
        await Assert.That(yard.Near(12, 90)).IsEmpty();
    }

    [Test]
    public async Task OnlyPositionedEntitiesExistInSpaceAndDefinitionsAreShared()
    {
        var yard = new Yard();
        var placed = yard.Spawn(At("crate", 100, 100));
        var other = yard.Spawn(At("crate", 900, 100));
        var abstractItem = yard.World.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(yard.Notes).Add(id, new TradeStats(1));
            return id;
        });

        await Assert.That(yard.Query(new SpatialArea(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue))).IsEquivalentTo([placed, other]);
        await Assert.That(yard.Run((y, context) => context.Spatial(y.Bodies).TryGetBounds(abstractItem, out _))).IsFalse();
        await Assert.That(ReferenceEquals(yard.Run((y, context) => context.Spatial(y.Bodies).Catalog), Yard.Catalog)).IsTrue();
    }

    [Test]
    public async Task UnplaceableBodiesAreRefusedOnEveryWritePathAndChangeNothing()
    {
        var yard = new Yard();
        var id = yard.Spawn(At("crate", 100, 100));
        SpatialBody[] bad =
        [
            At("crate", int.MaxValue, 0),
            At("crate", 0, int.MinValue),
            new(default, default, default),
            new(default, default, new PhysicalDefinitionId(99)),
            At("crate", 0, 0, state: 1),
            At("crate", 0, 0, state: -1),
        ];
        foreach (var body in bad)
        {
            await Assert.That(yard.Run((y, context) => context.Write(y.Bodies).Set(id, body))).IsEqualTo(WriteStatus.Rejected);
            var scope = yard.Run((y, context) => context.Atomic(body, (inner, value) =>
            {
                inner.Write(y.Bodies).Set(id, value);
                return Decision.Commit;
            }));
            await Assert.That(scope.Status).IsEqualTo(CommitStatus.Rejected);
            await Assert.That(() => yard.Spawn(body)).Throws<SimulationException>();
        }

        await Assert.That(yard.Near(100, 100)).IsEquivalentTo([id]);
        await Assert.That(yard.Statistics.Members).IsEqualTo(1);
        await Assert.That(yard.World.EntityCount).IsEqualTo(1);

        // Extents reach the last representable centimetre.
        var edge = yard.Spawn(At("crate", int.MaxValue - 50, int.MinValue + 50));
        await Assert.That(yard.Near(int.MaxValue - 100, int.MinValue + 100)).IsEquivalentTo([edge]);
        await Assert.That(yard.Overlapping(At("crate", int.MaxValue - 100, int.MinValue + 100))).IsEquivalentTo([edge]);
    }

    [Test]
    public async Task QueriesFilterDeduplicateAndGrowTheCallersStorage()
    {
        var yard = new Yard(cellSize: 100);
        var spread = yard.Spawn(At("pillars", -50, -50)); // many cells, negative ones included
        var crate = yard.Spawn(At("crate", -30, -30));
        var huge = yard.Spawn(At("huge", 0, 0)); // larger than the grid keeps per body
        for (var i = 0; i < 40; i++)
        {
            yard.Spawn(At("crate", 2000 + (i * 10), -2000));
        }

        var around = new SpatialArea(-400, -400, 400, 400);
        await Assert.That(yard.Query(around)).IsEquivalentTo([spread, crate, huge]);
        await Assert.That(yard.Query(around, Yard.Furniture)).IsEquivalentTo([spread, crate]);
        await Assert.That(yard.Query(around, Yard.Wall)).IsEquivalentTo([spread, huge]);
        await Assert.That(yard.Query(around with { MinY = 101 })).IsEquivalentTo([spread]);
        await Assert.That(yard.Query(new SpatialArea(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue))).Count().IsEqualTo(43);
        await Assert.That(yard.Results.Capacity).IsGreaterThanOrEqualTo(43);
        await Assert.That(yard.Query(new SpatialArea(10, 10, -10, -10))).IsEmpty();
        await Assert.That(yard.Statistics.OversizeMembers).IsEqualTo(1);

        // A local query examines what is near, not the world.
        yard.Query(new SpatialArea(-60, -60, -40, -40));
        await Assert.That(yard.Results.Examined).IsLessThanOrEqualTo(3);
    }

    [Test]
    public async Task AScopeQueriesItsOwnCreationsMovesAndRemovalsBeforeCommit()
    {
        var yard = new Yard();
        var moved = yard.Spawn(At("crate", 0, 0));
        var removed = yard.Spawn(At("crate", 0, 500));
        var destroyed = yard.Spawn(At("crate", 0, 1000));

        var staged = yard.Run((y, context) =>
        {
            EntityId created = default;
            var seen = new List<EntityId[]>();
            var result = context.Atomic(0, (scope, _) =>
            {
                var bodies = scope.Write(y.Bodies);
                bodies.Set(moved, At("crate", 5000, 0));
                bodies.Remove(removed);
                scope.DestroyEntity(destroyed);

                // Reuses the destroyed slot: the same key, a new identity, inside one scope.
                created = scope.CreateEntity();
                bodies.Add(created, At("crate", 0, -500));

                var reader = scope.Spatial(y.Bodies);
                foreach (var (x, z) in new[] { (0, 0), (5000, 0), (0, 500), (0, 1000), (0, -500) })
                {
                    reader.Query(new SpatialArea(x - 10, z - 10, x + 10, z + 10), y.Results);
                    seen.Add(y.Results.Items.ToArray());
                }

                reader.Query(new SpatialArea(-100_000_000, -100_000_000, 100_000_000, 100_000_000), y.Results); // walks bodies
                seen.Add(y.Results.Items.ToArray());
                reader.FindOverlaps(At("crate", 5000, 0), Yard.Solid, Yard.Solid, y.Results);
                seen.Add(y.Results.Items.ToArray());
                return Decision.Commit;
            });
            return (result, created, seen);
        });

        await Assert.That(staged.result.Status).IsEqualTo(CommitStatus.Committed);
        await Assert.That(staged.created.Index).IsEqualTo(destroyed.Index);
        await Assert.That(staged.seen[0]).IsEmpty();
        await Assert.That(staged.seen[1]).IsEquivalentTo([moved]);
        await Assert.That(staged.seen[2]).IsEmpty();
        await Assert.That(staged.seen[3]).IsEmpty();
        await Assert.That(staged.seen[4]).IsEquivalentTo([staged.created]);
        await Assert.That(staged.seen[5]).IsEquivalentTo([moved, staged.created]);
        await Assert.That(staged.seen[6]).IsEquivalentTo([moved]);
        await Assert.That(yard.Near(0, -500)).IsEquivalentTo([staged.created]);
        await Assert.That(yard.Near(5000, 0)).IsEquivalentTo([moved]);
        await Assert.That(yard.Near(0, 1000)).IsEmpty();
        await Assert.That(yard.Statistics.Members).IsEqualTo(2);
    }

    [Test]
    public async Task EveryFailedScopeLeavesStateAndIndexAsTheyWere()
    {
        var yard = new Yard();
        var moved = yard.Spawn(At("crate", 0, 0));
        var noted = yard.World.Setup(context =>
        {
            context.Write(yard.Notes).Add(moved, new TradeStats(1));
            return moved;
        });
        var before = yard.Statistics;

        Decision Churn(SimContext scope, int ending)
        {
            var bodies = scope.Write(yard.Bodies);
            bodies.Set(moved, At("crate", 5000, 5000));
            var created = scope.CreateEntity();
            bodies.Add(created, At("pillars", 5000, 5000));
            switch (ending)
            {
                case 0:
                    return Decision.Reject("no");
                case 1:
                    scope.Write(yard.Notes).Set(noted, new TradeStats(-1)); // second store refuses
                    return Decision.Commit;
                case 2:
                    throw new InvalidOperationException("boom");
                default:
                    try
                    {
                        bodies.Set(default, default);
                    }
                    catch (SimulationException)
                    {
                        // Caught, but the scope is poisoned.
                    }

                    return Decision.Commit;
            }
        }

        for (var ending = 0; ending < 4; ending++)
        {
            var run = () => yard.Run((_, context) => context.Atomic(ending, Churn));
            if (ending == 2)
            {
                await Assert.That(run).Throws<InvalidOperationException>();
            }
            else
            {
                await Assert.That(run().Status).IsEqualTo(CommitStatus.Rejected);
            }

            await Assert.That(yard.Statistics).IsEqualTo(before with { MembershipCapacity = yard.Statistics.MembershipCapacity, ReservedBytes = yard.Statistics.ReservedBytes });
            await Assert.That(yard.Near(0, 0)).IsEquivalentTo([moved]);
            await Assert.That(yard.Near(5000, 5000)).IsEmpty();
        }
    }

    [Test]
    public async Task ANetNoOpChangesNothingAndReportsNothing()
    {
        var yard = new Yard();
        var id = yard.Spawn(At("crate", 0, 0));
        using var evidence = yard.World.Subscribe(new MutationFilter());

        var result = yard.Run((y, context) => context.Atomic(0, (scope, _) =>
        {
            var bodies = scope.Write(y.Bodies);
            bodies.Set(id, At("crate", 9000, 0));
            bodies.Set(id, At("crate", 0, 0));
            scope.Spatial(y.Bodies).Query(new SpatialArea(-10, -10, 10, 10), y.Results);
            return y.Results.Contains(id) ? Decision.Commit : Decision.Reject("lost");
        }));

        await Assert.That(result.Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(evidence.Drain().Length).IsEqualTo(0);
        await Assert.That(yard.Run((y, context) => context.Write(y.Bodies).Set(id, At("crate", 0, 0)))).IsEqualTo(WriteStatus.NoChange);
        await Assert.That(yard.Near(0, 0)).IsEquivalentTo([id]);
    }

    [Test]
    public async Task LifecycleStateAndSlotReuseKeepTheIndexCurrent()
    {
        var yard = new Yard();
        var door = yard.Spawn(At("door", 0, 0));
        await Assert.That(yard.Overlapping(At("crate", 75, 0), ignore: default)).IsEquivalentTo([door]);
        await Assert.That(yard.Query(new SpatialArea(-10, -10, 10, 10), Yard.Wall)).IsEquivalentTo([door]);

        // Opening changes geometry and categories through an ordinary immediate write.
        await Assert.That(yard.Run((y, context) => context.Write(y.Bodies).Set(door, At("door", 0, 0, state: 1)))).IsEqualTo(WriteStatus.Committed);
        await Assert.That(yard.Overlapping(At("crate", 75, 0))).IsEmpty();
        await Assert.That(yard.Overlapping(At("crate", 0, 75))).IsEquivalentTo([door]);
        await Assert.That(yard.Query(new SpatialArea(-10, -10, 10, 10), Yard.Wall)).IsEmpty();

        await Assert.That(yard.Run((y, context) => context.Write(y.Bodies).Remove(door))).IsEqualTo(WriteStatus.Committed);
        await Assert.That(yard.Near(0, 0)).IsEmpty();
        yard.Run((y, context) => context.Write(y.Bodies).Add(door, At("crate", 700, 700)));
        await Assert.That(yard.Near(700, 700)).IsEquivalentTo([door]);
        yard.Run((_, context) => context.DestroyEntity(door));
        var reused = yard.Spawn(At("crate", -700, -700));
        await Assert.That(reused.Index).IsEqualTo(door.Index);
        await Assert.That(yard.Near(700, 700)).IsEmpty();
        await Assert.That(yard.Near(-700, -700)).IsEquivalentTo([reused]);
        await Assert.That(yard.Statistics.Members).IsEqualTo(1);
    }

    [Test]
    public async Task BulkUpdatesPublishEachBodyAndKeepEarlierOnesOnFailure()
    {
        var yard = new Yard();
        var ids = Enumerable.Range(0, 50).Select(i => yard.Spawn(At("crate", i * 300, 0))).ToArray();

        var changed = yard.Run((y, context) => context.Write(y.Bodies).Update(
            2000,
            static (EntityId _, ref SpatialBody body, int by) => body = body with { Position = body.Position with { Z = by } }));

        await Assert.That(changed).IsEqualTo(50);
        await Assert.That(yard.Query(new SpatialArea(-100, 1900, 20_000, 2100))).Count().IsEqualTo(50);
        await Assert.That(yard.Query(new SpatialArea(-100, -100, 20_000, 100))).IsEmpty();

        var run = () => yard.Run((y, context) => context.Write(y.Bodies).Update(
            ids[20],
            static (EntityId id, ref SpatialBody body, EntityId stop) =>
                body = body with { Position = new WorldPosition(id == stop ? int.MaxValue : body.Position.X, 0, 4000) }));
        await Assert.That(run).Throws<SimulationException>();
        var advanced = yard.Query(new SpatialArea(-100, 3900, 20_000, 4100));
        var stayed = yard.Query(new SpatialArea(-100, 1900, 20_000, 2100));
        await Assert.That(advanced.Length).IsEqualTo(20);
        await Assert.That(stayed.Length).IsEqualTo(30);
        await Assert.That(stayed).Contains(ids[20]);
    }

    [Test]
    public async Task IndexedWritesAreObservedLikeAnyOtherStore()
    {
        var yard = new Yard();
        var plain = yard.World.RegisterComponent<SpatialBody>("plain");
        var id = yard.Spawn(At("crate", 0, 0));
        yard.World.Setup(context => context.Write(plain).Add(id, At("crate", 0, 0)));
        using var evidence = yard.World.Subscribe(new MutationFilter());
        foreach (var store in new[] { yard.Bodies, plain })
        {
            yard.World.Execute(Operation.Define<int, WriteStatus>(
                "move",
                AccessSet.Of(Access.Write(store)),
                (context, x) => context.Write(store).Set(id, At("crate", x, 0, 10))), 250, ExecutionStamp.AtTick(7, 3));
            yard.World.Execute(Operation.Define<int, int>(
                "sweep",
                AccessSet.Of(Access.Write(store)),
                (context, x) => context.Write(store).Update(x, static (EntityId _, ref SpatialBody b, int to) => b = b with { Position = new WorldPosition(to, 1, 2) })), 400);
        }

        var records = evidence.Drain().ToArray();
        var indexed = records.Where(r => r.Store == yard.Bodies).ToArray();
        var reference = records.Where(r => r.Store == plain).ToArray();

        static string Shape(MutationRecord r) => $"{r.Kind} {r.Origin} {r.At} {r.Correlation} {r.Key} {r.Field!.Name} {r.BoxedBefore} {r.BoxedAfter}";
        await Assert.That(indexed.Select(Shape)).IsEquivalentTo(reference.Select(Shape));
        await Assert.That(indexed.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(2);
    }

    [Test]
    public async Task QueriesAndWritesNeedAClaimOverTheWholeStore()
    {
        var yard = new Yard();
        var id = yard.Spawn(At("crate", 0, 0));
        string Code(AccessSet access, Action<SimContext> body) => Wait.CodeOf(() => yard.World.Execute(
            Operation.Define<int, int>("probe", access, (context, _) =>
            {
                body(context);
                return 0;
            }), 0));
        void Query(SimContext context) => context.Spatial(yard.Bodies).Query(default, yard.Results);
        void Move(SimContext context) => context.Write(yard.Bodies).Set(id, At("crate", 10, 0));
        var narrowRead = AccessSet.Of(Access.Read(yard.Bodies, new KeyRange(0, 10)));
        var narrowWrite = AccessSet.Of(Access.Write(yard.Bodies, new KeyRange(0, 10)));
        var split = AccessSet.Of(Access.Write(yard.Bodies, new KeyRange(0, 10)), Access.Write(yard.Bodies, new KeyRange(10, int.MaxValue)));

        await Assert.That(Code(AccessSet.None, Query)).IsEqualTo("access.undeclared");
        await Assert.That(Code(narrowRead, Query)).IsEqualTo("access.undeclared");
        await Assert.That(Code(narrowWrite, Query)).IsEqualTo("access.undeclared");
        await Assert.That(Code(narrowWrite, Move)).IsEqualTo("access.undeclared");
        await Assert.That(Code(AccessSet.Of(Access.Read(yard.Bodies)), Move)).IsEqualTo("access.undeclared");
        await Assert.That(Code(AccessSet.Of(Access.Write(yard.Bodies)), c => c.Write(yard.Bodies).Remove(id))).IsEqualTo("access.structure");
        await Assert.That(Code(AccessSet.Of(Access.Structure(yard.Bodies)), c => c.DestroyEntity(id))).IsEqualTo("access.exclusive");
        await Assert.That(Code(AccessSet.Of(Access.Read(yard.Notes)), c => c.Spatial(yard.World.RegisterComponent<SpatialBody>("x")))).IsEqualTo("operation.reentrant");
        var loose = yard.World.RegisterComponent<SpatialBody>("loose");
        await Assert.That(Code(AccessSet.Of(Access.Read(loose)), c => c.Spatial(loose))).IsEqualTo("spatial.unindexed");

        // A keyed read that inspects no index keeps its range semantics; ranges covering everything count as whole.
        await Assert.That(Code(narrowRead, c => c.Read(yard.Bodies).Get(id))).IsEqualTo("none");
        await Assert.That(Code(split, c =>
        {
            Query(c);
            Move(c);
        })).IsEqualTo("none");
        await Assert.That(yard.Near(10, 0)).IsEquivalentTo([id]);
    }

    [Test]
    public async Task CompatibleSpatialReadsOverlapAndWritersExcludeThem()
    {
        var yard = new Yard();
        yard.Spawn(At("crate", 0, 0));
        using var together = new Barrier(2);
        var read = Operation.Define<SpatialResults, int>("read", AccessSet.Of(Access.Read(yard.Bodies)), (context, results) =>
        {
            context.Spatial(yard.Bodies).Query(new SpatialArea(-10, -10, 10, 10), results);
            Wait.For(together);
            return results.Count;
        });
        var first = Wait.Start(() => yard.World.Execute(read, new SpatialResults()));
        var second = Wait.Start(() => yard.World.Execute(read, new SpatialResults()));
        Wait.For(first);
        Wait.For(second);

        var write = AccessSet.Of(Access.Write(yard.Bodies));
        await Assert.That(write.ConflictsWith(AccessSet.Of(Access.Read(yard.Bodies)))).IsTrue();
        await Assert.That(write.ConflictsWith(AccessSet.Of(Access.Write(yard.Notes)))).IsFalse();
    }

    [Test]
    public async Task ConflictingAtomicPlacementsAdmitExactlyOne()
    {
        var yard = new Yard();
        var ids = yard.World.Setup(context =>
        {
            var created = new EntityId[16];
            for (var i = 0; i < created.Length; i++)
            {
                created[i] = context.CreateEntity();
            }

            return created;
        });
        var place = Operation.Define<EntityId, CommitResult>(
            "place",
            AccessSet.Of(Access.Structure(yard.Bodies)),
            (context, id) => context.Atomic(id, (scope, entity) =>
            {
                var results = new SpatialResults();
                var wanted = At("crate", entity.Index, 0); // every pair overlaps
                scope.Spatial(yard.Bodies).FindOverlaps(in wanted, Yard.Solid, Yard.Solid, results);
                if (results.Count != 0)
                {
                    return Decision.Reject("occupied");
                }

                Thread.Yield();
                scope.Write(yard.Bodies).Add(entity, wanted);
                return Decision.Commit;
            }));

        for (var round = 0; round < 20; round++)
        {
            var outcomes = new CommitResult[ids.Length];
            var tasks = ids.Select((id, i) => Wait.Start(() => outcomes[i] = yard.World.Execute(place, id))).ToArray();
            foreach (var task in tasks)
            {
                Wait.For(task);
            }

            await Assert.That(outcomes.Count(o => o.IsCommitted)).IsEqualTo(1);
            await Assert.That(yard.Statistics.Members).IsEqualTo(1);
            var winner = yard.Near(0, 0, 200).Single();
            yard.Run((y, context) => context.Write(y.Bodies).Remove(winner));
        }
    }

    [Test]
    public async Task ScheduledHandlersMoveBodiesThroughTheSameCommitBoundary()
    {
        var yard = new Yard();
        var clock = yard.World.Coordinate();
        var arrivals = clock.RegisterRequests<EntityId>("arrival");
        var id = clock.Setup(context =>
        {
            var created = context.CreateEntity();
            context.Write(yard.Bodies).Add(created, At("crate", 0, 0));
            return created;
        });
        clock.Handle(arrivals, Operation.Define<EntityId, CommitResult>(
            "arrive",
            AccessSet.Of(Access.Write(yard.Bodies)),
            (context, entity) =>
            {
                context.Write(yard.Bodies).Set(entity, At("crate", 3000, 0));
                return default;
            }));
        clock.Schedule(arrivals, SimulationInstant.Zero + SimulationDuration.FromSeconds(1), id);

        clock.AdvanceBy(SimulationDuration.FromSeconds(2));

        var near = clock.Execute(
            Operation.Define<SpatialResults, int>("look", AccessSet.Of(Access.Read(yard.Bodies)), (context, results) =>
            {
                context.Spatial(yard.Bodies).Query(new SpatialArea(2990, -10, 3010, 10), results);
                return results.Count;
            }),
            yard.Results);
        await Assert.That(near).IsEqualTo(1);
    }

    [Test]
    public async Task CatalogsRequireEveryRoleToBeDeclared()
    {
        var box = new LocalBox(new(0, 1), new(0, 1), new(0, 1));
        PhysicalCatalog Build(params RoleGeometry[] geometry) =>
            new(["solid"], [new PhysicalDefinition("a", [new PhysicalState("s", 0, box, geometry)])]);

        await Assert.That(() => Build()).Throws<SimulationException>();
        await Assert.That(() => Build(RoleGeometry.Empty("other"))).Throws<SimulationException>();
        await Assert.That(() => Build(RoleGeometry.Empty("solid"), RoleGeometry.Empty("solid"))).Throws<SimulationException>();
        await Assert.That(Build(RoleGeometry.Empty("solid")).Definitions.Count).IsEqualTo(1);
    }
}
