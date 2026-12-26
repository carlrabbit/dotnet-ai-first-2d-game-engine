using System.Text.Json;

namespace Engine.Simulation.Tests;

public sealed class ObservationTests
{
    [Test]
    public async Task RepeatedImmediateWritesStayDistinctAndAStagedReturnIsANoOp()
    {
        var t = new TradeWorld();
        using var evidence = t.World.Subscribe(new MutationFilter { Outcomes = true });
        var bounce = Operation.Define<bool, (WriteStatus, WriteStatus, WriteStatus, CommitResult)>(
            "bounce",
            AccessSet.Of(Access.Write(t.Stats)),
            (context, atomic) =>
            {
                var stats = context.Write(t.Stats);
                if (atomic)
                {
                    var result = context.Atomic(0, (tx, _) =>
                    {
                        tx.Write(t.Stats).Set(t.Seller, new TradeStats(5));
                        tx.Write(t.Stats).Set(t.Seller, new TradeStats(0));
                        return Decision.Commit;
                    });
                    return (default, default, default, result);
                }

                return (stats.Set(t.Seller, new TradeStats(5)), stats.Set(t.Seller, new TradeStats(0)), stats.Set(t.Seller, new TradeStats(0)), default);
            });

        var immediate = t.World.Execute(bounce, false);
        var records = evidence.Drain();
        await Assert.That((immediate.Item1, immediate.Item2, immediate.Item3))
            .IsEqualTo((WriteStatus.Committed, WriteStatus.Committed, WriteStatus.NoChange));
        await Assert.That(records.Select(r => (r.Before<int>(), r.After<int>(), r.StreamRevision))).IsEquivalentTo([(0, 5, 2L), (5, 0, 3L)]); // Setup was revision 1.
        await Assert.That(records[0].CommitId).IsLessThan(records[1].CommitId);

        var staged = t.World.Execute(bounce, true).Item4;
        await Assert.That((staged.Status, staged.CommitId)).IsEqualTo((CommitStatus.NoChange, 0L));
        await Assert.That(evidence.Drain().Single().Kind).IsEqualTo(MutationKind.NoChange);

        // Retained records are values: later writes cannot alter them.
        t.World.Execute(bounce, false);
        await Assert.That((records[0].Before<int>(), records[0].After<int>())).IsEqualTo((0, 5));
    }

