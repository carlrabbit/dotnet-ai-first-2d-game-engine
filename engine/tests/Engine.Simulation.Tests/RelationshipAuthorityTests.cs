using System.Text.Json;

namespace Engine.Simulation.Tests;

public sealed class RelationshipAuthorityTests
{
    [Test]
    public async Task ChangesComposeWithOtherStoresAndPublishTogetherOrNotAtAll()
    {
        var t = new SocialWorld();
        var (a, b) = (t.People[0], t.People[1]);
        t.Knows.Require("strength is not negative", static (in Bond v) => v.Strength >= 0);
        using var evidence = t.World.Subscribe(new MutationFilter { Outcomes = true });
        var befriend = Operation.Define<(int Strength, bool Fail), CommitResult>(
            "befriend",
            AccessSet.Of(Access.Structure(t.Knows), Access.Write(t.Health)),
            (context, args) => context.Atomic(args, (tx, x) =>
            {
                tx.Write(t.Knows).Add(a, b, new Bond(x.Strength, 1));
                tx.Write(t.Health).Set(a, 90);
                if (tx.Read(t.Knows).Get(a, b).Strength != x.Strength || tx.Read(t.Knows).From(a).Count != 1)
                {
                    throw new InvalidOperationException("The scope does not see itself.");
                }

                return x.Fail ? throw new InvalidOperationException("abandon") : Decision.Commit;
            }));

        var refused = t.World.Execute(befriend, (-1, false));
        await Assert.That((refused.Status, refused.Reason)).IsEqualTo((CommitStatus.Rejected, "knows: strength is not negative"));
        await Assert.That(() => t.World.Execute(befriend, (1, true))).Throws<InvalidOperationException>().WithMessage("abandon");
        await Assert.That(evidence.Drain().Select(r => r.Kind)).IsEquivalentTo([MutationKind.Rejected, MutationKind.Aborted]);
        await Assert.That(t.Do(c => (c.Read(t.Knows).Count, c.Read(t.Health).Get(a)))).IsEqualTo((0, 100));

        var committed = t.World.Execute(befriend, (5, false));
        var records = evidence.Drain();
        await Assert.That(records.Select(r => r.CommitId)).IsEquivalentTo(Enumerable.Repeat(committed.CommitId, 3));
        await Assert.That(records.Count(r => r.IsRelationship)).IsEqualTo(2);

        // A step that fails inside a scope poisons it, also when the body catches the exception.
        t.Do(context => context.Write(t.Health).Set(a, 1));
        var poisoned = t.Do(context => context.Atomic(0, (tx, _) =>
        {
            tx.Write(t.Health).Set(a, 2);
            try
            {
                tx.Write(t.Knows).Add(a, b, default);
            }
            catch (SimulationException)
            {
            }

            return Decision.Commit;
        }));
        await Assert.That(poisoned.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(t.Do(c => c.Read(t.Health).Get(a))).IsEqualTo(1);
    }

    [Test]
    public async Task ImmediateChangesAreCommitsOfTheirOwnAndRefusalsChangeNothing()
    {
        var t = new SocialWorld();
        var (a, b) = (t.People[0], t.People[1]);
        t.Knows.Require("strength is not negative", static (in Bond v) => v.Strength >= 0);
        using var evidence = t.World.Subscribe(new MutationFilter { Stores = [t.Knows], Outcomes = true });

        var statuses = t.Do(context =>
        {
            var knows = context.Write(t.Knows);
            return new[]
            {
                knows.Add(a, b, new Bond(-1, 0)),
                knows.Add(a, b, new Bond(1, 0)),
                knows.Set(a, b, new Bond(-1, 0)),
                knows.Set(a, b, new Bond(1, 0)),
                knows.Set(a, b, new Bond(2, 0)),
                knows.Remove(a, b),
                knows.Remove(a, b),
            };
        });

        await Assert.That(statuses).IsEquivalentTo(new[]
        {
            WriteStatus.Rejected, WriteStatus.Committed, WriteStatus.Rejected, WriteStatus.NoChange,
            WriteStatus.Committed, WriteStatus.Committed, WriteStatus.NoChange,
        });
        var records = evidence.Drain();
        await Assert.That(records.Where(r => r.IsRelationship).Select(r => r.CommitId).Distinct().Count()).IsEqualTo(3);
        await Assert.That(records.Count(r => r.Kind == MutationKind.Rejected)).IsEqualTo(2);

        // The refused insertion consumed an incarnation and left nothing behind.
        await Assert.That(records.First(r => r.IsRelationship).Incarnation).IsEqualTo(2L);
        var storage = t.Do(c => c.Read(t.Knows).Storage);
        await Assert.That((storage.Count, storage.Sources, storage.Targets, storage.Slots)).IsEqualTo((0, 0, 0, 1));
    }

    [Test]
    public async Task EvidenceStaysDetachedThroughSlotReuseAndNewIncarnations()
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        using var evidence = t.World.Subscribe(new MutationFilter { Stores = [t.Knows] });
        t.Do(context => context.Write(t.Knows).Add(a, b, new Bond(1, 10)));
        t.Do(context => context.Write(t.Knows).Set(a, b, new Bond(2, 10)));
        t.Do(context => context.Write(t.Knows).Remove(a, b));
        var first = evidence.Drain();
        var frozen = first.Select(r => r.ToString()).ToArray();

        t.Do(context => context.Write(t.Knows).Add(c, a, new Bond(9, 9))); // Takes the freed slot.
        t.Do(context => context.Write(t.Knows).Add(a, b, new Bond(3, 30)));
        var later = evidence.Drain();

        await Assert.That(first.Select(r => r.ToString())).IsEquivalentTo(frozen);
        await Assert.That(first.Where(r => r.Field!.Name == "Strength").Select(r => (r.Kind, r.Incarnation, r.StreamRevision))).IsEquivalentTo(
            [(MutationKind.RelationshipAdded, 1L, 1L), (MutationKind.Changed, 1L, 2L), (MutationKind.RelationshipRemoved, 1L, 3L)]);
        await Assert.That(later.Where(r => r.Field!.Name == "Strength").Select(r => (r.Source<EntityId>(), r.Target<EntityId>(), r.Incarnation, r.StreamRevision)))
            .IsEquivalentTo([(c, a, 2L, 1L), (a, b, 3L, 1L)]);
        await Assert.That((first[0].Key, first[0].Subject.IsNone, first[0].Request.IsNone, first[0].Reason)).IsEqualTo((-1, true, true, (string?)null));
        await Assert.That(Wait.CodeOf(() => first[0].Source<ItemId>())).IsEqualTo("evidence.type");
        await Assert.That(Wait.CodeOf(() => first[0].Before<int>())).IsEqualTo("evidence.type"); // An addition has no before.

        using var buffer = new MemoryStream();
        MutationExport.WriteJson(buffer, first);
        using var json = JsonDocument.Parse(buffer.ToArray());
        var changed = json.RootElement.EnumerateArray().Single(e => e.GetProperty("kind").GetString() == "Changed");
        await Assert.That((
            changed.GetProperty("store").GetString(),
            changed.GetProperty("source").GetString(),
            changed.GetProperty("target").GetString(),
            changed.GetProperty("incarnation").GetInt64(),
            changed.GetProperty("field").GetString(),
            changed.GetProperty("before").GetInt32(),
            changed.GetProperty("after").GetInt32(),
            changed.TryGetProperty("key", out _))).IsEqualTo(("knows", a.ToString(), b.ToString(), 1L, "Strength", 1, 2, false));
    }

