using static Engine.Gameplay.Tests.NeedSupport;

namespace Engine.Gameplay.Tests;

/// <summary>Conditional estimates against the command itself, and the four threshold outcomes.</summary>
public sealed class NeedEstimateTests
{
    [Test]
    public async Task AnEstimateEqualsTheCommandAtThatInstantAndChangesNothing()
    {
        var planned = new NeedsWorld();
        var actual = new NeedsWorld();
        var one = planned.SpawnCharacter(hunger: 30, exercise: 20, social: 30, food: 50);
        var other = actual.SpawnCharacter(hunger: 30, exercise: 20, social: 30, food: 50);
        planned.Advance(10);
        actual.Advance(10);
        var state = planned.Hungry(one);
        var at = At(5_000);

        var meal = planned.Clock.Execute(planned.Hunger.Estimate, new NeedEstimateQuery<Nutrition>(one, new(10), at));
        var workout = planned.Clock.Execute(planned.Exercise.Estimate, new NeedEstimateQuery<Workout>(one, new(15), at));
        var contact = planned.Clock.Execute(planned.Social.Estimate, new NeedEstimateQuery<Contact>(one, new(500), at));
        await Assert.That((planned.Clock.Now, planned.Hungry(one))).IsEqualTo((At(10), state));
        await Assert.That(planned.Runtime.Groups[0].Storage.Pending).IsEqualTo(0);

        actual.Advance(4_990);
        await Assert.That(actual.Hunger(other)).IsEqualTo(meal.Before.Deprivation);
        actual.Clock.Execute(actual.Eat, new Meal(other, other, 50));
        actual.Clock.Execute(actual.Exercise.Satisfy, new NeedSatisfaction<Workout>(other, new(15)));
        actual.Clock.Execute(actual.Social.Satisfy, new NeedSatisfaction<Contact>(other, new(500)));
        await Assert.That((meal.After.At, meal.After.Deprivation)).IsEqualTo((at, actual.Hunger(other)));
        await Assert.That(workout.After.Deprivation).IsEqualTo(actual.Restlessness(other));
        // Saturated at the lower bound.
        await Assert.That((contact.After.Deprivation, actual.Loneliness(other))).IsEqualTo((0d, 0d));
        await Assert.That(meal.After.Motivation).IsEqualTo(meal.After.Deprivation * meal.After.Deprivation / 100).Within(Tolerance);

        // The estimate is of the need only: the same meal without food is refused for its resource.
        var again = actual.Clock.Execute(actual.Hunger.Estimate, new NeedEstimateQuery<Nutrition>(other, new(10)));
        await Assert.That(again.IsAvailable).IsTrue();
        await Assert.That(actual.Clock.Execute(actual.Eat, new Meal(other, other, 50)).Reason).IsEqualTo(QuantityRejection.Insufficient);
    }

    [Test]
    [Arguments("hunger")]
    [Arguments("exercise")]
    [Arguments("social")]
    public async Task APredictedCrossingIsTheFirstMicrosecondAtOrAbove(string need)
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: 30);
        world.Advance(100);
        Func<ThresholdPrediction> predict;
        Func<SimulationInstant, double> value;
        switch (need)
        {
            case "hunger":
                predict = () => world.Clock.Execute(world.Hunger.Predict, new ThresholdQuery(id, 70));
                value = at => world.Hunger(id, at);
                break;
            case "exercise":
                predict = () => world.Clock.Execute(world.Exercise.Predict, new ThresholdQuery(id, 70));
                value = at => world.Restlessness(id, at);
                break;
            default:
                predict = () => world.Clock.Execute(world.Social.Predict, new ThresholdQuery(id, 70));
                value = at => world.Loneliness(id, at);
                break;
        }

        var prediction = predict();

        // The exact crossing, solved by hand for each form.
        var seconds = need switch
        {
            "hunger" => 60 / 0.003,
            "exercise" => Math.Log(80d / 30) / 0.000_05,
            _ => (-0.001 + Math.Sqrt((0.001 * 0.001) + (2 * 0.000_000_1 * 40))) / 0.000_000_1,
        };
        await Assert.That((prediction.Outcome, prediction.EvaluatedAt)).IsEqualTo((ThresholdOutcome.Predicted, At(100)));
        await Assert.That(prediction.At.Ticks / 1e6).IsEqualTo(seconds).Within(1e-4);
        await Assert.That(value(prediction.At)).IsGreaterThanOrEqualTo(70d);
        await Assert.That(value(new(prediction.At.Ticks - 1))).IsLessThan(70d);
        world.Clock.AdvanceTo(prediction.At);
        var reached = predict();
        await Assert.That((reached.Outcome, reached.At)).IsEqualTo((ThresholdOutcome.AlreadyReached, prediction.At));
    }

    [Test]
    public async Task ReachedNeverAndUnknownAreDistinct()
    {
        var world = new NeedsWorld();
        var id = world.SpawnCharacter(hunger: 10, exercise: 20, social: null);
        ThresholdPrediction Hunger(double threshold) => world.Clock.Execute(world.Hunger.Predict, new ThresholdQuery(id, threshold));
        ThresholdPrediction Exercise(double threshold) => world.Clock.Execute(world.Exercise.Predict, new ThresholdQuery(id, threshold));

        await Assert.That(Hunger(10).Outcome).IsEqualTo(ThresholdOutcome.AlreadyReached);
        await Assert.That(Hunger(100).Outcome).IsEqualTo(ThresholdOutcome.Predicted);
        await Assert.That(Hunger(100.5).Outcome).IsEqualTo(ThresholdOutcome.NoCrossing);
        world.Clock.Execute(world.Hunger.Change, new NeedChange<HungerPace>(id, new(0)));
        await Assert.That(Hunger(10.5).Outcome).IsEqualTo(ThresholdOutcome.NoCrossing);
        // The exponential approaches 100 and never mathematically arrives: not claimed either way.
        var asymptote = Exercise(100);
        await Assert.That((asymptote.Outcome, asymptote.Reason)).IsEqualTo((ThresholdOutcome.Unknown, (string?)null));
        foreach (var bad in new[] { -1, double.NaN, double.PositiveInfinity })
        {
            await Assert.That((Hunger(bad).Outcome, Hunger(bad).Reason)).IsEqualTo((ThresholdOutcome.Unknown, NeedRejection.Input));
        }

        var missing = world.Clock.Execute(world.Social.Predict, new ThresholdQuery(id, 1));
        await Assert.That((missing.Outcome, missing.Reason)).IsEqualTo((ThresholdOutcome.Unknown, NeedRejection.Missing));
    }
}
