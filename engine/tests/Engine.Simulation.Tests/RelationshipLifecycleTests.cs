namespace Engine.Simulation.Tests;

public sealed class RelationshipLifecycleTests
{
    [Test]
    public async Task EntityEndpointsMustBeOwnLiveIdentities()
    {
        var t = new SocialWorld();
        var (a, b) = (t.People[0], t.People[1]);
        var foreign = new SocialWorld().People[0];
        var stale = t.People[3];
        t.Do(context => context.DestroyEntity(stale));

        foreach (var store in new[] { t.Knows, t.Remembers })
        {
            foreach (var wrong in new[] { default, foreign })
            {
                await Assert.That(Wait.CodeOf(() => t.Do(c => c.Write(store).Add(wrong, b, default)))).IsEqualTo("relationship.endpoint");
                await Assert.That(Wait.CodeOf(() => t.Do(c => c.Write(store).Add(a, wrong, default)))).IsEqualTo("relationship.endpoint");
                await Assert.That(Wait.CodeOf(() => t.Do(c => c.Read(store).Contains(a, wrong)))).IsEqualTo("relationship.endpoint");
                await Assert.That(Wait.CodeOf(() => t.Do(c => c.Read(store).From(wrong).Count))).IsEqualTo("relationship.endpoint");
                await Assert.That(Wait.CodeOf(() => t.Do(c => c.Read(store).To(wrong).Count))).IsEqualTo("relationship.endpoint");
            }

            await Assert.That(Wait.CodeOf(() => t.Do(c => c.Write(store).Add(stale, b, default)))).IsEqualTo("entity.stale");
            await Assert.That(Wait.CodeOf(() => t.Do(c => c.Write(store).Add(a, stale, default)))).IsEqualTo("entity.stale");
        }
    }

    [Test]
    public async Task DestructionRemovesLiveEdgesOnceAndKeepsHistoricalTargets()
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        t.Atomically(context =>
        {
            context.Write(t.Knows).Add(a, a, new Bond(1, 1));
            context.Write(t.Knows).Add(a, b, new Bond(2, 1));
            context.Write(t.Knows).Add(b, a, new Bond(3, 1));
            context.Write(t.Knows).Add(b, c, new Bond(4, 1));
            context.Write(t.Remembers).Add(a, a, new Bond(5, 1)); // Self: the live source wins.
            context.Write(t.Remembers).Add(a, b, new Bond(6, 1)); // Removed with its source.
            context.Write(t.Remembers).Add(b, a, new Bond(7, 1)); // Outlives its target.
            context.Write(t.Likes).Add(a, new ItemId(9), 1);
        });
        using var evidence = t.World.Subscribe(new MutationFilter());

        t.Do(context => context.DestroyEntity(a));
        var records = evidence.Drain();

        await Assert.That(records.Select(r => r.CommitId).Distinct().Count()).IsEqualTo(1);
        var removed = records.Where(r => r.IsRelationship && r.Field!.Name is "Strength" or "Value")
            .Select(r => $"{r.Store!.Name} {r.Source<EntityId>().Index} {r.BoxedTarget} {r.Kind}")
            .Order(StringComparer.Ordinal);
        await Assert.That(removed).IsEquivalentTo(
        [
            $"knows 0 {a} RelationshipRemoved",
            $"knows 0 {b} RelationshipRemoved",
            $"knows 1 {a} RelationshipRemoved",
            $"likes 0 {new ItemId(9)} RelationshipRemoved",
            $"remembers 0 {a} RelationshipRemoved",
            $"remembers 0 {b} RelationshipRemoved",
        ]);
        await Assert.That(t.Do(x => (x.Read(t.Knows).Count, x.Read(t.Likes).Count, x.Read(t.Remembers).Count))).IsEqualTo((1, 0, 1));

        // The historical pair stays usable although its target is gone.
        await Assert.That(t.Do(x => x.Write(t.Remembers).Set(b, a, new Bond(8, 2)))).IsEqualTo(WriteStatus.Committed);
        await Assert.That(t.Do(x => (x.Read(t.Remembers).Get(b, a).Strength, x.Read(t.Remembers).To(a).Count))).IsEqualTo((8, 1));

        // A new entity in the same slot is another identity.
        var next = t.Do(x => x.CreateEntity());
        await Assert.That(next.Index).IsEqualTo(a.Index);
        await Assert.That(t.Do(x => (x.Read(t.Remembers).Contains(b, next), x.Read(t.Remembers).To(next).Count))).IsEqualTo((false, 0));
        t.Do(x => x.Write(t.Remembers).Add(b, next, new Bond(1, 3)));
        await Assert.That(t.Do(x => (x.Read(t.Remembers).Get(b, a).Strength, x.Read(t.Remembers).Get(b, next).Strength))).IsEqualTo((8, 1));