    [Test]
    public async Task TagsReportMembershipAndNetNothingReportsNothing()
    {
        var world = new SimulationWorld();
        var tags = world.RegisterRelationship<int, int, Marked>("tags", EndpointPolicy.Domain, EndpointPolicy.Domain);
        using var evidence = world.Subscribe(new MutationFilter());

        world.Setup(context => context.Write(tags).Add(1, 2, default));
        var transient = world.Setup(context =>
        {
            var writer = context.Write(tags);
            writer.Add(3, 4, default);
            writer.Remove(3, 4);
            writer.Remove(1, 2);
            writer.Add(1, 2, default);
            return writer.Set(1, 2, default);
        });
        world.Setup(context => context.Write(tags).Remove(1, 2));

        await Assert.That(transient).IsEqualTo(WriteStatus.NoChange);
        await Assert.That(evidence.Drain().Select(r => (r.Kind, r.Source<int>(), r.Target<int>(), r.Field, r.Incarnation, r.StreamRevision)))
            .IsEquivalentTo(
            [
                (MutationKind.RelationshipAdded, 1, 2, (FieldDescriptor?)null, 1L, 1L),
                (MutationKind.RelationshipRemoved, 1, 2, null, 1L, 2L),
            ]);
    }

    [Test]
    public async Task EndpointPairFieldAndExecutionFiltersComposeAndKeysNeverAliasSlots()
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        using var bySource = t.World.Subscribe(new MutationFilter { Sources = EndpointSet.Of(a) });
        using var byTarget = t.World.Subscribe(new MutationFilter { Targets = EndpointSet.Of(c) });
        using var byItem = t.World.Subscribe(new MutationFilter { Targets = EndpointSet.Of(new ItemId(5)) });
        using var byPair = t.World.Subscribe(new MutationFilter { Pairs = PairSet.Of((a, b)), Fields = [t.Knows.Field("Since")] });
        using var both = t.World.Subscribe(new MutationFilter { Sources = EndpointSet.Of(a), Targets = EndpointSet.Of(c), Origin = "setup" });
        using var otherOrigin = t.World.Subscribe(new MutationFilter { Sources = EndpointSet.Of(a), Origin = "nobody" });
        using var byKey = t.World.Subscribe(new MutationFilter { Keys = KeyRange.All });
        using var bySubject = t.World.Subscribe(new MutationFilter { Subjects = [default, a, b, c] });
        using var wrongType = t.World.Subscribe(new MutationFilter { Sources = EndpointSet.Of(0, 1, 2) });

