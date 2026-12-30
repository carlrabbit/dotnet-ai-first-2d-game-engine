using Engine.Simulation;

namespace Engine.Gameplay.Needs;

/// <summary>
/// A detached need: captured state, the semantic instant of the projection and whether its conditions are
/// temporary. It holds no store or context, so planning can copy and change it freely.
/// </summary>
public readonly record struct NeedProjection<TState>(TState State, SimulationInstant At, bool Held)
    where TState : unmanaged;

/// <summary>
/// The checked state in, state out arithmetic of one authored need. The commands of <c>Need</c> and every
/// estimate use it, so a projection and the command it predicts cannot differ in mathematics. A refusal leaves
/// the projection as it was. Projected conditions are assumptions: nothing here observes a later change.
/// </summary>
public sealed class NeedProjector<TState, TCondition, TInput>
    where TState : unmanaged
    where TCondition : unmanaged, IEquatable<TCondition>
    where TInput : unmanaged
{
    public NeedProjector(NeedDefinition<TState, TCondition, TInput> definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
    }

    public NeedDefinition<TState, TCondition, TInput> Definition { get; }

    /// <summary>Null when the committed state is usable at <paramref name="now"/>.</summary>
    public string? TryCapture(in TState state, SimulationInstant now, bool held, out NeedProjection<TState> projection)
    {
        projection = new(state, now, held);
        return Check(in state, now) ?? Value(in state, now, out _);
    }

    /// <summary>Moves the projection's clock only; state and baseline are unchanged.</summary>
    public string? TryAdvance(ref NeedProjection<TState> projection, SimulationInstant at)
    {
        if (at < projection.At)
        {
            return NeedRejection.Time;
        }

        var state = projection.State;
        if (Value(in state, at, out _) is { } reason)
        {
            return reason;
        }

        projection = projection with { At = at };
        return null;
    }

    public string? TryEvaluate(in NeedProjection<TState> projection, out double deprivation, out double motivation)
    {
        motivation = double.NaN;
        var state = projection.State;
        if (Value(in state, projection.At, out deprivation) is { } reason)
        {
            deprivation = double.NaN;
            return reason;
        }

        motivation = Definition.Motivate(in state, deprivation);
        return double.IsFinite(motivation) ? null : NeedRejection.Result;
    }

    public string? TrySatisfy(ref NeedProjection<TState> projection, in TInput input)
    {
        var state = projection.State;
        if (Satisfied(in state, projection.At, in input, out var next) is { } reason)
        {
            return reason;
        }

        projection = projection with { State = next };
        return null;
    }

    public string? TryChange(ref NeedProjection<TState> projection, in TCondition condition)
    {
        if (!Definition.AcceptsCondition(in condition))
        {
            return NeedRejection.Input;
        }

        if (projection.Held)
        {
            return NeedRejection.Held;
        }

        var state = projection.State;
        if (Definition.ConditionOf(in state).Equals(condition))
        {
            return null;
        }

        if (Changed(in state, projection.At, in condition, out var next) is { } reason)
        {
            return reason;
        }

        projection = projection with { State = next };
        return null;
    }

    /// <summary>Evaluation of one state, shared by every query and command. Null reason means usable.</summary>
    internal string? Value(in TState state, SimulationInstant at, out double deprivation)
    {
        deprivation = Definition.Evaluate(in state, at);
        // False for NaN as well.
        return deprivation >= 0 && deprivation <= Definition.Maximum ? null : NeedRejection.Result;
    }

    /// <summary>Stored state is usable at <paramref name="now"/>.</summary>
    internal string? Check(in TState state, SimulationInstant now)
    {
        if (!Definition.IsValid(in state))
        {
            return NeedRejection.State;
        }

        var since = Definition.BaselineOf(in state);
        return since.Ticks >= 0 && since <= now ? null : NeedRejection.State;
    }

    /// <summary>A state an authored function proposes at <paramref name="now"/>.</summary>
    internal string? CheckResult(in TState next, SimulationInstant now) =>
        !Definition.IsValid(in next) || Definition.BaselineOf(in next) != now ? NeedRejection.Result : Value(in next, now, out _);

    /// <summary>
    /// A state about to become authoritative also needs a finite motivation, as a reading of it does. A state
    /// that is only an intermediate step is not asked for one.
    /// </summary>
    internal string? CheckMotivation(in TState next, SimulationInstant now)
    {
        if (Value(in next, now, out var deprivation) is { } reason)
        {
            return reason;
        }

        return double.IsFinite(Definition.Motivate(in next, deprivation)) ? null : NeedRejection.Result;
    }

    internal string? Settle(in TState state, SimulationInstant now, out TState rebased)
    {
        rebased = state;
        if ((Check(in state, now) ?? Value(in state, now, out _)) is { } reason)
        {
            return reason;
        }

        rebased = Definition.Rebase(in state, now);
        return CheckResult(in rebased, now);
    }

    internal string? Satisfied(in TState state, SimulationInstant at, in TInput input, out TState next)
    {
        next = state;
        if (!Definition.AcceptsInput(in input))
        {
            return NeedRejection.Input;
        }

        if (Settle(in state, at, out var rebased) is { } reason)
        {
            return reason;
        }

        next = Definition.Satisfy(in rebased, in input);
        return CheckResult(in next, at) ?? CheckMotivation(in next, at);
    }

    internal string? Changed(in TState state, SimulationInstant now, in TCondition condition, out TState next)
    {
        next = state;
        if (Settle(in state, now, out var rebased) is { } reason)
        {
            return reason;
        }

        next = Definition.WithCondition(in rebased, in condition);
        return CheckResult(in next, now) ?? CheckMotivation(in next, now);
    }
}