        await Assert.That(t.Do(x => x.Write(t.Remembers).Remove(b, a))).IsEqualTo(WriteStatus.Committed);
        await Assert.That(Wait.CodeOf(() => t.Do(x => x.Write(t.Remembers).Add(b, a, default)))).IsEqualTo("entity.stale");
    }

    [Test]
    public async Task ReAddingAHistoricalPairInOneScopeContinuesItAndNewDeadTargetsStayRefused()
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        t.Do(context => context.Write(t.Remembers).Add(a, b, new Bond(1, 1)));
        t.Do(context => context.DestroyEntity(b));
        using var evidence = t.World.Subscribe(new MutationFilter { Stores = [t.Remembers] });

        var same = t.Atomically(context =>
        {
            var remembers = context.Write(t.Remembers);
            remembers.Remove(a, b);
            remembers.Add(a, b, new Bond(1, 1));
        });
        await Assert.That(same.Status).IsEqualTo(CommitStatus.NoChange);

        t.Atomically(context =>
        {
            var remembers = context.Write(t.Remembers);
            remembers.Remove(a, b);
            remembers.Add(a, b, new Bond(2, 1));
        });
        var record = evidence.Drain().Single();
        await Assert.That((record.Kind, record.Incarnation, record.StreamRevision, record.Before<int>(), record.After<int>()))
            .IsEqualTo((MutationKind.Changed, 1L, 2L, 1, 2));

        // Absent at the start of its scope: a new insertion, even if the scope saw the pair before.
        await Assert.That(Wait.CodeOf(() => t.Atomically(context =>
        {
            var remembers = context.Write(t.Remembers);
            remembers.Add(a, c, default);
            remembers.Remove(a, c);
            context.DestroyEntity(c);
            remembers.Add(a, c, default);
        }))).IsEqualTo("entity.stale");
        await Assert.That(t.Do(context => (context.IsAlive(c), context.Read(t.Remembers).Count))).IsEqualTo((true, 1));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RolledBackDestructionRestoresEdgesIndicesValuesAndRevisions(bool throws)
    {
        var t = new SocialWorld();
        var (a, b, c) = (t.People[0], t.People[1], t.People[2]);
        t.Atomically(context =>
        {
            context.Write(t.Knows).Add(a, a, new Bond(1, 1));
            context.Write(t.Knows).Add(a, b, new Bond(2, 1));
            context.Write(t.Knows).Add(c, a, new Bond(3, 1));
            context.Write(t.Remembers).Add(a, b, new Bond(4, 1));
            context.Write(t.Remembers).Add(b, a, new Bond(5, 1));
        });
        var (knows, remembers) = (t.Dump(t.Knows), t.Dump(t.Remembers));
        using var evidence = t.World.Subscribe(new MutationFilter());

        Decision Destroy(SimContext context)
        {
            context.Write(t.Knows).Set(a, b, new Bond(20, 9));
            context.Write(t.Remembers).Set(b, a, new Bond(50, 9));
            context.DestroyEntity(a);
            var staged = context.Read(t.Knows);
            if (staged.Count != 0 || context.Read(t.Remembers).Count != 1 || context.IsAlive(a))
            {
                throw new InvalidOperationException("Destruction is not visible inside its scope.");
            }

            // Reuses the staged slots' neighbourhood: new pairs while old ones are pending removal.
            context.Write(t.Knows).Add(b, c, new Bond(6, 9));
            context.Write(t.Knows).Add(c, b, new Bond(7, 9));
            return throws ? throw new InvalidOperationException("abandon") : Decision.Reject("no");
        }

        try
        {
            t.Do(context => context.Atomic(0, (tx, _) => Destroy(tx)));
        }
        catch (InvalidOperationException exception) when (throws && exception.Message == "abandon")
        {
        }

        await Assert.That(evidence.Count).IsEqualTo(0);
        await Assert.That(t.Dump(t.Knows)).IsEqualTo(knows);
        await Assert.That(t.Dump(t.Remembers)).IsEqualTo(remembers);
        await Assert.That(t.Do(context => context.IsAlive(a))).IsTrue();

        // Revisions and incarnations are where they were.
        t.Do(context => context.Write(t.Knows).Set(a, b, new Bond(21, 1)));
        var record = evidence.Drain().Single();
        await Assert.That((record.Incarnation, record.StreamRevision, record.Before<int>())).IsEqualTo((2L, 2L, 2));
    }

    [Test]
    public async Task CreatingAndDestroyingInOneScopeLeavesNothing()
    {
        var t = new SocialWorld();
        var a = t.People[0];
        using var evidence = t.World.Subscribe(new MutationFilter());

        var result = t.Atomically(context =>
        {
            var guest = context.CreateEntity();
            context.Write(t.Knows).Add(a, guest, default);
            context.Write(t.Knows).Add(guest, guest, default);
            context.DestroyEntity(guest);
        });

        await Assert.That(result.Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(evidence.Count).IsEqualTo(0);
        var storage = t.Do(context => context.Read(t.Knows).Storage);
        await Assert.That((storage.Count, storage.Sources, storage.Targets)).IsEqualTo((0, 0, 0));
    }
}
