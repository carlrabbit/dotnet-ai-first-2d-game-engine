using Engine.Gameplay.Needs;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Three reference needs with different state and mathematics. Names, rates and policies are illustrations,
// not game rules, and nothing here requires a player character or a clone.

/// <summary>Shared configuration of how fast someone gets hungry and how much it matters to them.</summary>
public sealed record AppetiteDefinition(string Name, double PerSecond, double Urgency) : IDefinition;

public readonly record struct HungerState(
    DefinitionId<AppetiteDefinition> Appetite,
    double Value,
    double Pace,
    SimulationInstant Since);

/// <summary>A multiplier of the appetite's rate.</summary>
public readonly record struct HungerPace(double Factor);

public readonly record struct Nutrition(double Amount);

/// <summary>Linear: <c>min(100, value + rate * pace * seconds)</c>.</summary>
public sealed class HungerNeed : NeedDefinition<HungerState, HungerPace, Nutrition>
{
    private const double Limit = 1_000;

    public HungerNeed(DefinitionCatalog<AppetiteDefinition> appetites)
        : base(
            "hunger",
            "percent of an empty stomach",
            100,
            "linear: min(100, value + appetite rate * pace * elapsed seconds); eating subtracts nutrition, not below 0",
            "urgency * deprivation^2 / 100")
    {
        ArgumentNullException.ThrowIfNull(appetites);
        Appetites = appetites;
    }

    public DefinitionCatalog<AppetiteDefinition> Appetites { get; }

    public override bool PredictsThresholds => true;

    public static IEnumerable<string> Validate(AppetiteDefinition appetite)
    {
        ArgumentNullException.ThrowIfNull(appetite);
        if (appetite.PerSecond is not (>= 0 and <= Limit))
        {
            yield return "the rate is between 0 and 1000 per second";
        }

        if (appetite.Urgency is not (>= 0 and <= Limit))
        {
            yield return "the urgency is between 0 and 1000";
        }
    }

    public override bool IsValid(in HungerState state) =>
        Appetites.Contains(state.Appetite) && state.Value is >= 0 and <= 100 && state.Pace is >= 0 and <= Limit && state.Since.Ticks >= 0;

    public override SimulationInstant BaselineOf(in HungerState state) => state.Since;

    public override double Evaluate(in HungerState state, SimulationInstant at) =>
        Math.Min(Maximum, state.Value + (Appetites[state.Appetite].PerSecond * state.Pace * Seconds.Between(state.Since, at)));

    public override HungerState Rebase(in HungerState state, SimulationInstant at) =>
        state with { Value = Evaluate(in state, at), Since = at };

    public override HungerPace ConditionOf(in HungerState state) => new(state.Pace);

    public override bool AcceptsCondition(in HungerPace condition) => condition.Factor is >= 0 and <= Limit;

    public override HungerState WithCondition(in HungerState rebased, in HungerPace condition) => rebased with { Pace = condition.Factor };

    public override bool AcceptsInput(in Nutrition input) => input.Amount > 0 && double.IsFinite(input.Amount);

    public override HungerState Satisfy(in HungerState rebased, in Nutrition input) =>
        rebased with { Value = Math.Max(0, rebased.Value - input.Amount) };

    public override double Motivate(in HungerState state, double deprivation) =>
        Appetites[state.Appetite].Urgency * deprivation * deprivation / 100;

    public override ThresholdSupport Threshold(in HungerState state, double threshold) => ThresholdSupport.Rising;
}

public readonly record struct ExerciseState(double Value, double Restlessness, SimulationInstant Since, double Enthusiasm);

/// <summary>The rate, per second, at which the remaining distance to 100 closes.</summary>
public readonly record struct Restlessness(double PerSecond);

public readonly record struct Workout(double Relief);

/// <summary>
/// Saturating exponential: <c>100 - (100 - value) * exp(-restlessness * seconds)</c>. It approaches 100 without
/// mathematically reaching it, so a prediction of exactly 100 is not offered.
/// </summary>
public sealed class ExerciseNeed : NeedDefinition<ExerciseState, Restlessness, Workout>
{
    private const double Limit = 1_000;

    public ExerciseNeed()
        : base(
            "exercise",
            "percent of restlessness",
            100,
            "saturating exponential: 100 - (100 - value) * exp(-rate * elapsed seconds); a workout subtracts relief, not below 0",
            "enthusiasm * deprivation")
    {
    }

    public override bool PredictsThresholds => true;

    public override bool IsValid(in ExerciseState state) =>
        state.Value is >= 0 and <= 100 && state.Restlessness is >= 0 and <= Limit &&
        state.Enthusiasm is >= 0 and <= Limit && state.Since.Ticks >= 0;

    public override SimulationInstant BaselineOf(in ExerciseState state) => state.Since;

    public override double Evaluate(in ExerciseState state, SimulationInstant at)
    {
        var elapsed = Seconds.Between(state.Since, at);
        return elapsed == 0 ? state.Value : Maximum - ((Maximum - state.Value) * Math.Exp(-state.Restlessness * elapsed));
    }

