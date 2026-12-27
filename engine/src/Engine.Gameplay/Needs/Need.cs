using System.Globalization;
using Engine.Simulation;

namespace Engine.Gameplay.Needs;

public static class NeedRejection
{
    /// <summary>The subject is stale, destroyed, of another world or default.</summary>
    public const string Subject = "need.subject";

    /// <summary>A live subject without this need. It is not a need with zero deprivation.</summary>
    public const string Missing = "need.missing";

    public const string Attached = "need.attached";

    /// <summary>A temporary condition is owned; it is released before anything else changes conditions.</summary>
    public const string Held = "need.held";

    /// <summary>An instant before the current semantic time.</summary>
    public const string Time = "need.time";

    public const string Input = "need.input";

    /// <summary>Stored or proposed state the definition cannot use.</summary>
    public const string State = "need.state";

    /// <summary>An authored function returned something out of bounds; nothing was committed from it.</summary>
    public const string Result = "need.result";
}

/// <param name="Subject">Whose need.</param>
/// <param name="At">The instant to evaluate; the current semantic time when absent.</param>
public readonly record struct NeedQuery(EntityId Subject, SimulationInstant? At = null);

/// <summary>A detached evaluation. Nothing was written to produce it.</summary>
/// <param name="Need">The authored name.</param>
/// <param name="Subject">Whose need.</param>
/// <param name="At">
/// The instant evaluated. A later instant than now assumes that the progression conditions stay as they are.
/// </param>
/// <param name="Deprivation">NaN when unavailable.</param>
/// <param name="Motivation">NaN when unavailable.</param>
/// <param name="Temporary">The current conditions are temporary: their owner may release them before <see cref="At"/>.</param>
/// <param name="Reason">Why there is no value, or null.</param>
public readonly record struct NeedReading(
    string Need,
    EntityId Subject,
    SimulationInstant At,
    double Deprivation,
    double Motivation,
    bool Temporary,
    string? Reason)
{
    public bool IsAvailable => Reason is null;
}

/// <param name="Subject">Whose need.</param>
/// <param name="Input">The proposed satisfaction.</param>
/// <param name="At">When it would happen; the current semantic time when absent.</param>
public readonly record struct NeedEstimateQuery<TInput>(EntityId Subject, TInput Input, SimulationInstant? At = null)
    where TInput : unmanaged;

/// <summary>
/// What one satisfaction at <c>At</c> would do if the progression conditions stay unchanged until then. It
/// says nothing about whether the command's other requirements, such as resources, will be met.
/// </summary>
public readonly record struct NeedEstimate(NeedReading Before, NeedReading After)
{
    public bool IsAvailable => Before.IsAvailable && After.IsAvailable;
}

public enum ThresholdOutcome
{
    Unknown,
    AlreadyReached,
    Predicted,

    /// <summary>No representable instant reaches it under unchanged conditions.</summary>
    NoCrossing,
}

/// <param name="Subject">Whose need.</param>
/// <param name="Threshold">Reached when deprivation is at or above it.</param>
public readonly record struct ThresholdQuery(EntityId Subject, double Threshold);

/// <param name="Outcome">See <see cref="ThresholdOutcome"/>.</param>
/// <param name="At">
/// For <c>Predicted</c>, the first microsecond instant whose computed deprivation is at or above the threshold;
/// for <c>AlreadyReached</c>, the evaluation instant; otherwise zero.
/// </param>
/// <param name="EvaluatedAt">The current semantic time of the answer.</param>
/// <param name="Temporary">The conditions assumed are temporary.</param>
/// <param name="Reason">Why nothing is known, or null.</param>
public readonly record struct ThresholdPrediction(
    ThresholdOutcome Outcome,
    SimulationInstant At,
    SimulationInstant EvaluatedAt,
    bool Temporary,
    string? Reason);

public readonly record struct NeedAttachment<TState>(EntityId Subject, TState State)
    where TState : unmanaged;

public readonly record struct NeedSatisfaction<TInput>(EntityId Subject, TInput Input)
    where TInput : unmanaged;

public readonly record struct NeedChange<TCondition>(EntityId Subject, TCondition Condition)
    where TCondition : unmanaged;

/// <param name="Subject">Whose need.</param>
/// <param name="Owner">The authored token of whoever holds the temporary condition.</param>
/// <param name="Condition">What applies until the release.</param>
public readonly record struct NeedHoldRequest<TCondition>(EntityId Subject, long Owner, TCondition Condition)
    where TCondition : unmanaged;

