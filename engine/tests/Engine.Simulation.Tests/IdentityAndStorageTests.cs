using System.Runtime.InteropServices;

namespace Engine.Simulation.Tests;

public sealed class IdentityAndStorageTests
{
    [Test]
    public async Task ReusedSlotNeverAliasesADeletedEntity()
    {
        var world = new SimulationWorld();
        var positions = world.RegisterComponent<Position>("position");
        var first = world.Setup(s =>
        {
            var id = s.CreateEntity();
            s.Write(positions).Add(id, new Position(1, 2));
            return id;
        });
        var second = world.Setup(s =>
        {
            s.DestroyEntity(first);
            var id = s.CreateEntity();
            s.Write(positions).Add(id, new Position(3, 4));
            return id;
        });

        await Assert.That(second.Index).IsEqualTo(first.Index);
        await Assert.That(second).IsNotEqualTo(first);
        var observed = world.Setup(s => (
            OldAlive: s.IsAlive(first),
            OldHas: s.Read(positions).Has(first),
            New: s.Read(positions).Get(second)));
        await Assert.That(observed).IsEqualTo((false, false, new Position(3, 4)));
        await Assert.That(Wait.CodeOf(() => world.Setup(s => s.Write(positions).Set(first, default)))).IsEqualTo("entity.stale");
        await Assert.That(Wait.CodeOf(() => world.Setup(s => s.Read(positions).Get(first)))).IsEqualTo("entity.stale");
    }

    [Test]
    public async Task RemovalHooksSeeTheEntityBeforeItsMembershipsGoAndAThrowingOnePoisons()
    {
        var world = new SimulationWorld();
        var positions = world.RegisterComponent<Position>("position");
        var seen = new List<(EntityId Id, bool Had)>();
        var fail = false;
        world.BeforeEntityRemoval((context, id) =>
        {
            seen.Add((id, context.Read(positions).Has(id)));
            if (fail)
            {
                throw new InvalidOperationException("hook");
            }
        });
        var (a, b) = world.Setup(s =>
        {
            var (a, b) = (s.CreateEntity(), s.CreateEntity());
            s.Write(positions).Add(a, new Position(1, 2));
            s.Write(positions).Add(b, new Position(3, 4));
            return (a, b);
        });

        world.Setup(s => s.DestroyEntity(a));
        await Assert.That(seen).IsEquivalentTo(new[] { (a, true) });

        fail = true;
        await Assert.That(() => world.Setup(s => s.DestroyEntity(b))).Throws<Exception>();
        await Assert.That(world.Setup(s => (s.IsAlive(b), s.Read(positions).Has(b)))).IsEqualTo((true, true));
    }

    [Test]
    public async Task AbsentAttributesAndForeignIdsAreExplicit()
    {
        var world = new SimulationWorld();
        var other = new SimulationWorld();
        var positions = world.RegisterComponent<Position>("position");
        var id = world.Setup(s => s.CreateEntity());
        var foreign = other.Setup(s => s.CreateEntity());

        await Assert.That(foreign.Index).IsEqualTo(id.Index);
        await Assert.That(world.Setup(s => s.IsAlive(foreign))).IsFalse();
        await Assert.That(world.Setup(s => s.IsAlive(default))).IsFalse();
        await Assert.That(world.Setup(s => s.Read(positions).TryGet(id, out _))).IsFalse();
        await Assert.That(world.Setup(s => s.Write(positions).Remove(id))).IsEqualTo(WriteStatus.NoChange);
        await Assert.That(Wait.CodeOf(() => world.Setup(s => s.Write(positions).Set(id, default)))).IsEqualTo("component.missing");
        await Assert.That(Wait.CodeOf(() => other.Setup(s => s.Read(positions).Has(foreign)))).IsEqualTo("world.mismatch");
        world.Setup(s => s.Write(positions).Add(id, default));
        await Assert.That(Wait.CodeOf(() => world.Setup(s => s.Write(positions).Add(id, default)))).IsEqualTo("component.exists");
    }

