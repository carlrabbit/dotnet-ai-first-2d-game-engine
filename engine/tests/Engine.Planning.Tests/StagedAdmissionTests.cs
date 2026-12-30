using System.Collections.Concurrent;
using Engine.Gameplay.Items;
using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Planning.Tests;

/// <summary>More actors than evaluators, on the real coordinator: no execution may wait for another.</summary>
public class StagedAdmissionTests
{
    private const int Actors = 12;

    private sealed class Cohort
    {
        public Cohort(int leases, Action<DecisionStage, EntityId>? probe = null)
        {
            World = new DecisionWorld(new DecisionOptions(Staged: leases > 0, Leases: Math.Max(1, leases))
            {
                Triggers = false,
                Probe = probe,
            });
            var settlement = World.SpawnSettlement();
            var kitchen = World.SpawnPlace(2000, 2000, kitchen: true);
            var store = World.SpawnPlace(2600, 2000);
            World.Put(store, "meal", Actors);
            World.Report(settlement, store, "meal", Actors);
            Clones = [.. Enumerable.Range(0, Actors).Select(i =>
                World.SpawnClone(2100 + (i * 40), 2400, settlement, kitchen, default, hunger: 40))];
        }

        public DecisionWorld World { get; }

        public EntityId[] Clones { get; }

        public void AskAll()
        {
            foreach (var clone in Clones)
            {
                World.Ask(clone);
            }
        }

        public int Planned => Clones.Count(c => World.Plan(c).Revision != 0);

        // Runs to the given time, a few dispatched items at a call, acknowledging faults.
        public int Advance(double seconds, int budget = int.MaxValue)
        {
            var faults = 0;
            var target = World.Clock.Now + SimulationDuration.FromMicroseconds((long)(seconds * 1e6));
            for (var i = 0; i < 100_000; i++)
            {
                var result = World.Clock.AdvanceTo(target, budget);
                if (result.Status == AdvanceStatus.Faulted)
                {
                    faults++;
                    World.Clock.Acknowledge();
                }
                else if (result.Status == AdvanceStatus.Reached)
                {
                    return faults;
                }
            }

            throw new InvalidOperationException("The target was never reached.");
        }
    }

    [Test]
    [Arguments(1, int.MaxValue)]
    [Arguments(4, int.MaxValue)]
    [Arguments(4, 3)]
    public async Task A_cohort_is_served_with_bounded_evaluators_and_commits_in_dispatch_order(int leases, int budget)
    {
        var order = new ConcurrentQueue<EntityId>();
        var slow = default(EntityId);
        var cohort = new Cohort(leases, (stage, actor) =>
        {
            if (stage == DecisionStage.Apply)
            {
                order.Enqueue(actor);
            }
            else if (actor == slow)
            {
                Thread.Sleep(20);
            }
        });
        slow = cohort.Clones[0];
        cohort.AskAll();
        await Assert.That(cohort.Advance(0.3, budget)).IsEqualTo(0);
        var counters = cohort.World.Counters;
        await Assert.That(order.ToArray().SequenceEqual(cohort.Clones)).IsTrue();
        await Assert.That((counters.Dispatched, counters.Taken, counters.Retried, counters.LeaseRefusals))
            .IsEqualTo(((long)Actors, (long)Actors, 0L, 0L));
        await Assert.That(counters.EvaluatorHighWater).IsLessThanOrEqualTo(leases);
        await Assert.That(cohort.Planned).IsEqualTo(Actors);
        await Assert.That(cohort.World.Handoff.Leases).IsEqualTo(0);

        var direct = new Cohort(0);
        direct.AskAll();
        direct.Advance(0.3);
        for (var i = 0; i < Actors; i++)
        {
            await Assert.That(cohort.World.Remaining(cohort.Clones[i]).Select(a => a.Kind)
                .SequenceEqual(direct.World.Remaining(direct.Clones[i]).Select(a => a.Kind))).IsTrue();
        }
    }