public readonly record struct NeedRelease(EntityId Subject, long Owner);

/// <summary>The one temporary condition of a subject, and what it replaced.</summary>
public readonly record struct NeedHold<TCondition>(long Owner, TCondition Previous)
    where TCondition : unmanaged;

/// <summary>
/// One need composed into a world: its sparse state store and the typed operations over it. Construct once at
/// world construction. It adds no authority, schedule or registry, and no need is updated periodically:
/// deprivation is calculated when it is asked for.
/// </summary>
public sealed class Need<TState, TCondition, TInput>
    where TState : unmanaged
    where TCondition : unmanaged, IEquatable<TCondition>
    where TInput : unmanaged
{
    public Need(SimulationWorld world, NeedDefinition<TState, TCondition, TInput> definition)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(definition);
        Definition = definition;
        var name = $"need.{definition.Name}";
        Store = world.RegisterComponent<TState>(name);
        Holds = world.RegisterComponent<NeedHold<TCondition>>($"{name}.hold");

        var read = AccessSet.Of(Access.Read(Store), Access.Read(Holds));
        var write = AccessSet.Of(Access.Write(Store));
        var guarded = AccessSet.Of(Access.Write(Store), Access.Read(Holds));
        var holding = AccessSet.Of(Access.Write(Store), Access.Structure(Holds));

        Applicable = Operation.Define<EntityId, bool>(
            $"{name}.applicable",
            AccessSet.Of(Access.Read(Store)),
            (context, subject) => context.IsAlive(subject) && context.Read(Store).Has(subject));
        Read = Operation.Define<NeedQuery, NeedReading>($"{name}.read", read, ReadBody);
        Estimate = Operation.Define<NeedEstimateQuery<TInput>, NeedEstimate>($"{name}.estimate", read, EstimateBody);
        Predict = Operation.Define<ThresholdQuery, ThresholdPrediction>($"{name}.predict", read, PredictBody);
        Attach = Composed.Atomic<NeedAttachment<TState>>($"{name}.attach", AccessSet.Of(Access.Structure(Store)), AttachBody);
        Detach = Composed.Atomic<EntityId>($"{name}.detach", AccessSet.Of(Access.Structure(Store), Access.Read(Holds)), DetachBody);
        Satisfy = Composed.Atomic<NeedSatisfaction<TInput>>($"{name}.satisfy", write, SatisfyBody);
        Change = Composed.Atomic<NeedChange<TCondition>>($"{name}.change", guarded, ChangeBody);
        Rebase = Composed.Atomic<EntityId>($"{name}.rebase", write, RebaseBody);
        Hold = Composed.Atomic<NeedHoldRequest<TCondition>>($"{name}.hold", holding, HoldBody);
        Release = Composed.Atomic<NeedRelease>($"{name}.release", holding, ReleaseBody);
    }

    public NeedDefinition<TState, TCondition, TInput> Definition { get; }

    /// <summary>Sparse membership. Trusted low level writes are not intercepted.</summary>
    public ComponentStore<TState> Store { get; }

    public ComponentStore<NeedHold<TCondition>> Holds { get; }

    public Operation<EntityId, bool> Applicable { get; }

    public Operation<NeedQuery, NeedReading> Read { get; }

    public Operation<NeedEstimateQuery<TInput>, NeedEstimate> Estimate { get; }

    public Operation<ThresholdQuery, ThresholdPrediction> Predict { get; }

    public Operation<NeedAttachment<TState>, CommitResult> Attach { get; }

    public Operation<EntityId, CommitResult> Detach { get; }

    public Operation<NeedSatisfaction<TInput>, CommitResult> Satisfy { get; }

    /// <summary>Settles the old conditions up to now, then applies new ones. The same condition changes nothing.</summary>
    public Operation<NeedChange<TCondition>, CommitResult> Change { get; }

    /// <summary>Moves the baseline to now without changing the progression.</summary>
    public Operation<EntityId, CommitResult> Rebase { get; }

    /// <summary>Applies a temporary condition under one owner. A second hold is refused.</summary>
    public Operation<NeedHoldRequest<TCondition>, CommitResult> Hold { get; }

    /// <summary>
    /// Settles the temporary condition up to now and restores the previous one. Accepts what is already
    /// released, another owner's hold and a destroyed or detached subject, all without effect.
    /// </summary>
    public Operation<NeedRelease, CommitResult> Release { get; }

    /// <summary>Registers this need's description from its actual operations.</summary>
    public void Describe(CapabilityCatalog.Registration catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var definition = Definition;
        var thresholds = definition.PredictsThresholds ? "rising threshold" : "no threshold prediction";
        catalog.Capability($"need.{definition.Name}", $"The '{definition.Name}' need.", capability => capability
            .Applies(Applicable, "The live entity has this need. An entity without it has no deprivation value, not zero.")
            .Configured(
                $"unit: {definition.Unit}",
                string.Create(CultureInfo.InvariantCulture, $"deprivation bounds: 0..{definition.Maximum}"),
                $"state: {Metadata.TypeName(typeof(TState))}",
                $"condition: {Metadata.TypeName(typeof(TCondition))}",
                $"satisfaction input: {Metadata.TypeName(typeof(TInput))}")
            .Guarantees(
                $"progression: {definition.Progression}",
                $"motivation: {definition.Motivation}",
                $"estimates: current reading, future reading, one satisfaction, {thresholds}",
                "Future values assume unchanged progression conditions.",
                "Queries write nothing; no periodic update or scheduled request exists.")
            .Query(Read, "Deprivation and motivation now or at a later instant.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Time, NeedRejection.State, NeedRejection.Result)
            .Query(Estimate, "Before and after one proposed satisfaction at an instant.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Time, NeedRejection.Input, NeedRejection.State, NeedRejection.Result)
            .Query(Predict, "When deprivation first reaches a threshold.", nameof(ThresholdOutcome.AlreadyReached), nameof(ThresholdOutcome.Predicted), nameof(ThresholdOutcome.NoCrossing), nameof(ThresholdOutcome.Unknown))
            .Command(Attach, "Give a subject this need.", NeedRejection.Subject, NeedRejection.Attached, NeedRejection.State, NeedRejection.Result)
            .Command(Detach, "Remove the need.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Held)
            .Command(Satisfy, "Settle progression to now and apply a satisfaction.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Input, NeedRejection.State, NeedRejection.Result)
            .Command(Change, "Settle progression to now and change its conditions.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Input, NeedRejection.Held, NeedRejection.State, NeedRejection.Result)
            .Command(Rebase, "Move the baseline to now.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.State, NeedRejection.Result)
            .Command(Hold, "Apply a temporary condition under one owner.", NeedRejection.Subject, NeedRejection.Missing, NeedRejection.Input, NeedRejection.Held, NeedRejection.State, NeedRejection.Result)
            .Command(Release, "Restore the condition a hold replaced.", NeedRejection.State, NeedRejection.Result));
    }

    /// <summary>Evaluation of one state, shared by every query and command. Null reason means usable.</summary>
    private string? Value(in TState state, SimulationInstant at, out double deprivation)
    {
        deprivation = Definition.Evaluate(in state, at);
        // False for NaN as well.
        return deprivation >= 0 && deprivation <= Definition.Maximum ? null : NeedRejection.Result;
    }

    /// <summary>Stored state is usable at <paramref name="now"/>.</summary>
    private string? Check(in TState state, SimulationInstant now)
    {
        if (!Definition.IsValid(in state))
        {
            return NeedRejection.State;
        }

        var since = Definition.BaselineOf(in state);
        return since.Ticks >= 0 && since <= now ? null : NeedRejection.State;
    }

    /// <summary>A state an authored function proposes at <paramref name="now"/>.</summary>
    private string? CheckResult(in TState next, SimulationInstant now) =>
        !Definition.IsValid(in next) || Definition.BaselineOf(in next) != now ? NeedRejection.Result : Value(in next, now, out _);

    /// <summary>
    /// A state about to become authoritative also needs a finite motivation, as a reading of it does. A state
    /// that is only an intermediate step is not asked for one.
    /// </summary>
    private string? CheckMotivation(in TState next, SimulationInstant now)
    {
        if (Value(in next, now, out var deprivation) is { } reason)
        {
            return reason;
        }

        return double.IsFinite(Definition.Motivate(in next, deprivation)) ? null : NeedRejection.Result;
    }

    private string? Settle(in TState state, SimulationInstant now, out TState rebased)
    {
        rebased = state;
        if ((Check(in state, now) ?? Value(in state, now, out _)) is { } reason)
        {
            return reason;
        }

        rebased = Definition.Rebase(in state, now);
        return CheckResult(in rebased, now);
    }

    private string? Satisfied(in TState state, SimulationInstant at, in TInput input, out TState next)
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

    private string? Changed(in TState state, SimulationInstant now, in TCondition condition, out TState next)
    {
        next = state;
        if (Settle(in state, now, out var rebased) is { } reason)
        {
            return reason;
        }

        next = Definition.WithCondition(in rebased, in condition);
        return CheckResult(in next, now) ?? CheckMotivation(in next, now);
    }

    private NeedReading Unavailable(EntityId subject, SimulationInstant at, string reason) =>
        new(Definition.Name, subject, at, double.NaN, double.NaN, false, reason);

    private NeedReading Reading(EntityId subject, in TState state, SimulationInstant at, bool temporary)
    {
        if (Value(in state, at, out var deprivation) is { } reason)
        {
            return Unavailable(subject, at, reason);
        }

        var motivation = Definition.Motivate(in state, deprivation);
        return double.IsFinite(motivation)
            ? new(Definition.Name, subject, at, deprivation, motivation, temporary, null)
            : Unavailable(subject, at, NeedRejection.Result);
    }

    private string? Find(SimContext context, EntityId subject, SimulationInstant at, out TState state)
    {
        state = default;
        if (!context.IsAlive(subject))
        {
            return NeedRejection.Subject;
        }

        if (!context.Read(Store).TryGet(subject, out state))
        {
            return NeedRejection.Missing;
        }

        return at < context.Now ? NeedRejection.Time : Check(in state, context.Now);
    }

    private NeedReading ReadBody(SimContext context, NeedQuery query)
    {
        var at = query.At ?? context.Now;
        return Find(context, query.Subject, at, out var state) is { } reason
            ? Unavailable(query.Subject, at, reason)
            : Reading(query.Subject, in state, at, context.Read(Holds).Has(query.Subject));
    }

    private NeedEstimate EstimateBody(SimContext context, NeedEstimateQuery<TInput> query)
    {
        var at = query.At ?? context.Now;
        if (Find(context, query.Subject, at, out var state) is { } reason)
        {
            var none = Unavailable(query.Subject, at, reason);
            return new(none, none);
        }

        var temporary = context.Read(Holds).Has(query.Subject);
        var before = Reading(query.Subject, in state, at, temporary);
        return new(
            before,
            Satisfied(in state, at, query.Input, out var next) is { } refused
                ? Unavailable(query.Subject, at, refused)
                : Reading(query.Subject, in next, at, temporary));
    }

    private ThresholdPrediction PredictBody(SimContext context, ThresholdQuery query)
    {
        var now = context.Now;
        ThresholdPrediction Unknown(string? reason, bool temporary = false) => new(ThresholdOutcome.Unknown, default, now, temporary, reason);

        if (Find(context, query.Subject, now, out var state) is { } reason)
        {
            return Unknown(reason);
        }

        var threshold = query.Threshold;
        if (!double.IsFinite(threshold) || threshold < 0)
        {
            return Unknown(NeedRejection.Input);
        }

        var temporary = context.Read(Holds).Has(query.Subject);
        if (Value(in state, now, out var current) is { } invalid)
        {
            return Unknown(invalid, temporary);
        }

        if (current >= threshold)
        {
            return new(ThresholdOutcome.AlreadyReached, now, now, temporary, null);
        }

        // The bound justifies this for every definition.
        if (threshold > Definition.Maximum)
        {
            return new(ThresholdOutcome.NoCrossing, default, now, temporary, null);
        }

        if (!Definition.PredictsThresholds || Definition.Threshold(in state, threshold) != ThresholdSupport.Rising)
        {
            return Unknown(null, temporary);
        }

        if (Value(in state, new SimulationInstant(long.MaxValue), out var last) is { } unusable)
        {
            return Unknown(unusable, temporary);
        }

        if (last < threshold)
        {
            return new(ThresholdOutcome.NoCrossing, default, now, temporary, null);
        }

        // Bisection over whole microseconds of the same function execution uses: below at low, reached at high.
        var low = now.Ticks;
        var high = long.MaxValue;
        while (high - low > 1)
        {
            var middle = low + ((high - low) / 2);
            if (Value(in state, new SimulationInstant(middle), out var value) is { } failed)
            {
                return Unknown(failed, temporary);
            }

            if (value >= threshold)
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return new(ThresholdOutcome.Predicted, new SimulationInstant(high), now, temporary, null);
    }

    private Decision AttachBody(SimContext context, NeedAttachment<TState> attach)
    {
        if (!context.IsAlive(attach.Subject))
        {
            return Decision.Reject(NeedRejection.Subject);
        }

        var states = context.Write(Store);
        if (states.Has(attach.Subject))
        {
            return Decision.Reject(NeedRejection.Attached);
        }

        var state = attach.State;
        if ((Check(in state, context.Now) ?? CheckMotivation(in state, context.Now)) is { } reason)
        {
            return Decision.Reject(reason);
        }

        states.Add(attach.Subject, state);
        return Decision.Commit;
    }

    private Decision DetachBody(SimContext context, EntityId subject)
    {
        if (!context.IsAlive(subject))
        {
            return Decision.Reject(NeedRejection.Subject);
        }

        if (context.Read(Holds).Has(subject))
        {
            return Decision.Reject(NeedRejection.Held);
        }

        var states = context.Write(Store);
        if (!states.Has(subject))
        {
            return Decision.Reject(NeedRejection.Missing);
        }

        states.Remove(subject);
        return Decision.Commit;
    }

    private Decision SatisfyBody(SimContext context, NeedSatisfaction<TInput> args)
    {
        if (Find(context, args.Subject, context.Now, out var state) is { } reason)
        {
            return Decision.Reject(reason);
        }

        if (Satisfied(in state, context.Now, args.Input, out var next) is { } refused)
        {
            return Decision.Reject(refused);
        }

        context.Write(Store).Set(args.Subject, next);
        return Decision.Commit;
    }

    private Decision ChangeBody(SimContext context, NeedChange<TCondition> args)
    {
        if (Find(context, args.Subject, context.Now, out var state) is { } reason)
        {
            return Decision.Reject(reason);
        }

        var condition = args.Condition;
        if (!Definition.AcceptsCondition(in condition))
        {
            return Decision.Reject(NeedRejection.Input);
        }

        if (context.Read(Holds).Has(args.Subject))
        {
            return Decision.Reject(NeedRejection.Held);
        }

        // Not rebasing for nothing keeps unchanged progression free of rounding.
        if (Definition.ConditionOf(in state).Equals(condition))
        {
            return Decision.Commit;
        }

        if (Changed(in state, context.Now, in condition, out var next) is { } refused)
        {
            return Decision.Reject(refused);
        }

        context.Write(Store).Set(args.Subject, next);
        return Decision.Commit;
    }

    private Decision RebaseBody(SimContext context, EntityId subject)
    {
        if (Find(context, subject, context.Now, out var state) is { } reason)
        {
            return Decision.Reject(reason);
        }

        if ((Settle(in state, context.Now, out var rebased) ?? CheckMotivation(in rebased, context.Now)) is { } refused)
        {
            return Decision.Reject(refused);
        }

        context.Write(Store).Set(subject, rebased);
        return Decision.Commit;
    }

    private Decision HoldBody(SimContext context, NeedHoldRequest<TCondition> args)
    {
        if (Find(context, args.Subject, context.Now, out var state) is { } reason)
        {
            return Decision.Reject(reason);
        }

        var condition = args.Condition;
        if (!Definition.AcceptsCondition(in condition))
        {
            return Decision.Reject(NeedRejection.Input);
        }

        var holds = context.Write(Holds);
        if (holds.Has(args.Subject))
        {
            return Decision.Reject(NeedRejection.Held);
        }

        if (Changed(in state, context.Now, in condition, out var next) is { } refused)
        {
            return Decision.Reject(refused);
        }

        holds.Add(args.Subject, new(args.Owner, Definition.ConditionOf(in state)));
        context.Write(Store).Set(args.Subject, next);
        return Decision.Commit;
    }

    private Decision ReleaseBody(SimContext context, NeedRelease args)
    {
        if (!context.IsAlive(args.Subject))
        {
            return Decision.Commit;
        }

        var holds = context.Write(Holds);
        if (!holds.TryGet(args.Subject, out var hold) || hold.Owner != args.Owner)
        {
            return Decision.Commit;
        }

        var states = context.Write(Store);
        if (states.TryGet(args.Subject, out var state))
        {
            var previous = hold.Previous;
            if (Changed(in state, context.Now, in previous, out var next) is { } refused)
            {
                return Decision.Reject(refused);
            }

            states.Set(args.Subject, next);
        }

        holds.Remove(args.Subject);
        return Decision.Commit;
    }
}
