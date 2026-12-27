using Engine.Gameplay.Activities;
using static Engine.Gameplay.Tests.NeedSupport;

namespace Engine.Gameplay.Tests;

/// <summary>Timed satisfaction and temporary conditions across suspension, cancellation and failure.</summary>
public sealed class NeedActivityTests
{
    private static readonly SimulationDuration Segment = SimulationDuration.FromSeconds(600);

    private static ActivityStatus Status(NeedsWorld world, EntityId actor) => world.Clock.Execute(world.Runtime.Status, actor);

    private static (NeedsWorld World, EntityId Actor, EntityId Friend) Visiting()
    {
        var world = new NeedsWorld();
        var actor = world.SpawnCharacter(social: 40);
        var friend = world.SpawnCharacter(social: 40);
        world.Advance(100);
        world.Clock.Execute(world.Visit.Start, new ActivityStart<VisitJob>(actor, new(friend, 5, Segment, 3)));
        world.Clock.AdvanceBy(SimulationDuration.Zero);
        return (world, actor, friend);
    }

    /// <summary>The actor's loneliness at 700 s: alone to 100, in company to the first meeting.</summary>
    private static double AfterFirstMeeting => 40 + LonelinessGained(0, 100) + LonelinessGained(100, 700, company: 0.25) - 5;

    [Test]
    public async Task CancellingKeepsEarnedContactAndRestoresTheCondition()
    {
        var (world, actor, friend) = Visiting();
        await Assert.That(world.Lonely(actor).Company).IsEqualTo(0.25);
        world.Advance(600);
        await Assert.That(world.Loneliness(actor)).IsEqualTo(AfterFirstMeeting).Within(Tolerance);
        var earned = world.Lonely(friend);
        world.Advance(300);

        await Assert.That(world.Clock.Execute(world.Runtime.Cancel, actor).IsCommitted).IsTrue();
        world.Clock.AdvanceBy(SimulationDuration.Zero);

        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Cancelled);
        var state = world.Lonely(actor);
        await Assert.That((state.Company, state.Since, state.ContactAt)).IsEqualTo((1d, At(1_000), At(700)));
        await Assert.That(state.Value)
            .IsEqualTo(AfterFirstMeeting + LonelinessGained(700, 1_000, contact: 700, company: 0.25)).Within(Tolerance);
        await Assert.That(world.Lonely(friend)).IsEqualTo(earned);
        await Assert.That(world.Clock.Setup(c => c.Read(world.Social.Holds).Has(actor))).IsFalse();
        world.Advance(2_000);
        await Assert.That(world.Lonely(friend)).IsEqualTo(earned);
    }

    [Test]
    public async Task ASuspendedVisitKeepsItsConditionAndEarnsNothing()
    {
        var (world, actor, friend) = Visiting();
        world.Advance(200);
        world.Clock.Execute(world.Runtime.Suspend, actor);
        var suspended = world.Lonely(actor);
        world.Advance(5_000);
        await Assert.That((world.Lonely(actor), world.Lonely(friend).Since)).IsEqualTo((suspended, At(0)));
        await Assert.That(suspended.Company).IsEqualTo(0.25);

        world.Clock.Execute(world.Runtime.Resume, actor);
        world.Advance(400);
        await Assert.That(world.Lonely(friend).Since).IsEqualTo(At(5_700));
        world.Advance(1_200);
        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(world.Lonely(actor).Company).IsEqualTo(1d);
    }

    [Test]
    public async Task ARefusedMeetingFailsTheVisitWithoutASecondSatisfaction()
    {
        var (world, actor, friend) = Visiting();
        world.Advance(600);
        world.Clock.Execute(world.Social.Detach, friend);
        world.Advance(600);

        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Failed);
        var state = world.Lonely(actor);
        await Assert.That((state.Company, state.ContactAt, state.Since)).IsEqualTo((1d, At(700), At(1_300)));
        await Assert.That(state.Value)
            .IsEqualTo(AfterFirstMeeting + LonelinessGained(700, 1_300, contact: 700, company: 0.25)).Within(Tolerance);
    }

    [Test]
    public async Task AVisitDoesNotTakeOverOrReleaseAnotherOwnersCondition()
    {
        var world = new NeedsWorld();
        var actor = world.SpawnCharacter(social: 40);
        var friend = world.SpawnCharacter(social: 40);
        world.Clock.Execute(world.Social.Hold, new NeedHoldRequest<Company>(actor, 99, new(0.5)));
        world.Clock.Execute(world.Visit.Start, new ActivityStart<VisitJob>(actor, new(friend, 5, Segment, 1)));
        world.Advance(1_000);

        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Failed);
        await Assert.That(world.Lonely(actor).Company).IsEqualTo(0.5);
        await Assert.That(world.Clock.Setup(c => c.Read(world.Social.Holds).Get(actor).Owner)).IsEqualTo(99L);
        await Assert.That(world.Lonely(friend).Since).IsEqualTo(At(0));
    }

    [Test]
    public async Task EachTrainingRoundIsEarnedOnceAndSurvivesCancellation()
    {
        var world = new NeedsWorld();
        var actor = world.SpawnCharacter(exercise: 50);
        world.Clock.Execute(world.Train.Start, new ActivityStart<TrainJob>(actor, new(20, Segment, 3)));
        world.Advance(900);
        var earned = world.Restless(actor);
        await Assert.That(earned.Since).IsEqualTo(At(600));
        await Assert.That(earned.Value).IsEqualTo(100 - (50 * Math.Exp(-0.000_05 * 600)) - 20).Within(Tolerance);

        world.Clock.Execute(world.Runtime.Cancel, actor);
        world.Advance(2_000);
        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Cancelled);
        await Assert.That(world.Restless(actor)).IsEqualTo(earned);

        world.Clock.Execute(world.Train.Start, new ActivityStart<TrainJob>(actor, new(5, Segment, 3)));
        world.Advance(1_800);
        await Assert.That(Status(world, actor)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(world.Restless(actor).Since).IsEqualTo(At(4_700));
    }
}
