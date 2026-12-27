using static Engine.Gameplay.Tests.NeedSupport;

namespace Engine.Gameplay.Tests;

/// <summary>Composed satisfaction and temporary conditions through the real operations.</summary>
public sealed class NeedSatisfactionTests
{
    [Test]
    public async Task EatingConsumesFoodAndSatisfiesTogetherOrNotAtAll()
    {
        var world = new NeedsWorld();
        var diner = world.SpawnCharacter(hunger: 50, food: 100);
        var guest = world.SpawnCharacter(hunger: null, food: 100);
        world.Advance(100);

        await Assert.That(world.Clock.Execute(world.Eat, new Meal(diner, diner, 101)).Reason).IsEqualTo(QuantityRejection.Insufficient);
        await Assert.That(world.Hungry(diner).Since).IsEqualTo(At(0));
        // The food was taken in the scope before hunger refused; it is put back.
        await Assert.That(world.Clock.Execute(world.Eat, new Meal(guest, guest, 10)).Reason).IsEqualTo(NeedRejection.Missing);
        await Assert.That(world.FoodOf(guest)).IsEqualTo(100L);
        await Assert.That(world.Clock.Execute(world.Eat, new Meal(diner, guest, 100)).IsCommitted).IsTrue();
        await Assert.That(world.FoodOf(guest)).IsEqualTo(0L);
        await Assert.That(world.Hunger(diner)).IsEqualTo(50.3 - 20).Within(Tolerance);
    }

    [Test]
    public async Task ASecondParticipantRefusalRollsBackTheFirst()
    {
        var world = new NeedsWorld();
        var first = world.SpawnCharacter(social: 60);
        var second = world.SpawnCharacter(social: 40);
        var loner = world.SpawnCharacter(social: null);
        world.Advance(100);
        var before = world.Lonely(first);
        using var evidence = world.Clock.World.Subscribe(new MutationFilter());

        await Assert.That(world.Clock.Execute(world.Meet, new Meeting(first, loner, 30)).Reason).IsEqualTo(NeedRejection.Missing);
        await Assert.That(world.Clock.Execute(world.Meet, new Meeting(first, first, 30)).Reason).IsEqualTo(SocialRejection.Alone);
        await Assert.That(world.Lonely(first)).IsEqualTo(before);
        await Assert.That(evidence.Drain()).IsEmpty();

        await Assert.That(world.Clock.Execute(world.Meet, new Meeting(first, second, 30)).IsCommitted).IsTrue();
        await Assert.That(evidence.Drain().Select(r => r.CommitId).Distinct().Count()).IsEqualTo(1);
        await Assert.That(world.Loneliness(first)).IsEqualTo(30 + LonelinessGained(0, 100)).Within(Tolerance);
        await Assert.That(world.Loneliness(second)).IsEqualTo(10 + LonelinessGained(0, 100)).Within(Tolerance);
    }

    [Test]
    public async Task ATemporaryConditionHasOneOwnerAndReleasesOnce()
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(social: 10);
        var social = world.Social;
        CommitResult Hold(long owner, double scale) =>
            world.Clock.Execute(social.Hold, new NeedHoldRequest<Company>(id, owner, new(scale)));
        CommitResult Release(long owner) => world.Clock.Execute(social.Release, new NeedRelease(id, owner));
        world.Advance(100);

        await Assert.That(Hold(7, 0.5).IsCommitted).IsTrue();
        await Assert.That(world.Clock.Execute(social.Read, new NeedQuery(id)).Temporary).IsTrue();
        await Assert.That(Hold(7, 0.5).Reason).IsEqualTo(NeedRejection.Held);
        await Assert.That(Hold(8, 0).Reason).IsEqualTo(NeedRejection.Held);
        await Assert.That(world.Clock.Execute(social.Change, new NeedChange<Company>(id, new(3))).Reason).IsEqualTo(NeedRejection.Held);
        await Assert.That(world.Clock.Execute(social.Detach, id).Reason).IsEqualTo(NeedRejection.Held);
        // Satisfaction while held is kept by the release.
        world.Advance(100);
        world.Clock.Execute(social.Satisfy, new NeedSatisfaction<Contact>(id, new(5)));
        await Assert.That(Release(8).Status).IsEqualTo(CommitStatus.NoChange);
        world.Advance(100);
        await Assert.That(Release(7).IsCommitted).IsTrue();
        await Assert.That(Release(7).Status).IsEqualTo(CommitStatus.NoChange);
        var state = world.Lonely(id);
        await Assert.That((state.Company, state.Since, state.ContactAt)).IsEqualTo((1d, At(300), At(200)));
        var expected = 10 + LonelinessGained(0, 100) + LonelinessGained(100, 200, company: 0.5) - 5 +
            LonelinessGained(200, 300, contact: 200, company: 0.5);
        await Assert.That(world.Loneliness(id)).IsEqualTo(expected).Within(Tolerance);

        await Assert.That(Hold(8, 0.5).IsCommitted).IsTrue();
        world.Clock.Setup(context => context.DestroyEntity(id));
        await Assert.That(Release(8).Succeeded()).IsTrue();
    }
}