    [Test]
    public async Task SparseSetKeepsValuesWithTheirOwnersThroughChurn()
    {
        var world = new SimulationWorld();
        var values = world.RegisterComponent<int>("number");
        var expected = new Dictionary<EntityId, int>();
        var random = new Random(56);
        for (var round = 0; round < 40; round++)
        {
            world.Setup(s =>
            {
                for (var i = 0; i < 25; i++)
                {
                    var id = s.CreateEntity();
                    var value = random.Next();
                    if (i % 3 != 0)
                    {
                        s.Write(values).Add(id, value);
                        expected.Add(id, value);
                    }
                }

                foreach (var id in expected.Keys.Where(_ => random.Next(4) == 0).ToArray())
                {
                    if (random.Next(2) == 0)
                    {
                        s.DestroyEntity(id);
                    }
                    else
                    {
                        s.Write(values).Remove(id);
                    }

                    expected.Remove(id);
                }

                return 0;
            });
        }

        var actual = world.Setup(s =>
        {
            var reader = s.Read(values);
            var found = new Dictionary<EntityId, int>();
            foreach (var id in reader)
            {
                found.Add(id, reader.Get(id));
            }

            return found;
        });

        // The range walk goes through the sparse index rather than storage order and must agree.
        var ranged = world.Execute(
            Operation.Define<Unit, List<EntityId>>(
                "ranged",
                AccessSet.Of(Access.Read(values, new KeyRange(0, 100)), Access.Read(values, new KeyRange(200, int.MaxValue))),
                (context, _) =>
                {
                    var found = new List<EntityId>();
                    foreach (var id in context.Read(values))
                    {
                        found.Add(id);
                    }

                    return found;
                }),
            default);

        await Assert.That(actual.Count).IsEqualTo(expected.Count);
        await Assert.That(expected.All(pair => actual.TryGetValue(pair.Key, out var v) && v == pair.Value)).IsTrue();
        await Assert.That(ranged).IsEquivalentTo(expected.Keys.Where(id => id.Index is < 100 or >= 200));
    }

    [Test]
    public async Task RejectedScopeRestoresLifecycleAndMembershipWithoutReissuingIds()
    {
        var world = new SimulationWorld();
        var values = world.RegisterComponent<int>("number");
        var (kept, other) = world.Setup(s =>
        {
            var a = s.CreateEntity();
            var b = s.CreateEntity();
            s.Write(values).Add(a, 1);
            s.Write(values).Add(b, 2);
            return (a, b);
        });
        using var evidence = world.Subscribe(new MutationFilter());
        var escaped = new List<EntityId>();
        var result = world.Execute(
            Operation.Define<Unit, CommitResult>("churn", (context, _) => context.Atomic(escaped, (tx, ids) =>
            {
                tx.DestroyEntity(kept);
                var reused = tx.CreateEntity();
                tx.Write(values).Add(reused, 9);
                var fresh = tx.CreateEntity();
                tx.Write(values).Add(fresh, 10);
                tx.Write(values).Remove(other);
                ids.Add(reused);
                ids.Add(fresh);
                return Decision.Reject("no");
            })),
            default);

        await Assert.That(result.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(evidence.Count).IsEqualTo(0);
        var state = world.Setup(s => (s.IsAlive(kept), s.Read(values).Get(kept), s.Read(values).Get(other), s.IsAlive(escaped[0]), s.IsAlive(escaped[1])));
        await Assert.That(state).IsEqualTo((true, 1, 2, false, false));
        await Assert.That(world.EntityCount).IsEqualTo(2);

        // Free the revived slot and allocate more: no new id may equal one that escaped the rejected scope.
        var later = world.Setup(s =>
        {
            s.DestroyEntity(kept);
            return new[] { s.CreateEntity(), s.CreateEntity(), s.CreateEntity(), s.CreateEntity() };
        });
        await Assert.That(later.Intersect([.. escaped, kept])).IsEmpty();
    }

    [Test]
    public async Task EntitiesAndTagsThatNetToNothingLeaveNoEvidence()
    {
        var world = new SimulationWorld();
        var tags = world.RegisterComponent<Marker>("marker");
        var tagged = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(tags).Add(e, default);
            return e;
        });
        using var evidence = world.Subscribe(new MutationFilter());
        var transient = Operation.Define<Unit, CommitResult>("transient", (context, _) => context.Atomic(tagged, (tx, existing) =>
        {
            for (var i = 0; i < 20_000; i++)
            {
                var e = tx.CreateEntity();
                tx.Write(tags).Add(e, default);
                tx.DestroyEntity(e);
            }

            var dirty = default(Marker);
            MemoryMarshal.AsBytes(new Span<Marker>(ref dirty))[0] = 0xAB; // A tag is all padding.
            tx.Write(tags).Set(existing, dirty);
            return Decision.Commit;
        }));

