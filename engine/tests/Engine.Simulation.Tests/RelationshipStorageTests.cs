using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation.Tests;

public sealed class RelationshipStorageTests
{
    private readonly record struct Padded(byte Kind, long Number);

    private readonly record struct Wide(long A, long B, long C);

    private readonly record struct Native(IntPtr Address);

    [Test]
    public async Task DirectedSelfAndSparsePairsAreSeparate()
    {
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<long, long, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);

        var result = world.Setup(context =>
        {
            var links = context.Write(store);
            links.Add(1, 2, 12);
            links.Add(2, 1, 21);
            links.Add(1, 1, 11);
            links.Add(long.MinValue, long.MaxValue, 7);
            var self = links.From(1).Count + links.To(1).Count;
            return (links.Get(1, 2), links.Get(2, 1), links.Get(1, 1), links.Get(long.MinValue, long.MaxValue), self,
                links.Contains(long.MaxValue, long.MinValue), links.From(99).Count, links.Count);
        });

        await Assert.That(result).IsEqualTo((12, 21, 11, 7, 4, false, 0, 4));
        await Assert.That(Wait.CodeOf(() => world.Setup(context => context.Write(store).Add(1, 2, 0)))).IsEqualTo("relationship.exists");
        await Assert.That(Wait.CodeOf(() => world.Setup(context => context.Write(store).Set(9, 9, 0)))).IsEqualTo("relationship.missing");
        await Assert.That(Wait.CodeOf(() => world.Setup(context => context.Read(store).Get(9, 9)))).IsEqualTo("relationship.missing");
        await Assert.That(world.Setup(context => context.Write(store).Remove(9, 9))).IsEqualTo(WriteStatus.NoChange);
    }

    [Test]
    public async Task EndpointEqualityIsTypedAndIgnoresPadding()
    {
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<Padded, int, Padded>("padded", EndpointPolicy.Domain, EndpointPolicy.Domain);
        using var evidence = world.Subscribe(new MutationFilter { Sources = EndpointSet.Of(Dirty(0xAA)) });
        world.Setup(context => context.Write(store).Add(Dirty(0x11), 1, Dirty(0x22)));
        evidence.Clear();

        var result = world.Setup(context =>
        {
            var links = context.Write(store);
            return (links.Contains(Dirty(0x33), 1), links.Set(Dirty(0x44), 1, Dirty(0x55)));
        });

        await Assert.That(result).IsEqualTo((true, WriteStatus.NoChange));
        await Assert.That(evidence.Count).IsEqualTo(0);
        await Assert.That(Wait.CodeOf(() => world.Setup(c => c.Write(store).Add(Dirty(0x66), 1, default)))).IsEqualTo("relationship.exists");

        static Padded Dirty(byte fill)
        {
            var value = default(Padded);
            MemoryMarshal.AsBytes(new Span<Padded>(ref value)).Fill(fill);
            Unsafe.AsRef(in value) = default;
            MemoryMarshal.AsBytes(new Span<Padded>(ref value)).Fill(fill);
            return value with { Kind = 3, Number = 5 };
        }
    }

    [Test]
    public async Task UnsupportedShapesAndPoliciesAreRefusedAtRegistration()
    {
        var world = new SimulationWorld();
        const EndpointPolicy domain = EndpointPolicy.Domain;

        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<Wide, int, int>("a", domain, domain))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<int, Native, int>("b", domain, domain))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<int, int, Native>("c", domain, domain))).IsEqualTo("schema.unsupported");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<EntityId, int, int>("d", domain, domain))).IsEqualTo("relationship.policy");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<int, int, int>("e", EndpointPolicy.Live, domain))).IsEqualTo("relationship.policy");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<ItemId, int, int>("f", domain, EndpointPolicy.Historical))).IsEqualTo("relationship.policy");
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<int, int, int>("g", (EndpointPolicy)9, domain))).IsEqualTo("relationship.policy");

        // Nothing was half registered: the names are free.
        world.RegisterRelationship<int, int, int>("a", domain, domain);
        await Assert.That(Wait.CodeOf(() => world.RegisterRelationship<int, int, int>("a", domain, domain))).IsEqualTo("store.duplicate");
    }

    [Test]
    public async Task AdjacencyAndFullEnumerationAllowValueWritesButNotMembershipChanges()
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        t.Atomically(context =>
        {
            context.Write(t.Knows).Add(a, b, new Bond(1, 0));
            context.Write(t.Knows).Add(a, c, new Bond(1, 0));
        });

        t.Do(context =>
        {
            var knows = context.Write(t.Knows);
            foreach (var pair in knows.From(a))
            {
                knows.Set(pair.Source, pair.Target, new Bond(2, 0));
            }
        });
        await Assert.That(t.Do(context => context.Read(t.Knows).Get(a, c).Strength)).IsEqualTo(2);

        await Assert.That(Wait.CodeOf(() => t.Do(context =>
        {
            foreach (var pair in context.Write(t.Knows))
            {
                context.Write(t.Knows).Remove(pair.Source, pair.Target);
            }
        }))).IsEqualTo("enumeration.modified");
        // The removal before the failure was a commit of its own.
        t.Atomically(context =>
        {
            context.Write(t.Knows).Remove(a, b);
            context.Write(t.Knows).Add(a, b, new Bond(2, 0));
        });
        await Assert.That(Wait.CodeOf(() => t.Do(context =>
        {
            foreach (var pair in context.Write(t.Knows).To(b))
            {
                context.Write(t.Knows).Add(c, b, default);
            }
        }))).IsEqualTo("enumeration.modified");
    }

    [Test]
    public async Task AnAdjacencyListObtainedBeforeAMembershipChangeCannotBeEnumerated()
    {
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<int, int, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);

        await Assert.That(Wait.CodeOf(() => world.Setup(context =>
        {
            var links = context.Write(store);
            links.Add(1, 2, 0);
            var list = links.From(1);
            links.Remove(1, 2);
            foreach (var pair in list)
            {
            }

            return 0;
        }))).IsEqualTo("enumeration.modified");
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task MixedChangesMatchADictionaryOracleAndItsNetDifferences(int seed)
    {
        const int Endpoints = 12;
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<int, int, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);
        store.Require("not negative", static (in int v) => v >= 0);
        var oracle = new Dictionary<(int, int), (int Value, long Incarnation, long Revision)>();
        var random = new Random(seed);
        using var evidence = world.Subscribe(new MutationFilter { Stores = [store] });
        var mismatches = new List<string>();
        var highest = 0L;

        for (var round = 0; round < 600; round++)
        {
            var steps = new List<(int Kind, int Source, int Target, int Value)>();
            for (var i = random.Next(1, 9); i > 0; i--)
            {
                // Sparse keys, a skewed hub and self pairs.
                var source = random.Next(3) == 0 ? 0 : random.Next(Endpoints) * 1_000_003;
                var target = random.Next(Endpoints) * 1_000_003;
                steps.Add((random.Next(3), source, target, random.Next(3)));
            }

            var ending = random.Next(8); // 0 rejects, 1 throws, 2 violates the invariant.
            var staged = new Dictionary<(int, int), int>();
            foreach (var (key, record) in oracle)
            {
                staged[key] = record.Value;
            }

            var apply = Operation.Define<Unit, CommitResult>("apply", AccessSet.Of(Access.Structure(store)), (context, _) =>
                context.Atomic(0, (tx, _) =>
                {
                    var links = tx.Write(store);
                    foreach (var (kind, source, target, value) in steps)
                    {
                        var key = (source, target);
                        if (kind == 0 || !staged.ContainsKey(key))
                        {
                            if (staged.Remove(key))
                            {
                                links.Remove(source, target);
                            }
                            else
                            {
                                links.Add(source, target, value);
                                staged[key] = value;
                            }
                        }
                        else
                        {
                            links.Set(source, target, value);
                            staged[key] = value;
                        }

                        if (links.Contains(source, target) != staged.ContainsKey(key) || links.Count != staged.Count)
                        {
                            mismatches.Add($"round {round}: staged read of {key}");
                        }
                    }

                    if (ending == 2)
                    {
                        links.Add(-1, -round - 1, -1);
                    }

                    if (ending == 1)
                    {
                        throw new InvalidOperationException("abandon");
                    }

                    return ending == 0 ? Decision.Reject("no") : Decision.Commit;
                }));

            var status = CommitStatus.Rejected;
            try
            {
                status = world.Execute(apply, default).Status;
            }
            catch (InvalidOperationException) when (ending == 1)
            {
            }

            var records = evidence.Drain();
            var expected = new List<string>();
            if (ending > 2)
            {
                foreach (var key in oracle.Keys.Union(staged.Keys).ToArray())
                {
                    var had = oracle.TryGetValue(key, out var before);
                    var has = staged.TryGetValue(key, out var after);
                    if (had && !has)
                    {
                        expected.Add($"RelationshipRemoved {key} {before.Value} - #{before.Incarnation} r{before.Revision + 1}");
                        oracle.Remove(key);
                    }
                    else if (has && !had)
                    {
                        // Incarnations are consumed by rolled back and net-empty additions too, so only their order is known.
                        var incarnation = records.FirstOrDefault(r => (r.Source<int>(), r.Target<int>()) == key).Incarnation;
                        expected.Add($"RelationshipAdded {key} - {after} #{incarnation} r1");
                        oracle[key] = (after, incarnation, 1);
                        if (incarnation <= highest)
                        {
                            mismatches.Add($"round {round}: incarnation {incarnation} reused");
                        }
                    }
                    else if (had && before.Value != after)
                    {
                        expected.Add($"Changed {key} {before.Value} {after} #{before.Incarnation} r{before.Revision + 1}");
                        oracle[key] = (after, before.Incarnation, before.Revision + 1);
                    }
                }

                highest = Math.Max(highest, oracle.Values.Select(v => v.Incarnation).DefaultIfEmpty().Max());
            }
            else if (status != CommitStatus.Rejected)
            {
                mismatches.Add($"round {round}: {status} instead of a rollback");
            }

            var actual = records.Select(r =>
                $"{r.Kind} {(r.Source<int>(), r.Target<int>())} {(r.HasBefore ? r.Before<int>().ToString() : "-")} " +
                $"{(r.HasAfter ? r.After<int>().ToString() : "-")} #{r.Incarnation} r{r.StreamRevision}");
            if (!actual.Order().SequenceEqual(expected.Order()))
            {
                mismatches.Add($"round {round}: evidence [{string.Join("; ", actual)}] expected [{string.Join("; ", expected)}]");
            }

            Compare(world, store, oracle, round, mismatches);
        }

        await Assert.That(mismatches.Take(5)).IsEmpty();
        await Assert.That(highest).IsGreaterThan(100L);
    }

    private static void Compare(
        SimulationWorld world,
        RelationshipStore<int, int, int> store,
        Dictionary<(int, int), (int Value, long Incarnation, long Revision)> oracle,
        int round,
        List<string> mismatches)
    {
        var read = Operation.Define<Unit, Unit>("read", AccessSet.Of(Access.Read(store)), (context, _) =>
        {
            var links = context.Read(store);
            var expected = oracle.Select(p => (p.Key.Item1, p.Key.Item2, p.Value.Value)).Order().ToArray();
            var all = new List<(int, int, int)>();
            foreach (var pair in links)
            {
                all.Add((pair.Source, pair.Target, pair.Value));
            }

            var outgoing = new List<(int, int, int)>();
            foreach (var source in oracle.Keys.Select(k => k.Item1).Distinct())
            {
                var list = links.From(source);
                var before = outgoing.Count;
                foreach (var pair in list)
                {
                    outgoing.Add((pair.Source, pair.Target, pair.Value));
                }

                if (list.Count != outgoing.Count - before)
                {
                    mismatches.Add($"round {round}: out degree of {source}");
                }
            }

            var incoming = new List<(int, int, int)>();
            foreach (var target in oracle.Keys.Select(k => k.Item2).Distinct())
            {
                foreach (var pair in links.To(target))
                {
                    incoming.Add((pair.Source, pair.Target, pair.Value));
                }
            }

            var storage = links.Storage;
            if (!all.Order().SequenceEqual(expected) || !outgoing.Order().SequenceEqual(expected) ||
                !incoming.Order().SequenceEqual(expected) || storage.Count != oracle.Count ||
                storage.Sources != oracle.Keys.Select(k => k.Item1).Distinct().Count() ||
                storage.Targets != oracle.Keys.Select(k => k.Item2).Distinct().Count())
            {
                mismatches.Add($"round {round}: content or indices differ from the oracle");
            }

            return default;
        });
        world.Execute(read, default);
    }

    [Test]
    public async Task RemovedPairsAndEmptyEndpointsLeaveNothingAndCapacitySettles()
    {
        var world = new SimulationWorld();
        var store = world.RegisterRelationship<int, int, int>("links", EndpointPolicy.Domain, EndpointPolicy.Domain);
        world.Setup(context =>
        {
            for (var i = 0; i < 100; i++)
            {
                context.Write(store).Add(i, -i, i);
            }

            return 0;
        });

        RelationshipStorage Churn(int from)
        {
            world.Setup(context =>
            {
                var links = context.Write(store);
                for (var i = from; i < from + 100; i++)
                {
                    links.Remove(i, -i);
                    links.Add(i + 100, -(i + 100), i);
                }

                return 0;
            });

            // Read after settlement: a scope still holds the pairs and endpoints it emptied.
            return world.Setup(context => context.Read(store).Storage);
        }

        var settled = Churn(0);
        for (var round = 1; round < 50; round++)
        {
            Churn(round * 100);
        }

        var after = Churn(5_000);
        await Assert.That(after).IsEqualTo(settled);
        await Assert.That((after.Count, after.Sources, after.Targets)).IsEqualTo((100, 100, 100));

        var empty = world.Setup(context =>
        {
            var links = context.Write(store);
            for (var i = 5_100; i < 5_200; i++)
            {
                links.Remove(i, -i);
            }

            return 0;
        });
        var drained = world.Setup(context => context.Read(store).Storage);
        await Assert.That((drained.Count, drained.Sources, drained.Targets)).IsEqualTo((0, 0, 0));
    }
}