        t.World.Setup(context =>
        {
            context.Write(t.Knows).Add(a, b, new Bond(1, 2));
            context.Write(t.Knows).Add(a, c, new Bond(1, 2));
            context.Write(t.Knows).Add(b, c, new Bond(1, 2));
            context.Write(t.Likes).Add(b, new ItemId(5), 1);
            context.Write(t.Health).Set(a, 50);
            context.CreateEntity();
            return 0;
        });

        static IEnumerable<string> Pairs(MutationSubscription s) =>
            s.Snapshot().Select(r => $"{r.Store!.Name} {r.BoxedSource} {r.BoxedTarget} {r.Field!.Name}").Order(StringComparer.Ordinal);

        await Assert.That(Pairs(bySource)).IsEquivalentTo(
            [$"knows {a} {b} Since", $"knows {a} {b} Strength", $"knows {a} {c} Since", $"knows {a} {c} Strength"]);
        await Assert.That(Pairs(byTarget)).IsEquivalentTo(
            [$"knows {a} {c} Since", $"knows {a} {c} Strength", $"knows {b} {c} Since", $"knows {b} {c} Strength"]);
        await Assert.That(Pairs(byItem)).IsEquivalentTo([$"likes {b} {new ItemId(5)} Value"]);
        await Assert.That(Pairs(byPair)).IsEquivalentTo([$"knows {a} {b} Since"]);
        await Assert.That(Pairs(both)).IsEquivalentTo([$"knows {a} {c} Since", $"knows {a} {c} Strength"]);
        await Assert.That((otherOrigin.Count, wrongType.Count)).IsEqualTo((0, 0));
        await Assert.That(byKey.Snapshot().Any(r => r.IsRelationship)).IsFalse();
        await Assert.That(bySubject.Snapshot().Any(r => r.IsRelationship)).IsFalse();
        await Assert.That(byKey.Count).IsGreaterThan(0);
        await Assert.That(bySubject.Count).IsGreaterThan(0);
    }

    [Test]
    public async Task ClaimsAreWholeStoreAndEveryChangeNeedsItsMode()
    {
        var t = new SocialWorld();
        var (a, b) = (t.People[0], t.People[1]);
        t.Do(context => context.Write(t.Knows).Add(a, b, default));

        await Assert.That(Wait.CodeOf(() => Access.Read(t.Knows, new KeyRange(0, 4)).Declare())).IsEqualTo("access.keys");
        await Assert.That(Wait.CodeOf(() => Access.Write(t.Knows, new KeyRange(0, 4)).Declare())).IsEqualTo("access.keys");
        await Assert.That(Code(AccessSet.None, c => c.Read(t.Knows).Count)).IsEqualTo("access.undeclared");
        await Assert.That(Code(AccessSet.Of(Access.Read(t.Knows)), c => (int)c.Write(t.Knows).Set(a, b, new Bond(1, 1)))).IsEqualTo("access.undeclared");
        await Assert.That(Code(AccessSet.Of(Access.Write(t.Knows)), c => (int)c.Write(t.Knows).Add(b, a, default))).IsEqualTo("access.structure");
        await Assert.That(Code(AccessSet.Of(Access.Write(t.Knows)), c => (int)c.Write(t.Knows).Remove(a, b))).IsEqualTo("access.structure");
        await Assert.That(Code(AccessSet.Of(Access.Write(t.Knows)), c => (int)c.Write(t.Knows).Set(a, b, new Bond(1, 1)))).IsEqualTo("none");
        await Assert.That(Code(AccessSet.Of(Access.Structure(t.Knows)), c => (int)c.Write(t.Knows).Add(b, a, default))).IsEqualTo("none");
        await Assert.That(Code(AccessSet.Of(Access.Structure(t.Knows)), c => c.DestroyEntity(a) ? 1 : 0)).IsEqualTo("access.exclusive");

        var other = new SocialWorld();
        await Assert.That(Wait.CodeOf(() => t.Do(c => c.Read(other.Knows).Count))).IsEqualTo("world.mismatch");
        await Assert.That(Wait.CodeOf(() => AccessSet.Of(Access.Read(t.Knows), Access.Read(other.Knows)))).IsEqualTo("world.mismatch");

        string Code(AccessSet access, Func<SimContext, int> body) => Wait.CodeOf(() =>
            t.World.Execute(Operation.Define<Unit, int>("narrow", access, (context, _) => body(context)), default));
    }

    [Test]
    public async Task IndependentStoreWritesAndSameStoreReadsOverlap()
    {
        var t = new SocialWorld();
        var (a, b) = (t.People[0], t.People[1]);
        using var meet = new Barrier(2);

        Operation<Unit, int> Writer<TValue>(RelationshipStore<EntityId, EntityId, TValue> store)
            where TValue : unmanaged => Operation.Define<Unit, int>("write", AccessSet.Of(Access.Structure(store)), (context, _) =>
            {
                Wait.For(meet);
                context.Write(store).Add(a, b, default);
                return context.Read(store).Count;
            });

        var first = Wait.Start(() => t.World.Execute(Writer(t.Knows), default));
        var second = Wait.Start(() => t.World.Execute(Writer(t.Remembers), default));
        Wait.For(first);
        Wait.For(second);

        var read = Operation.Define<Unit, int>("read", AccessSet.Of(Access.Read(t.Knows)), (context, _) =>
        {
            Wait.For(meet);
            return context.Read(t.Knows).From(a).Count;
        });
        var left = Wait.Start(() => t.World.Execute(read, default));
        var right = Wait.Start(() => t.World.Execute(read, default));
        Wait.For(left);
        Wait.For(right);

        await Assert.That(t.Do(c => (c.Read(t.Knows).Count, c.Read(t.Remembers).Count))).IsEqualTo((1, 1));
    }

    [Test]
    [Arguments(AccessMode.Read)]
    [Arguments(AccessMode.Write)]
    [Arguments(AccessMode.Structure)]
    public async Task AChangeToAStoreExcludesEveryOtherUseOfIt(AccessMode second)
    {
        var t = new SocialWorld();
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var ran = false;
        var holder = Operation.Define<Unit, int>("hold", AccessSet.Of(Access.Structure(t.Knows)), (_, _) =>
        {
            inside.Set();
            Wait.For(release);
            return 0;
        });
        var claim = second switch
        {
            AccessMode.Read => Access.Read(t.Knows),
            AccessMode.Write => Access.Write(t.Knows),
            _ => Access.Structure(t.Knows),
        };
        var other = Operation.Define<Unit, bool>("other", AccessSet.Of(claim), (_, _) => Volatile.Read(ref ran) | (ran = true));

        var holding = Wait.Start(() => t.World.Execute(holder, default));
        Wait.For(inside);
        var waiting = Wait.Start(() => t.World.Execute(other, default));
        Wait.Until(() => t.World.Admission.Waiting == 1);
        await Assert.That(Volatile.Read(ref ran)).IsFalse();
        release.Set();
        Wait.For(holding);
        Wait.For(waiting);
        await Assert.That(Volatile.Read(ref ran)).IsTrue();
    }
}

internal static class ClaimExtensions
{
    public static AccessSet Declare(this Claim claim) => AccessSet.Of(claim);
}