        var result = world.Execute(transient, default);

        await Assert.That(result.Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(evidence.Count).IsEqualTo(0);
        await Assert.That(world.EntityCount).IsEqualTo(1);
    }

    [Test]
    public async Task ReadValuesAreDetachedCopies()
    {
        var world = new SimulationWorld();
        var bodies = world.RegisterComponent<Body>("body");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(bodies).Add(e, new Body(new Position(1, 1), 10, 1));
            return e;
        });
        var before = world.Setup(s => s.Read(bodies).Get(id));
        var changedCopy = before with { Energy = -1 };
        world.Setup(s => s.Write(bodies).Set(id, before with { Mood = 7 }));

        await Assert.That(changedCopy.Energy).IsEqualTo(-1);
        await Assert.That(before.Mood).IsEqualTo((byte)1);
        await Assert.That(world.Setup(s => s.Read(bodies).Get(id))).IsEqualTo(new Body(new Position(1, 1), 10, 7));
    }

    [Test]
    public async Task SchemaCoversEveryFieldAndRefusesShapesItCannotDescribe()
    {
        var world = new SimulationWorld();
        var bodies = world.RegisterComponent<Body>("body");
        var hidden = world.RegisterComponent<Hidden>("hidden");

        await Assert.That(bodies.Fields.Select(f => f.Name)).IsEquivalentTo(["At.X", "At.Y", "Energy", "Mood"]);
        await Assert.That(hidden.Fields.Select(f => f.Name)).IsEquivalentTo(["Shown", "_secret"]);
        await Assert.That(Wait.CodeOf(() => world.RegisterComponent<Pointer>("pointer"))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterComponent<Union>("union"))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterComponent<IntPtr>("handle"))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterComponent<Buffer>("buffer"))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterComponent<int>("body"))).IsEqualTo("store.duplicate");

        // A private field change is authoritative and therefore visible.
        using var evidence = world.Subscribe(new MutationFilter { Stores = [hidden] });
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(hidden).Add(e, new Hidden(1, 2));
            return e;
        });
        evidence.Clear();
        world.Setup(s => s.Write(hidden).Set(id, new Hidden(1, 3)));
        var record = evidence.Drain().Single();
        await Assert.That((record.Field!.Name, record.Before<int>(), record.After<int>())).IsEqualTo(("_secret", 2, 3));
        await Assert.That(Wait.CodeOf(() => record.After<long>())).IsEqualTo("evidence.type");
    }

    [Test]
    public async Task PaddingIsIgnoredAndFieldEqualityIsBitwise()
    {
        var world = new SimulationWorld();
        var floats = world.RegisterComponent<float>("f");
        var id = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(floats).Add(e, float.NaN);
            return e;
        });

        await Assert.That(world.Setup(s => s.Write(floats).Set(id, float.NaN))).IsEqualTo(WriteStatus.NoChange);
        await Assert.That(world.Setup(s => s.Write(floats).Set(id, 0f))).IsEqualTo(WriteStatus.Staged);
        await Assert.That(world.Setup(s => s.Write(floats).Set(id, -0f))).IsEqualTo(WriteStatus.Staged);

        var padded = world.RegisterComponent<Padded>("padded");
        var other = world.Setup(s =>
        {
            var e = s.CreateEntity();
            s.Write(padded).Add(e, default);
            return e;
        });
        var dirty = default(Padded);
        MemoryMarshal.AsBytes(new Span<Padded>(ref dirty))[1] = 0xAB; // A padding byte.
        await Assert.That(world.Setup(s => s.Write(padded).Set(other, dirty))).IsEqualTo(WriteStatus.NoChange);
    }

    [Test]
    public async Task SpecializedStoresHaveTheirOwnAddressesAndInvariants()
    {
        var world = new SimulationWorld();
        var layout = new LedgerLayout(3, 4);
        var stock = world.RegisterStore("stock", layout, 5);
        var crops = world.RegisterStore("crops", new GridLayout(8, 4), new Crop(0, 0));
        stock.Require("stock is not negative", static (in int quantity) => quantity >= 0);
        using var evidence = world.Subscribe(new MutationFilter { Stores = [stock, crops] });
        var grow = Operation.Define<Unit, int>(
            "grow",
            AccessSet.Of(Access.Write(crops, ((GridLayout)crops.Layout).Rows(1, 3))),
            (context, _) => context.Write(crops).Update(1, static (CellAddress cell, ref Crop crop, int by) =>
                crop = crop with { Stage = (byte)(crop.Stage + by) }));

        await Assert.That(world.Execute(grow, default, ExecutionStamp.AtTick(4))).IsEqualTo(16);
        await Assert.That(evidence.Count).IsEqualTo(16);
        await Assert.That(evidence.Drain().All(r => r.Subject.IsNone && crops.Layout.AddressOf(r.Key).Y is 1 or 2 && r.Field!.Name == "Stage")).IsTrue();

        var take = Operation.Define<int, WriteStatus>(
            "take",
            AccessSet.Of(Access.Write(stock, layout.Holder(1))),
            (context, amount) =>
            {
                var cells = context.Write(stock);
                var address = new StockAddress(1, 2);
                return cells.Set(address, cells.Get(address) - amount);
            });
        await Assert.That(world.Execute(take, 4)).IsEqualTo(WriteStatus.Committed);
        using var outcomes = world.Subscribe(new MutationFilter { Outcomes = true, Stores = [] });
        await Assert.That(world.Execute(take, 4)).IsEqualTo(WriteStatus.Rejected);
        await Assert.That(outcomes.Drain().Select(r => (r.Kind, r.Reason))).IsEquivalentTo(new (MutationKind, string?)[] { (MutationKind.Rejected, "stock: stock is not negative") });
        var record = evidence.Drain().Single();
        await Assert.That((layout.AddressOf(record.Key), record.Before<int>(), record.After<int>())).IsEqualTo((new StockAddress(1, 2), 5, 1));
        await Assert.That(Wait.CodeOf(() => world.Setup(s => s.Read(stock).Get(new StockAddress(3, 0))))).IsEqualTo("address.invalid");
        await Assert.That(Wait.CodeOf(() => stock.Require("too strict", static (in int quantity) => quantity > 4))).IsEqualTo("invariant.violated");
    }

    [Test]
    public async Task InvalidSetupRejectsTheWholeArrangement()
    {
        var world = new SimulationWorld();
        var values = world.RegisterComponent<int>("number");
        values.Require("positive", static (in int v) => v > 0);

        var code = Wait.CodeOf(() => world.Setup(s =>
        {
            s.Write(values).Add(s.CreateEntity(), 1);
            s.Write(values).Add(s.CreateEntity(), -1);
            return 0;
        }));

        await Assert.That(code).IsEqualTo("setup.rejected");
        await Assert.That(world.EntityCount).IsEqualTo(0);
    }

    private readonly record struct Marker;

    private readonly record struct Crop(byte Stage, ushort Water);

    private struct Hidden(int shown, int secret)
    {
        public int Shown { get; } = shown;

#pragma warning disable IDE0052 // Read by the schema.
        private readonly int _secret = secret;
#pragma warning restore IDE0052
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Padded
    {
        public byte A;
        public int B;
    }

    private struct Pointer
    {
#pragma warning disable CS0649
        public IntPtr Handle;
#pragma warning restore CS0649
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Union
    {
#pragma warning disable CS0649
        [FieldOffset(0)]
        public int A;
        [FieldOffset(0)]
        public float B;
#pragma warning restore CS0649
    }

    private unsafe struct Buffer
    {
#pragma warning disable CS0649
        public fixed byte Bytes[4];
#pragma warning restore CS0649
    }
}
