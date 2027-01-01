using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>
/// The machine's record of one run somebody is interested in: which process it is, how it ended and who to
/// tell. It outlives the run until its owner forgets it, so a later run cannot be mistaken for it.
/// </summary>
public readonly record struct SynthesisReceipt(EntityId Owner, RequestHandle Process, SynthesisOutcome Outcome, ActivityWaiter Waiter);

/// <summary>
/// The synthesis domain's association with waiting activities. One owner per machine: a second watched start
/// is refused while the first owner lives and has not forgotten its receipt.
/// </summary>
public sealed class SynthesisReceipts
{
    private readonly ActivityNotifier _notifier;

    public SynthesisReceipts(SimulationWorld world, ActivityNotifier notifier)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(notifier);
        _notifier = notifier;
        Store = world.RegisterComponent<SynthesisReceipt>("synthesis-receipt");
        Access = AccessSet.Union(AccessSet.Of(Engine.Simulation.Access.Write(Store)), notifier.Access);
    }

    public ComponentStore<SynthesisReceipt> Store { get; }

    /// <summary>What a synthesis command that ends a run must include.</summary>
    public AccessSet Access { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Store);
    }

    /// <summary>In the commit that ends <paramref name="process"/>: keep the outcome and wake the waiter.</summary>
    internal void Finished(SimContext context, EntityId machine, RequestHandle process, SynthesisOutcome outcome)
    {
        var receipts = context.Write(Store);
        if (receipts.TryGet(machine, out var receipt) && receipt.Process == process)
        {
            receipts.Set(machine, receipt with { Outcome = outcome });
            _notifier.Notify(context, receipt.Waiter);
        }
    }
}