    [Test]
    [Arguments(DecisionStage.Evaluate, 1)]
    [Arguments(DecisionStage.Evaluate, 4)]
    [Arguments(DecisionStage.Apply, 4)]
    public async Task A_fault_keeps_the_others_and_the_actor_is_dispatched_again_later(DecisionStage stage, int leases)
    {
        var faulty = default(EntityId);
        var failures = 0;
        var at = new List<long>();
        Cohort? cohort = null;
        cohort = new Cohort(leases, (current, actor) =>
        {
            if (current == stage && actor == faulty)
            {
                at.Add(cohort!.World.Clock.Now.Ticks);
                if (Interlocked.Increment(ref failures) <= 2)
                {
                    throw new InvalidOperationException("injected");
                }
            }
        });
        faulty = cohort.Clones[5];
        cohort.AskAll();
        await Assert.That(cohort.Advance(0.6)).IsEqualTo(2);
        await Assert.That(cohort.Planned).IsEqualTo(Actors);

        // One attempt per dispatch period: no retry at the instant that failed.
        await Assert.That(at.Distinct().Count()).IsEqualTo(3);
        await Assert.That(cohort.World.Handoff.Leases).IsEqualTo(0);
        await Assert.That(cohort.World.Counters.EvaluatorsBusy).IsEqualTo(0);
        await Assert.That(cohort.World.Clock.Setup(c => c.Read(cohort.World.Wanting).Has(faulty))).IsFalse();
    }

    [Test]
    public async Task An_ask_made_while_results_are_pending_is_served_by_a_later_dispatch()
    {
        var cohort = new Cohort(4);
        cohort.AskAll();
        var clock = cohort.World.Clock;
        var target = clock.Now + SimulationDuration.FromMilliseconds(600);

        // Stop between the evaluations and their commitment, and ask again.
        while (cohort.World.Counters.Evaluations < Actors)
        {
            clock.AdvanceTo(target, 1);
        }

        await Assert.That(cohort.Planned).IsEqualTo(0);
        cohort.World.Ask(cohort.Clones[1], ReconsiderReason.Urgent);
        await Assert.That(clock.AdvanceTo(target).Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That((cohort.Planned, cohort.World.Counters.Dispatched)).IsEqualTo((Actors, Actors + 1L));
        await Assert.That(clock.Setup(c => c.Read(cohort.World.Wanting).Has(cohort.Clones[1]))).IsFalse();
    }

    [Test]
    public async Task A_plan_withdrawn_between_evaluation_and_commitment_is_not_replaced_by_the_older_decision()
    {
        var cohort = new Cohort(4);
        var world = cohort.World;
        cohort.AskAll();
        cohort.Advance(0.3);
        var actor = cohort.Clones[1];
        var accepted = world.Counters.Accepted + world.Counters.Deferred;
        var target = world.Clock.Now + SimulationDuration.FromMilliseconds(500);
        var stamp = world.Plan(actor).Stamp;
        world.Clock.Setup(context => world.Plans.Invalidate(context, actor, stamp));
        var evaluated = world.Counters.Evaluations;
        world.Ask(actor);
        while (world.Counters.Evaluations == evaluated &&
            world.Clock.AdvanceTo(target, 1).Status != AdvanceStatus.Reached)
        {
        }

        await Assert.That(world.Counters.Evaluations).IsEqualTo(evaluated + 1);

        // The decision is made and waiting; the plan it was made from is now cleared, at cursor zero.
        var before = world.Plan(actor);
        await Assert.That(before.Cursor).IsEqualTo(0);
        world.Clock.Setup(context => world.Plans.Clear(context, actor, before.Stamp));
        cohort.Advance(0.02);
        var after = world.Plan(actor);
        await Assert.That((world.Counters.Obsolete, world.Counters.Accepted + world.Counters.Deferred))
            .IsEqualTo((1L, accepted));
        await Assert.That((after.Status, after.Revision, after.Stamp))
            .IsEqualTo((PlanStatus.None, before.Revision, before.Stamp + 1));
    }

    [Test]
    public async Task One_refused_commitment_does_not_hold_back_the_others()
    {
        var cohort = new Cohort(4);
        var unlucky = cohort.Clones[3];
        cohort.World.Put(unlucky, "meal", 1);
        cohort.AskAll();
        var clock = cohort.World.Clock;
        var target = clock.Now + SimulationDuration.FromMilliseconds(50);
        while (cohort.World.Counters.Evaluations < Actors)
        {
            clock.AdvanceTo(target, 1);
        }

        // It planned to eat what it holds, which is gone before its turn to commit.
        var goods = cohort.World.Goods.Goods;
        var taken = clock.Execute(goods.Consume, new StockChange<GoodsDefinition>(
            unlucky, goods.Catalog.IdOf("meal"), 1));
        await Assert.That(taken.IsCommitted).IsTrue();
        await Assert.That(clock.AdvanceTo(target).Status).IsEqualTo(AdvanceStatus.Reached);
        var counters = cohort.World.Counters;
        await Assert.That((counters.Refused, counters.Accepted, counters.Taken))
            .IsEqualTo((1L, Actors - 1L, (long)Actors));
        await Assert.That(cohort.World.Plan(unlucky).Revision).IsEqualTo(0L);
        await Assert.That(cohort.World.Handoff.Leases).IsEqualTo(0);
    }
}