    [Test]
    public async Task LifecycleAndComponentTransitionsAreExact()
    {
        var world = new SimulationWorld();
        var bodies = world.RegisterComponent<Body>("body");
        var tags = world.RegisterComponent<Tag>("tag");
        using var evidence = world.Subscribe(new MutationFilter());

        var id = world.Setup(
            s =>
            {
                var e = s.CreateEntity();
                s.Write(bodies).Add(e, new Body(new Position(1, 2), 3, 4));
                s.Write(tags).Add(e, default);
                return e;
            },
            ExecutionStamp.AtTick(1));
        var created = evidence.Drain();
        world.Setup(s => s.Write(bodies).Set(id, new Body(new Position(1, 9), 3, 5)), ExecutionStamp.AtTick(2));
        var changed = evidence.Drain();
        world.Setup(s => s.DestroyEntity(id), ExecutionStamp.AtTick(3));
        var destroyed = evidence.Drain();

        await Assert.That(created.Select(r => (r.Kind, r.Field?.Name, r.BoxedAfter))).IsEquivalentTo(new (MutationKind, string?, object?)[]
        {
            (MutationKind.EntityCreated, null, null),
            (MutationKind.ComponentAdded, "At.X", 1f),
            (MutationKind.ComponentAdded, "At.Y", 2f),
            (MutationKind.ComponentAdded, "Energy", 3d),
            (MutationKind.ComponentAdded, "Mood", (byte)4),
            (MutationKind.ComponentAdded, null, null),
        });
        await Assert.That(created.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(1);
        await Assert.That(changed.Select(r => (r.Field!.Name, r.BoxedBefore, r.BoxedAfter))).IsEquivalentTo(
            [("At.Y", (object?)2f, (object?)9f), ("Mood", (byte)4, (byte)5)]);
        await Assert.That(destroyed.Select(r => (r.Kind, r.Field?.Name, r.BoxedBefore))).IsEquivalentTo(new (MutationKind, string?, object?)[]
        {
            (MutationKind.ComponentRemoved, "At.X", 1f),
            (MutationKind.ComponentRemoved, "At.Y", 9f),
            (MutationKind.ComponentRemoved, "Energy", 3d),
            (MutationKind.ComponentRemoved, "Mood", (byte)5),
            (MutationKind.ComponentRemoved, null, null),
            (MutationKind.EntityDestroyed, null, null),
        });
        await Assert.That(destroyed[^1].Kind).IsEqualTo(MutationKind.EntityDestroyed);
        await Assert.That(destroyed.All(r => r.Subject == id && r.At.Ticks == 3 && r.Origin == "setup")).IsTrue();
    }

    [Test]
    public async Task ImmediateMembershipChangesAreCommitsOfTheirOwn()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        numbers.Require("positive", static (in int v) => v > 0);
        var id = world.Setup(s => s.CreateEntity());
        using var evidence = world.Subscribe(new MutationFilter());
        var structural = Operation.Define<Unit, (WriteStatus, WriteStatus, WriteStatus, EntityId, bool)>("structural", (context, _) =>
        {
            var writer = context.Write(numbers);
            var refused = writer.Add(id, -1);
            var added = writer.Add(id, 3);
            var removed = writer.Remove(id);
            var made = context.CreateEntity();
            return (refused, added, removed, made, context.DestroyEntity(made));
        });

        var (refused, added, removed, made, destroyed) = world.Execute(structural, default);

        await Assert.That((refused, added, removed, destroyed)).IsEqualTo((WriteStatus.Rejected, WriteStatus.Committed, WriteStatus.Committed, true));
        var records = evidence.Drain();
        await Assert.That(records.Select(r => r.Kind)).IsEquivalentTo(
            [MutationKind.ComponentAdded, MutationKind.ComponentRemoved, MutationKind.EntityCreated, MutationKind.EntityDestroyed]);
        await Assert.That(records.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(4);
    }

    [Test]
    public async Task FiltersSelectBySubjectFieldOriginCorrelationAndInterval()
    {
        var t = new TradeWorld(sellerApples: 100, buyerCredits: 100);
        var credits = t.Inventories.Field("Credits");
        using var narrow = t.World.Subscribe(new MutationFilter
        {
            Fields = [credits],
            Subjects = [t.Buyer],
            Origin = "exchange",
            Correlation = 2,
            From = new SimulationInstant(20),
            To = new SimulationInstant(30),
        });

        foreach (var (tick, correlation) in new[] { (10, 2), (20, 2), (25, 1), (30, 2), (31, 2) })
        {
            t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits, ExecutionStamp.AtTick(tick, correlation));
        }

        t.World.Setup(s => s.Write(t.Inventories).Set(t.Buyer, new Inventory(0, 0)), ExecutionStamp.AtTick(25, 2));

        var records = narrow.Drain();
        await Assert.That(records.Select(r => (r.At.Ticks, r.Before<int>(), r.After<int>()))).IsEquivalentTo([(20L, 98, 96), (30L, 94, 92)]);
    }

