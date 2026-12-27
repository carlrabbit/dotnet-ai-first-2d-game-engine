using Engine.Gameplay.Activities;

namespace Engine.Gameplay.Tests;

public sealed class ActivityConcurrencyTests
{
    private readonly record struct Mark(int Visits);

    private readonly record struct Job(int Unused);

    [Test]
    [NotInParallel]
    public async Task CompatibleGroupsOverlapUnderRealAdmissionAndOneGroupSerializes()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var runtime = new ActivityRuntime(clock);
        using var meeting = new Barrier(2);
        var met = 0;
        var inside = new int[2];
        var peak = new int[2];
        var activities = new List<(Activity<Job> Activity, ComponentStore<Mark> Marks)>();
        for (var g = 0; g < 2; g++)
        {
            var index = g;
            var marks = world.RegisterComponent<Mark>($"mark.{g}");
            var visit = Composed.Atomic<EntityId>($"probe.visit.{g}", AccessSet.Of(Access.Write(marks)), (context, actor) =>
            {
                var now = Interlocked.Increment(ref inside[index]);
                peak[index] = Math.Max(peak[index], now);
                var store = context.Write(marks);
                var mark = store.Get(actor);
                // The first visit of each group waits, bounded, for the other group to be inside too.
                if (mark.Visits == 0 && Volatile.Read(ref met) < 2 && meeting.SignalAndWait(TimeSpan.FromSeconds(10)))
                {
                    Interlocked.Increment(ref met);
                }

                store.Set(actor, new Mark(mark.Visits + 1));
                Interlocked.Decrement(ref inside[index]);
                return Decision.Commit;
            });
            var activity = runtime.AddGroup($"probe{g}").Add(Activity.Define<Job>($"probe.{g}", b => b.Command(visit, static (actor, _) => actor)));
            activities.Add((activity, marks));
        }

        runtime.Seal();
        // One actor per group for the rendezvous, a second in the first group for the competing case.
        var starts = new[] { 0, 1, 0 };
        var actors = clock.Setup(context =>
        {
            var spawned = new EntityId[starts.Length];
            for (var i = 0; i < starts.Length; i++)
            {
                spawned[i] = context.CreateEntity();
                context.Write(activities[starts[i]].Marks).Add(spawned[i], default);
            }

            return spawned;
        });
        for (var i = 0; i < starts.Length; i++)
        {
            clock.Execute(activities[starts[i]].Activity.Start, new ActivityStart<Job>(actors[i], default));
        }

        var run = clock.AdvanceBy(SimulationDuration.Zero);

        await Assert.That((run.Status, run.Dispatched)).IsEqualTo((AdvanceStatus.Reached, 3));
        await Assert.That(met).IsEqualTo(2);
        await Assert.That((peak[0], peak[1])).IsEqualTo((1, 1));
    }

    [Test]
    public async Task TheReferenceGroupsDeclareNonConflictingAccess()
    {
        var world = new ActivityWorld();
        var groups = world.Runtime.Groups;

        await Assert.That(groups.Count).IsEqualTo(2);
        await Assert.That(groups[0].Advance.Access.ConflictsWith(groups[1].Advance.Access)).IsFalse();
        await Assert.That(groups[0].Advance.Access.ConflictsWith(groups[0].Advance.Access)).IsTrue();
        // The completion that notifies serializes with the group it wakes, and with no other.
        await Assert.That(world.Synthesis.Complete.Access.ConflictsWith(groups[1].Advance.Access)).IsTrue();
        await Assert.That(world.Synthesis.Complete.Access.ConflictsWith(groups[0].Advance.Access)).IsFalse();
    }
}
