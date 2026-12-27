namespace Engine.Simulation;

/// <summary>
/// Derived state that depends on several component stores of one world. Every write of an input store is
/// journaled (there is no immediate or deferred bypass), must claim the whole store and must claim reads of
/// every other input, so that admission serializes writers against readers of the derived state.
/// </summary>
internal abstract class CommitParticipant(params Store[] inputs)
{
    public Store[] Inputs { get; } = inputs;

    /// <summary>
    /// Derives what publication will need from the values before and after the scope. It may fail, which
    /// refuses the commit; it must not change anything observable.
    /// </summary>
    public abstract void Collect(Frame frame);

    /// <summary>Publishes what was collected. Cannot fail and allocates nothing.</summary>
    public abstract void Publish();
}
