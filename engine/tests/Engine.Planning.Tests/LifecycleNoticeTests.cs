using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class LifecycleNoticeTests
{
    [Test]
    public async Task A_termination_is_published_once_and_a_rolled_back_one_not_at_all()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var runtime = new ActivityRuntime(clock);
        var group = runtime.AddGroup("work");
        var work = group.Add(Activity.Define<int>("work", body => body.Wait(static (_, _) => SimulationDuration.FromSeconds(1))));
        var seen = new List<ActivityNoticeKind>();
        group.Observe(() => Operation.Define<ActivityNotice, CommitResult>("watch", AccessSet.None, (_, notice) =>
        {
            seen.Add(notice.Kind);
            return new(CommitStatus.NoChange, 0, null);
        }));
        runtime.Seal();
        var actor = clock.Setup(context => context.CreateEntity());

        var abandon = Composed.Atomic<EntityId>("abandon", work.Start.Access, (context, id) =>
        {
            work.Start.Invoke(context, new(id, 1));
            return Decision.Reject("never mind");
        });
        clock.Execute(abandon, actor);
        clock.AdvanceBy(SimulationDuration.FromSeconds(2));
        await Assert.That(seen).IsEmpty();

        clock.Execute(work.Start, new ActivityStart<int>(actor, 1));
        clock.AdvanceBy(SimulationDuration.FromSeconds(3));
        await Assert.That(seen.Count(kind => kind == ActivityNoticeKind.Terminated)).IsEqualTo(1);
        await Assert.That(seen.Count(kind => kind == ActivityNoticeKind.Started)).IsEqualTo(1);
    }
}
