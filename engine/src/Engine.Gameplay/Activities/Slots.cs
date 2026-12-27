using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// Statically assigned storage of a group's slots: one component store per (kind, type, index), shared by the
// graphs of the group. Records are attached when an activity starts and only overwritten while it progresses.

internal abstract class Slot
{
    public abstract Store Untyped { get; }

    /// <summary>Attaches a fresh record, or resets the one a previous activity left.</summary>
    public abstract void Reset(SimContext context, EntityId actor);

    public abstract void Remove(SimContext context, EntityId actor);

    /// <summary>The record for inspection, or null when absent.</summary>
    public abstract object? Peek(SimContext context, EntityId actor);
}

internal class Slot<T>(ComponentStore<T> store) : Slot
    where T : unmanaged
{
    public ComponentStore<T> Store => store;

    public override Store Untyped => store;

    public override void Reset(SimContext context, EntityId actor)
    {
        var records = context.Write(store);
        if (records.Has(actor))
        {
            records.Set(actor, default);
        }
        else
        {
            records.Add(actor, default);
        }
    }

    public override void Remove(SimContext context, EntityId actor) => context.Write(store).Remove(actor);

    public override object? Peek(SimContext context, EntityId actor) =>
        context.Read(store).TryGet(actor, out var value) ? value : null;
}

/// <summary>Parameters and locals of the root or of a call site.</summary>
internal sealed class StateSlot<TState>(ComponentStore<TState> store) : Slot<TState>(store)
    where TState : unmanaged;

internal sealed class InterestSlot<TWatch>(ComponentStore<Interest<TWatch>> store) : Slot<Interest<TWatch>>(store)
    where TWatch : unmanaged;

/// <summary>One holding scope of one graph.</summary>
internal abstract class ObligationSlot
{
    public abstract OperationReference ReleaseReference { get; }

    public abstract AccessSet ReleaseAccess { get; }

    /// <summary>Acquisition order of the held obligation; zero when none.</summary>
    public abstract long Held(SimContext context, EntityId actor);

    /// <summary>Releases and clears it in the caller's scope. Nothing to release succeeds.</summary>
    public abstract Decision Settle(SimContext context, EntityId actor);

    public abstract (int Node, object Args, long Order) Describe(SimContext context, EntityId actor);
}

internal sealed class ObligationSlot<TArgs>(Slot<Obligation<TArgs>> records, Operation<TArgs, CommitResult> release) : ObligationSlot
    where TArgs : unmanaged
{
    public ComponentStore<Obligation<TArgs>> Store => records.Store;

    public Operation<TArgs, CommitResult> Release => release;

    public override OperationReference ReleaseReference => OperationReference.Of("release", release);

    public override AccessSet ReleaseAccess => release.Access;

    public override long Held(SimContext context, EntityId actor) => context.Read(records.Store).Get(actor).Order;

    public override Decision Settle(SimContext context, EntityId actor)
    {
        var obligation = context.Read(records.Store).Get(actor);
        if (!obligation.IsHeld)
        {
            return Decision.Commit;
        }

        var result = release.Invoke(context, obligation.Args);
        if (!result.Succeeded())
        {
            return Decision.Reject(result.Reason!);
        }

        context.Write(records.Store).Set(actor, default);
        return Decision.Commit;
    }

    public override (int Node, object Args, long Order) Describe(SimContext context, EntityId actor)
    {
        var obligation = context.Read(records.Store).Get(actor);
        return (obligation.Node, obligation.Args, obligation.Order);
    }
}
