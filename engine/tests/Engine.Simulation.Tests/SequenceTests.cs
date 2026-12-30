namespace Engine.Simulation.Tests;

public class SequenceTests
{
    private readonly record struct Step(int Action, int Target);

    private sealed class Fixture
    {
        public Fixture()
        {
            Store = World.RegisterSequence<Step>("plans");
            Owner = World.Setup(c =>
            {
                var id = c.CreateEntity();
                c.Write(Store).Attach(id, 4);
                c.Write(Store).Replace(id, [new(1, 10), new(2, 20)]);
                return id;
            });
        }

        public SimulationWorld World { get; } = new();

        public SequenceStore<Step> Store { get; }

        public EntityId Owner { get; }

        public T Read<T>(Func<SequenceReader<Step>, T> read) => World.Setup(c => read(c.Read(Store)));

        public Step[] Items(EntityId owner) => Read(reader =>
        {
            var items = new Step[reader.Count(owner)];
            reader.CopyTo(owner, items, out _);
            return items;
        });

        public CommitResult Edit(Action<SequenceWriter<Step>> edit, bool commit = true, AccessSet? access = null) =>
            World.Execute(
                Operation.Define<int, CommitResult>("edit", access ?? AccessSet.Of(Access.Structure(Store)), (context, _) =>
                    context.Atomic(0, (inner, _) =>
                    {
                        edit(inner.Write(Store));
                        return commit ? Decision.Commit : Decision.Reject("no");
                    })),
                0);
    }

    [Test]
    public async Task An_unattached_owner_differs_from_an_empty_sequence_and_values_are_copies()
    {
        var fixture = new Fixture();
        var other = fixture.World.Setup(c => c.CreateEntity());
        await Assert.That(fixture.Read(r => r.Has(other))).IsFalse();
        await Assert.That(() => fixture.Read(r => r.Count(other))).Throws<SimulationException>();
        fixture.Edit(w => w.Attach(other));
        await Assert.That(fixture.Read(r => r.Count(other))).IsEqualTo(0);

        var short_ = new Step[1];
        var copied = fixture.Read(r => (r.CopyTo(fixture.Owner, short_, out var required), required));
        await Assert.That(copied).IsEqualTo((false, 2));
        await Assert.That(short_[0]).IsEqualTo(default);
        fixture.Items(fixture.Owner)[0] = new(9, 9);
        await Assert.That(fixture.Items(fixture.Owner)[0]).IsEqualTo(new Step(1, 10));
    }

    [Test]
    public async Task A_rejected_scope_restores_content_capacity_membership_and_revision()
    {
        var fixture = new Fixture();
        var other = fixture.World.Setup(c => c.CreateEntity());
        var revision = fixture.Read(r => r.Revision(fixture.Owner));
        var before = fixture.Store.Measure();
        fixture.Edit(
            w =>
            {
                for (var i = 0; i < 20; i++)
                {
                    w.Append(fixture.Owner, new(3, i));
                }

                w.Truncate(fixture.Owner, 1);
                w.Attach(other, 8);
                w.Remove(fixture.Owner);
                w.Attach(fixture.Owner);
            },
            commit: false);
        await Assert.That(fixture.Items(fixture.Owner)).IsEquivalentTo(new Step[] { new(1, 10), new(2, 20) });
        await Assert.That(fixture.Read(r => r.Capacity(fixture.Owner))).IsEqualTo(4);
        await Assert.That(fixture.Read(r => r.Revision(fixture.Owner))).IsEqualTo(revision);
        await Assert.That(fixture.Read(r => r.Has(other))).IsFalse();
        await Assert.That(fixture.Store.Measure().Blocks).IsEqualTo(before.Blocks);
    }