    public override ExerciseState Rebase(in ExerciseState state, SimulationInstant at) =>
        state with { Value = Evaluate(in state, at), Since = at };

    public override Restlessness ConditionOf(in ExerciseState state) => new(state.Restlessness);

    public override bool AcceptsCondition(in Restlessness condition) => condition.PerSecond is >= 0 and <= Limit;

    public override ExerciseState WithCondition(in ExerciseState rebased, in Restlessness condition) =>
        rebased with { Restlessness = condition.PerSecond };

    public override bool AcceptsInput(in Workout input) => input.Relief > 0 && double.IsFinite(input.Relief);

    public override ExerciseState Satisfy(in ExerciseState rebased, in Workout input) =>
        rebased with { Value = Math.Max(0, rebased.Value - input.Relief) };

    public override double Motivate(in ExerciseState state, double deprivation) => state.Enthusiasm * deprivation;

    public override ThresholdSupport Threshold(in ExerciseState state, double threshold) =>
        threshold >= Maximum && state.Restlessness > 0 ? ThresholdSupport.Unsupported : ThresholdSupport.Rising;
}

/// <param name="Value">Loneliness at <paramref name="Since"/>.</param>
/// <param name="Since">Baseline.</param>
/// <param name="ContactAt">Origin of the isolation that makes loneliness accelerate; rebasing keeps it.</param>
/// <param name="Company">Scale of the progression: 1 alone, less in company.</param>
public readonly record struct SocialState(double Value, SimulationInstant Since, SimulationInstant ContactAt, double Company);

public readonly record struct Company(double Scale);

public readonly record struct Contact(double Relief);

/// <summary>
/// Accelerating: the rate is <c>base + acceleration * isolation seconds</c>, integrated from the baseline and
/// scaled by company. A contact relieves and ends the isolation.
/// </summary>
public sealed class SocialNeed : NeedDefinition<SocialState, Company, Contact>
{
    private const double Limit = 1_000;

    private readonly double _base;
    private readonly double _acceleration;

    public SocialNeed(double basePerSecond, double accelerationPerSecondSquared)
        : base(
            "social",
            "percent of loneliness",
            100,
            "accelerating: integral of company * (base + acceleration * isolation seconds); a contact subtracts relief and restarts isolation",
            "deprivation, counted twice above 50")
    {
        // Patterns, so that NaN of either sign is refused.
        if (basePerSecond is not (>= 0 and <= Limit))
        {
            throw new ArgumentOutOfRangeException(nameof(basePerSecond), basePerSecond, "The rate is between 0 and 1000 per second.");
        }

        if (accelerationPerSecondSquared is not (>= 0 and <= Limit))
        {
            throw new ArgumentOutOfRangeException(
                nameof(accelerationPerSecondSquared),
                accelerationPerSecondSquared,
                "The acceleration is between 0 and 1000 per second squared.");
        }
        _base = basePerSecond;
        _acceleration = accelerationPerSecondSquared;
    }

    public override bool PredictsThresholds => true;

    public override bool IsValid(in SocialState state) =>
        state.Value is >= 0 and <= 100 && state.Company is >= 0 and <= Limit &&
        state.ContactAt.Ticks >= 0 && state.ContactAt <= state.Since;

    public override SimulationInstant BaselineOf(in SocialState state) => state.Since;

    public override double Evaluate(in SocialState state, SimulationInstant at)
    {
        var elapsed = Seconds.Between(state.Since, at);
        var isolated = Seconds.Between(state.ContactAt, state.Since);
        var integral = elapsed * (_base + (_acceleration * (isolated + (elapsed / 2))));
        return Math.Min(Maximum, state.Value + (state.Company * integral));
    }

    public override SocialState Rebase(in SocialState state, SimulationInstant at) =>
        state with { Value = Evaluate(in state, at), Since = at };

    public override Company ConditionOf(in SocialState state) => new(state.Company);

    public override bool AcceptsCondition(in Company condition) => condition.Scale is >= 0 and <= Limit;

    public override SocialState WithCondition(in SocialState rebased, in Company condition) => rebased with { Company = condition.Scale };

    public override bool AcceptsInput(in Contact input) => input.Relief > 0 && double.IsFinite(input.Relief);

    public override SocialState Satisfy(in SocialState rebased, in Contact input) =>
        rebased with { Value = Math.Max(0, rebased.Value - input.Relief), ContactAt = rebased.Since };

    public override double Motivate(in SocialState state, double deprivation) => deprivation + Math.Max(0, deprivation - 50);

    public override ThresholdSupport Threshold(in SocialState state, double threshold) => ThresholdSupport.Rising;
}

internal static class Seconds
{
    /// <summary>Both instants are non-negative and ordered, so the difference cannot overflow.</summary>
    public static double Between(SimulationInstant earlier, SimulationInstant later) => (later.Ticks - earlier.Ticks) / 1_000_000d;
}
