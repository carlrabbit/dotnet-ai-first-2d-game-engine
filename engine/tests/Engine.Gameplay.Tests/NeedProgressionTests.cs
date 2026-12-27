using static Engine.Gameplay.Tests.NeedSupport;

namespace Engine.Gameplay.Tests;

/// <summary>Each progression against its closed form, and unchanged progression against any partition of it.</summary>
public sealed class NeedProgressionTests
{
    /// <summary>The tolerance documented for any number of rebases up to 100,000.</summary>
    private const double Rebased = 1e-8;

    [Test]
    public async Task EveryProgressionMatchesItsClosedFormFromANonzeroBaseline()
    {
        var world = new NeedsWorld();
        world.Advance(1_000);
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: 30);
        world.Advance(3_600);

        await Assert.That(world.Hunger(id)).IsEqualTo(10 + (0.003 * 3_600)).Within(Tolerance);
        await Assert.That(world.Restlessness(id)).IsEqualTo(100 - (80 * Math.Exp(-0.000_05 * 3_600))).Within(Tolerance);
        await Assert.That(world.Loneliness(id)).IsEqualTo(30 + LonelinessGained(1_000, 4_600, contact: 1_000)).Within(Tolerance);
        // A later instant is the same function; fractions of a second count.
        await Assert.That(world.Hunger(id, new SimulationInstant(4_600_500_000))).IsEqualTo(10 + (0.003 * 3_600.5)).Within(Tolerance);
    }

    [Test]
    public async Task LongDurationsSaturateAtTheBoundWithoutOverflow()
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: 30);
        var never = new SimulationInstant(long.MaxValue);

        await Assert.That(world.Hunger(id, never)).IsEqualTo(100d);
        await Assert.That(world.Restlessness(id, never)).IsEqualTo(100d);
        await Assert.That(world.Loneliness(id, never)).IsEqualTo(100d);
        world.Advance(10_000_000);
        await Assert.That(world.Hunger(id)).IsEqualTo(100d);
        // Saturated, then satisfied: the excess is not owed, and progression resumes from the bound.
        world.Clock.Execute(world.Hunger.Satisfy, new NeedSatisfaction<Nutrition>(id, new(40)));
        world.Clock.Execute(world.Exercise.Satisfy, new NeedSatisfaction<Workout>(id, new(1_000)));
        world.Clock.Execute(world.Social.Satisfy, new NeedSatisfaction<Contact>(id, new(70)));
        await Assert.That((world.Hunger(id), world.Restlessness(id), world.Loneliness(id))).IsEqualTo((60d, 0d, 30d));
        world.Advance(100);
        await Assert.That(world.Hunger(id)).IsEqualTo(60.3).Within(Tolerance);
        await Assert.That(world.Restlessness(id)).IsEqualTo(100 * (1 - Math.Exp(-0.005))).Within(Tolerance);
        // Isolation restarted at the contact, at 10,000,000 s.
        await Assert.That(world.Loneliness(id)).IsEqualTo(30 + LonelinessGained(10_000_000, 10_000_100, contact: 10_000_000)).Within(Tolerance);
    }

    [Test]
    public async Task RebasingInFractionalPartsAgreesWithTheUnsplitProgression()
    {
        var world = new NeedsWorld();
        var split = world.SpawnCharacter(hunger: 1, exercise: 1, social: 1);
        var whole = world.SpawnCharacter(hunger: 1, exercise: 1, social: 1);
        const int Parts = 20_000;
        const long Part = 333_333;
        var before = world.Hungry(split);
        var untouched = world.Hungry(whole);
        for (var i = 0; i < Parts; i++)
        {
            world.Clock.AdvanceBy(SimulationDuration.FromMicroseconds(Part));
            world.Clock.Execute(world.Hunger.Rebase, split);
            world.Clock.Execute(world.Exercise.Rebase, split);
            world.Clock.Execute(world.Social.Rebase, split);
        }

        var seconds = Parts * Part / 1e6;
        await Assert.That(world.Hungry(split).Since).IsNotEqualTo(before.Since);
        await Assert.That(world.Hungry(whole)).IsEqualTo(untouched);
        foreach (var id in new[] { split, whole })
        {
            await Assert.That(world.Hunger(id)).IsEqualTo(1 + (0.003 * seconds)).Within(Rebased);
            await Assert.That(world.Restlessness(id)).IsEqualTo(100 - (99 * Math.Exp(-0.000_05 * seconds))).Within(Rebased);
            await Assert.That(world.Loneliness(id)).IsEqualTo(1 + LonelinessGained(0, seconds)).Within(Rebased);
        }
    }

    [Test]
    public async Task AConditionChangeSettlesTheOldConditionsFirst()
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: 30);
        world.Advance(500);
        world.Clock.Execute(world.Hunger.Change, new NeedChange<HungerPace>(id, new(2)));
        world.Clock.Execute(world.Exercise.Change, new NeedChange<Restlessness>(id, new(0.000_2)));
        world.Clock.Execute(world.Social.Change, new NeedChange<Company>(id, new(0.5)));
        var settled = world.Hungry(id);
        await Assert.That((settled.Since, settled.Pace)).IsEqualTo((At(500), 2d));
        world.Advance(700);

        await Assert.That(world.Hunger(id)).IsEqualTo(10 + (0.003 * 500) + (0.003 * 2 * 700)).Within(Tolerance);
        var after500 = 100 - (80 * Math.Exp(-0.000_05 * 500));
        await Assert.That(world.Restlessness(id)).IsEqualTo(100 - ((100 - after500) * Math.Exp(-0.000_2 * 700))).Within(Tolerance);
        await Assert.That(world.Loneliness(id))
            .IsEqualTo(30 + LonelinessGained(0, 500) + LonelinessGained(500, 1_200, company: 0.5)).Within(Tolerance);

        // The same condition is nothing to change: no rebase.
        var state = world.Hungry(id);
        await Assert.That(world.Clock.Execute(world.Hunger.Change, new NeedChange<HungerPace>(id, new(2))).Status)
            .IsEqualTo(CommitStatus.NoChange);
        await Assert.That(world.Hungry(id)).IsEqualTo(state);
    }

    [Test]
    public async Task RepeatedReadsWriteNothing()
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: 30);
        world.Advance(60);
        using var evidence = world.Clock.World.Subscribe(new MutationFilter());
        var first = world.Clock.Execute(world.Hunger.Read, new NeedQuery(id));
        for (var i = 0; i < 100; i++)
        {
            await Assert.That(world.Clock.Execute(world.Hunger.Read, new NeedQuery(id))).IsEqualTo(first);
            world.Clock.Execute(world.Exercise.Read, new NeedQuery(id, At(1_000)));
            world.Clock.Execute(world.Social.Estimate, new NeedEstimateQuery<Contact>(id, new(5), At(100)));
            world.Clock.Execute(world.Social.Predict, new ThresholdQuery(id, 50));
        }

        await Assert.That(evidence.Drain()).IsEmpty();
    }
}