    [Test]
    public async Task A_committed_growth_frees_the_old_block_and_a_net_no_op_keeps_the_revision()
    {
        var fixture = new Fixture();
        var revision = fixture.Read(r => r.Revision(fixture.Owner));
        await Assert.That(fixture.Edit(w => w.Reserve(fixture.Owner, 9)).Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(fixture.Read(r => r.Capacity(fixture.Owner))).IsEqualTo(16);
        await Assert.That(fixture.Store.Measure().Blocks).IsEqualTo(1);

        var same = fixture.Edit(w =>
        {
            w.Append(fixture.Owner, new(5, 5));
            w.Truncate(fixture.Owner, 2);
        });
        await Assert.That(same.Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(fixture.Read(r => r.Revision(fixture.Owner))).IsEqualTo(revision);

        fixture.Edit(w =>
        {
            w.Append(fixture.Owner, new(5, 5));
            w.Append(fixture.Owner, new(6, 6));
        });
        await Assert.That(fixture.Read(r => r.Revision(fixture.Owner))).IsEqualTo(revision + 1);
    }

    [Test]
    public async Task A_key_claim_writes_within_capacity_and_is_never_widened()
    {
        var fixture = new Fixture();
        var other = fixture.World.Setup(c =>
        {
            var id = c.CreateEntity();
            c.Write(fixture.Store).Attach(id, 4);
            return id;
        });
        var keys = AccessSet.Of(Access.Write(fixture.Store, new KeyRange(fixture.Owner.Index, fixture.Owner.Index + 1)));
        await Assert.That(fixture.Edit(w => w.Append(fixture.Owner, new(3, 3)), access: keys).IsCommitted).IsTrue();
        await Assert.That(() => fixture.Edit(w => w.Append(other, new(3, 3)), access: keys)).Throws<SimulationException>();
        await Assert.That(() => fixture.Edit(w => w.Replace(fixture.Owner, new Step[5]), access: keys)).Throws<SimulationException>();
        await Assert.That(() => fixture.Edit(w => w.Remove(fixture.Owner), access: keys)).Throws<SimulationException>();
        await Assert.That(fixture.Items(fixture.Owner).Length).IsEqualTo(3);
        await Assert.That(keys.ConflictsWith(AccessSet.Of(Access.Write(fixture.Store, new KeyRange(other.Index, other.Index + 1))))).IsFalse();
    }

    [Test]
    public async Task Bulk_changes_need_a_scope_and_an_invariant_judges_the_whole_sequence()
    {
        var fixture = new Fixture();
        fixture.Store.Require("plan.ordered", static items =>
        {
            for (var i = 1; i < items.Length; i++)
            {
                if (items[i].Target < items[i - 1].Target)
                {
                    return false;
                }
            }

            return true;
        });
        await Assert.That(() => fixture.World.Execute(
            Operation.Define<int, int>("bare", AccessSet.Of(Access.Write(fixture.Store)), (c, _) =>
            {
                c.Write(fixture.Store).Replace(fixture.Owner, [new(1, 1)]);
                return 0;
            }),
            0)).Throws<SimulationException>();
        var result = fixture.Edit(w => w.Append(fixture.Owner, new(3, 1)));
        await Assert.That(result.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(fixture.Items(fixture.Owner).Length).IsEqualTo(2);
    }

    [Test]
    public async Task Evidence_names_the_owner_position_kind_and_length()
    {
        var fixture = new Fixture();
        using var all = fixture.World.Subscribe(new MutationFilter { Stores = [fixture.Store] });
        using var second = fixture.World.Subscribe(new MutationFilter
        {
            Elements = new KeyRange(2, 3),
            Kinds = [MutationKind.SequenceElementAdded],
        });
        fixture.Edit(w =>
        {
            w.Replace(fixture.Owner, [new(1, 11), new(2, 20), new(3, 30)]);
        });
        var records = all.Drain();
        await Assert.That(records.Count(r => r.Kind == MutationKind.Changed)).IsEqualTo(1);
        await Assert.That(records.Count(r => r.Kind == MutationKind.SequenceElementAdded)).IsEqualTo(2);
        var changed = records.Single(r => r.Kind == MutationKind.Changed);
        await Assert.That((changed.Ordinal, changed.Length, changed.Subject, changed.Field!.Name, changed.After<int>()))
            .IsEqualTo((0, 3, fixture.Owner, "Target", 11));
        await Assert.That(records.Select(r => r.StreamRevision).Distinct().Count()).IsEqualTo(1);
        await Assert.That(second.Drain().Count).IsEqualTo(2);

        fixture.Edit(w => w.Remove(fixture.Owner));
        records = all.Drain();
        await Assert.That(records.Count(r => r.Kind == MutationKind.SequenceRemoved)).IsEqualTo(1);
        await Assert.That(records.Count(r => r.Kind == MutationKind.SequenceElementRemoved)).IsEqualTo(6);
    }

    [Test]
    public async Task Destroying_the_owner_removes_its_sequence_and_a_reused_index_starts_without_one()
    {
        var fixture = new Fixture();
        fixture.World.Setup(c => c.DestroyEntity(fixture.Owner));
        await Assert.That(fixture.Store.Measure()).IsEqualTo(fixture.Store.Measure() with { Owners = 0, Blocks = 0, Elements = 0 });
        var next = fixture.World.Setup(c => c.CreateEntity());
        await Assert.That(next.Index).IsEqualTo(fixture.Owner.Index);
        await Assert.That(fixture.Read(r => r.Has(next) || r.Has(fixture.Owner))).IsFalse();
    }

    [Test]
    [NotInParallel]
    public async Task Repeated_changes_within_capacity_allocate_nothing()
    {
        var fixture = new Fixture();
        var operation = Operation.Define<int, CommitResult>(
            "advance",
            AccessSet.Of(Access.Write(fixture.Store)),
            (context, value) => context.Atomic((fixture.Store, fixture.Owner, value), static (inner, s) =>
            {
                var plan = inner.Write(s.Store);
                plan.Truncate(s.Owner, 1);
                plan.Append(s.Owner, new(s.value, s.value));
                return Decision.Commit;
            }));
        const int Steps = 100;
        for (var i = 0; i < 4; i++)
        {
            fixture.World.Execute(operation, i);
        }

        var allocated = long.MaxValue;
        for (var round = 0; round < 6; round++)
        {
            var before = GC.GetTotalAllocatedBytes(precise: true);
            for (var i = 0; i < Steps; i++)
            {
                fixture.World.Execute(operation, i);
            }

            allocated = Math.Min(allocated, GC.GetTotalAllocatedBytes(precise: true) - before);
        }

        await Assert.That(allocated).IsLessThan(Steps);
    }
}
