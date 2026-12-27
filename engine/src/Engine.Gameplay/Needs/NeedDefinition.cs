using Engine.Simulation;

namespace Engine.Gameplay.Needs;

// Authoring. A need definition is the immutable, shared description of one kind of motivational state: its
// unit and bounds, and the pure functions of its progression and satisfaction. Individual state is an
// unmanaged record in that need's own component store.

/// <summary>What a definition can say about a rising threshold for one individual's state.</summary>
public enum ThresholdSupport
{
    /// <summary>No reliable prediction: the answer is <see cref="ThresholdOutcome.Unknown"/>.</summary>
    Unsupported,

    /// <summary>
    /// From this state the computed deprivation never decreases under unchanged conditions, so the first
    /// instant at or above the threshold can be found with <see cref="NeedDefinition{TState, TCondition, TInput}.Evaluate"/>.
    /// </summary>
    Rising,
}

/// <summary>
/// One authored kind of need. Every function must be pure: its result depends only on its arguments and the
/// definition's immutable data. They run inside admitted operations and read-only estimates alike, so an
/// estimate and the command it predicts cannot differ in mathematics. Implement as a sealed type.
/// </summary>
/// <typeparam name="TState">
/// Sufficient authoritative state: baseline value, its instant, the progression conditions and whatever
/// history a nonlinear function needs to be evaluated again from a new baseline.
/// </typeparam>
/// <typeparam name="TCondition">The progression conditions that gameplay can change.</typeparam>
/// <typeparam name="TInput">What one satisfaction is made of.</typeparam>
public abstract class NeedDefinition<TState, TCondition, TInput> : IDefinition
    where TState : unmanaged
    where TCondition : unmanaged, IEquatable<TCondition>
    where TInput : unmanaged
{
    /// <param name="name">Stable authored name.</param>
    /// <param name="unit">What one unit of deprivation means.</param>
    /// <param name="maximum">Deprivation lies in <c>0..maximum</c>.</param>
    /// <param name="progression">The exact progression and satisfaction semantics, for discovery.</param>
    /// <param name="motivation">What the authored motivation value means, for discovery.</param>
    protected NeedDefinition(string name, string unit, double maximum, string progression, string motivation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        ArgumentException.ThrowIfNullOrWhiteSpace(progression);
        ArgumentException.ThrowIfNullOrWhiteSpace(motivation);
        if (!double.IsFinite(maximum) || maximum <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximum), maximum, "The maximum is positive and finite.");
        }

        Name = name;
        Unit = unit;
        Maximum = maximum;
        Progression = progression;
        Motivation = motivation;
    }

    public string Name { get; }

    public string Unit { get; }

    public double Maximum { get; }

    public string Progression { get; }

    public string Motivation { get; }

    /// <summary>Whether thresholds are predicted at all. Unless true, <see cref="Threshold"/> is not asked; discovery says so.</summary>
    public virtual bool PredictsThresholds => false;

    /// <summary>Configuration and state are usable: ids known, numbers finite and in range.</summary>
    public abstract bool IsValid(in TState state);

    /// <summary>The semantic instant the state was established at.</summary>
    public abstract SimulationInstant BaselineOf(in TState state);

    /// <summary>
    /// Deprivation at <paramref name="at"/>, never before the baseline, in <c>0..Maximum</c>. Must accept
    /// every later representable instant without overflow.
    /// </summary>
    public abstract double Evaluate(in TState state, SimulationInstant at);

    /// <summary>The same progression expressed from a new baseline at <paramref name="at"/>.</summary>
    public abstract TState Rebase(in TState state, SimulationInstant at);

    public abstract TCondition ConditionOf(in TState state);

    public abstract bool AcceptsCondition(in TCondition condition);

    /// <summary>Applied to state already rebased to the instant of the change.</summary>
    public abstract TState WithCondition(in TState rebased, in TCondition condition);

    public abstract bool AcceptsInput(in TInput input);

    /// <summary>Applied to state already rebased to the instant of the satisfaction.</summary>
    public abstract TState Satisfy(in TState rebased, in TInput input);

    /// <summary>Authored significance of a deprivation. Finite. It does not rank different needs.</summary>
    public virtual double Motivate(in TState state, double deprivation) => deprivation;

    public virtual ThresholdSupport Threshold(in TState state, double threshold) => ThresholdSupport.Unsupported;
}