    [Test]
    public async Task FilteredRetentionIsCompleteUnderConcurrentLoad()
    {
        const int Entities = 4000;
        const int Parts = 4;
        const int Rounds = 25;
        var world = new SimulationWorld();
        var bodies = world.RegisterComponent<Body>("body");
        var ids = world.Setup(s =>
        {
            var created = new EntityId[Entities];
            for (var i = 0; i < Entities; i++)
            {
                created[i] = s.CreateEntity();
                s.Write(bodies).Add(created[i], default);
            }

            return created;
        });
        var energy = bodies.Field("Energy");
        using var evidence = world.Subscribe(new MutationFilter { Fields = [energy] });
        var tick = KeyRange.Partition(world.EntityKeyBound, Parts)
            .Select((range, i) => Operation.Define<Unit, int>($"tick{i}", AccessSet.Of(Access.Write(bodies, range)), (context, _) =>
                context.Write(bodies).Update(0, static (EntityId _, ref Body body, int _) =>
                    body = body with { Energy = body.Energy + 1, Mood = (byte)(body.Mood + 1) })))
            .ToArray();
        using var batch = new ExecutionBatch();
        foreach (var operation in tick)
        {
            batch.Add(operation, default);
        }

        for (var round = 0; round < Rounds; round++)
        {
            world.Run(batch).ThrowIfFailed();
        }

        var records = evidence.Drain();
        await Assert.That(records.Length).IsEqualTo(Entities * Rounds);
        await Assert.That(records.All(r => ReferenceEquals(r.Field, energy) && r.After<double>() == r.Before<double>() + 1)).IsTrue();
        await Assert.That(records.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(records.Length);

        // Per address, retention order is revision order without gaps.
        var streams = records.GroupBy(r => r.Key).ToArray();
        await Assert.That(streams.Length).IsEqualTo(Entities);
        await Assert.That(streams.All(s => s.Select(r => r.StreamRevision).SequenceEqual(Enumerable.Range(2, Rounds).Select(i => (long)i)))).IsTrue();
        var finished = world.Setup(s =>
        {
            var all = true;
            foreach (var id in ids)
            {
                all &= s.Read(bodies).Get(id).Energy == Rounds;
            }

            return all;
        });
        await Assert.That(finished).IsTrue();
    }

    [Test]
    public async Task AFailingBulkPassKeepsEvidenceAndValuesInStep()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var ids = world.Setup(s =>
        {
            var created = new EntityId[1000];
            for (var i = 0; i < created.Length; i++)
            {
                created[i] = s.CreateEntity();
                s.Write(numbers).Add(created[i], 0);
            }

            return created;
        });
        numbers.Require("below two", static (in int v) => v < 3);
        world.Setup(s => s.Write(numbers).Set(ids[700], 2));
        using var evidence = world.Subscribe(new MutationFilter());
        var bump = Operation.Define<int, int>("bump", AccessSet.Of(Access.Write(numbers)), (context, failAt) =>
            context.Write(numbers).Update(failAt, static (EntityId id, ref int value, int stop) =>
                value = id.Index == stop ? throw new InvalidDataException() : value + 1));

        // Once by an exception of the body, once by the invariant: both part way through a delivery chunk.
        await Assert.That(() => world.Execute(bump, 400)).Throws<InvalidDataException>();
        var first = evidence.Drain();
        await Assert.That(Wait.CodeOf(() => world.Execute(bump, -1))).IsEqualTo("invariant.violated");
        var second = evidence.Drain();

        await Assert.That(first.Select(r => r.Key)).IsEquivalentTo(Enumerable.Range(0, 400));
        await Assert.That(first.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(400);
        await Assert.That(second.Select(r => r.Key).SequenceEqual(Enumerable.Range(0, 700))).IsTrue();
        await Assert.That(second.All(r => r.Before<int>() == (r.Key < 400 ? 1 : 0) && r.After<int>() == r.Before<int>() + 1)).IsTrue();

        // What was reported is what the world holds; nothing past the failure changed.
        var values = world.Setup(s =>
        {
            var read = new int[ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                read[i] = s.Read(numbers).Get(ids[i]);
            }

            return read;
        });
        await Assert.That(values.Select((v, i) => v == (i < 400 ? 2 : i < 700 ? 1 : i == 700 ? 2 : 0)).All(ok => ok)).IsTrue();
    }

    [Test]
    public async Task DelayedDispatchKeepsStreamOrderAndHoldsNoClaims()
    {
        var t = new TradeWorld();
        using var firstDelivery = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var delivered = new List<int>();
        using var evidence = t.World.Subscribe(new MutationFilter { Stores = [t.Stats] }, records =>
        {
            firstDelivery.Set();
            Wait.For(release);
            foreach (var record in records.Span)
            {
                delivered.Add(record.After<int>());
            }
        });
        var set = Operation.Define<int, WriteStatus>("set", AccessSet.Of(Access.Write(t.Stats)), (context, value) =>
            context.Write(t.Stats).Set(t.Seller, new TradeStats(value)));

        var slow = Wait.Start(() => t.World.Execute(set, 1));
        Wait.For(firstDelivery);

        // The observer is stalled; the same store can still be written and read.
        t.World.Execute(set, 2);
        t.World.Execute(set, 3);
        await Assert.That(t.Read().Count).IsEqualTo(3);
        await Assert.That(evidence.Count).IsEqualTo(3);
        await Assert.That(delivered).IsEmpty();

        release.Set();
        Wait.For(slow);
        await Assert.That(delivered).IsEquivalentTo([1, 2, 3]);
        await Assert.That(delivered.SequenceEqual([1, 2, 3])).IsTrue();
    }

    [Test]
    public async Task ObserversCannotWriteReenterOrChangeOutcomes()
    {
        var observed = new TradeWorld();
        var silent = new TradeWorld();
        var codes = new List<string>();
        using var evidence = observed.World.Subscribe(new MutationFilter(), _ =>
        {
            codes.Add(Wait.CodeOf(() => observed.World.Execute(observed.Exchange, observed.ThreeApplesForTwoCredits)));
            codes.Add(Wait.CodeOf(() => observed.World.Setup(s => s.CreateEntity())));
            codes.Add(Wait.CodeOf(() => observed.World.Subscribe(new MutationFilter())));
            throw new InvalidDataException("observer bug");
        });

        var a = observed.World.Execute(observed.Exchange, observed.ThreeApplesForTwoCredits);
        var b = silent.World.Execute(silent.Exchange, silent.ThreeApplesForTwoCredits);

        await Assert.That(a.Status).IsEqualTo(b.Status);
        await Assert.That(observed.Read()).IsEqualTo(silent.Read());
        await Assert.That(codes).IsEquivalentTo(["operation.reentrant", "operation.reentrant", "operation.reentrant"]);
        await Assert.That(evidence.CallbackFaultCount).IsEqualTo(1);
        await Assert.That(evidence.CallbackFaults.Single()).IsTypeOf<InvalidDataException>();
        await Assert.That(evidence.Count).IsEqualTo(5);
    }

    [Test]
    public async Task SubscriptionLifetimeBeginsAndEndsAtOperationBoundaries()
    {
        var t = new TradeWorld(sellerApples: 100, buyerCredits: 100);
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        t.BetweenWrites = () =>
        {
            inside.Set();
            Wait.For(release);
        };
        var trade = Wait.Start(() => t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits));
        Wait.For(inside);
        MutationSubscription? late = null;
        var subscribe = Wait.Start(() => late = t.World.Subscribe(new MutationFilter()));
        Wait.Until(() => t.World.Admission.Waiting == 1);
        await Assert.That(subscribe.IsCompleted).IsFalse();
        release.Set();
        Wait.For(trade);
        Wait.For(subscribe);
        t.BetweenWrites = null;

        await Assert.That(late!.Count).IsEqualTo(0);
        t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);
        late.Dispose();
        t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);
        await Assert.That(late.Count).IsEqualTo(5);
        late.Dispose();

        // A callback may end its own subscription.
        var calls = 0;
        MutationSubscription? once = null;
        once = t.World.Subscribe(new MutationFilter(), _ =>
        {
            calls++;
            once!.Dispose();
        });
        t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);
        t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(once.IsDisposed).IsTrue();
    }

    [Test]
    public async Task RetentionSpansBuffersWithoutLossAndExportsOnDemand()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(numbers).Add(e, 0);
            return e;
        });
        using var evidence = world.Subscribe(new MutationFilter());
        var count = Operation.Define<int, Unit>("count", AccessSet.Of(Access.Write(numbers)), (context, to) =>
        {
            for (var i = 1; i <= to; i++)
            {
                context.Write(numbers).Set(id, i);
            }

            return default;
        });
        world.Execute(count, 2000, ExecutionStamp.AtTick(7, 3));

        var records = evidence.Snapshot();
        await Assert.That(records.Select(r => r.After<int>()).SequenceEqual(Enumerable.Range(1, 2000))).IsTrue();
        using var stream = new MemoryStream();
        MutationExport.WriteJson(stream, records.Take(2));
        using var json = JsonDocument.Parse(stream.ToArray());
        var second = json.RootElement[1];
        await Assert.That((second.GetProperty("kind").GetString(), second.GetProperty("store").GetString(), second.GetProperty("field").GetString()))
            .IsEqualTo(("Changed", "number", "Value"));
        await Assert.That((second.GetProperty("before").GetInt32(), second.GetProperty("after").GetInt32(), second.GetProperty("at").GetInt32(), second.GetProperty("origin").GetString()))
            .IsEqualTo((1, 2, 7, "count"));
    }

    private readonly record struct Tag;
}
