using Engine.Simulation;

namespace Engine.Gameplay.Activities;

/// <summary>
/// The one activation of an actor that waits for its current activity to finish. The typed parameters are in
/// the activity's own pending store. A consumed or discarded one stays as the high water of its revision.
/// </summary>
/// <param name="Actor">The actor and incarnation that reserved it.</param>
/// <param name="Group">The target's group.</param>
/// <param name="Activity">The target's position among the deferrable activities.</param>
/// <param name="Revision">Increases with every reservation of the actor.</param>
/// <param name="Outstanding">False once activated or discarded.</param>
/// <param name="AwaitedGroup">The group of the activity that has to finish.</param>
/// <param name="AwaitedRun">Its run; the termination of another run activates nothing.</param>
/// <param name="Correlation">The caller's plan or intention identity.</param>
public readonly record struct PendingActivation(
    EntityId Actor,
    int Group,
    int Activity,
    long Revision,
    bool Outstanding,
    int AwaitedGroup,
    uint AwaitedRun,
    long Correlation);

/// <param name="Actor">Who will start.</param>
/// <param name="Parameters">What it starts with.</param>
/// <param name="Correlation">The caller's plan or intention identity.</param>
/// <param name="Supersede">Whether an outstanding reservation is replaced; otherwise it refuses.</param>
public readonly record struct DeferredStart<TState>(EntityId Actor, TState Parameters, long Correlation, bool Supersede)
    where TState : unmanaged;

/// <param name="Actor">Whose pending activation.</param>
/// <param name="Revision">The reservation meant; another one is left alone.</param>
public readonly record struct PendingReference(EntityId Actor, long Revision);

internal interface IPendingAdapter
{
    AccessSet StartAccess { get; }

    Claim Parameters { get; }

    Decision Begin(SimContext context, EntityId actor);
}

/// <summary>Deferred starting of one activity, with its parameters held typed until then.</summary>
public sealed class DeferredActivation<TState> : IPendingAdapter
    where TState : unmanaged
{
    private readonly Activity<TState> _activity;
    private readonly ComponentStore<TState> _parameters;
    private readonly int _index;
    private Operation<DeferredStart<TState>, CommitResult>? _reserve;

    internal DeferredActivation(Activity<TState> activity, int index)
    {
        _activity = activity;
        _index = index;
        var runtime = activity.Group.Runtime;
        _parameters = runtime.World.RegisterComponent<TState>($"activity.pending.{activity.Name}");
    }

    /// <summary>
    /// Reserves the start behind the actor's current activity. It does not end that activity; a caller that
    /// wants it cancelled does so in the same atomic scope.
    /// </summary>
    public Operation<DeferredStart<TState>, CommitResult> Reserve =>
        _reserve ?? throw new ActivityException("activity.unsealed", "Seal the runtime before deferring activities.");

    AccessSet IPendingAdapter.StartAccess => _activity.Group.StartAccess();

    Claim IPendingAdapter.Parameters => Access.Structure(_parameters);

    Decision IPendingAdapter.Begin(SimContext context, EntityId actor)
    {
        if (!context.Read(_parameters).TryGet(actor, out var parameters))
        {
            return Decision.Reject(ActivityRejection.Superseded);
        }

        return _activity.Begin(context, new ActivityStart<TState>(actor, parameters));
    }

    internal void Seal()
    {
        var runtime = _activity.Group.Runtime;
        _reserve = Composed.Atomic<DeferredStart<TState>>(
            $"activity.defer.{_activity.Name}",
            AccessSet.Union(
            [
                AccessSet.Of([Access.Structure(runtime.PendingStore), Access.Structure(_parameters)]),
                AccessSet.Of([.. runtime.AllGroups.Select(g => g.RootClaim)]),
            ]),
            (context, start) =>
            {
                if (!context.IsAlive(start.Actor))
                {
                    return Decision.Reject(ActivityRejection.NoActor);
                }

                if (!runtime.TryBusy(context, start.Actor, out var awaited, out var root))
                {
                    return Decision.Reject(ActivityRejection.NotBusy);
                }

                var pending = context.Write(runtime.PendingStore);
                var had = pending.TryGet(start.Actor, out var previous);
                if (had && previous.Outstanding && !start.Supersede)
                {
                    return Decision.Reject(ActivityRejection.Pending);
                }

                var next = new PendingActivation(
                    start.Actor, _activity.Group.Index, _index, previous.Revision + 1, true, awaited.Index, root.Run, start.Correlation);
                if (had)
                {
                    pending.Set(start.Actor, next);
                }
                else
                {
                    pending.Add(start.Actor, next);
                }

                var parameters = context.Write(_parameters);
                if (parameters.Has(start.Actor))
                {
                    parameters.Set(start.Actor, start.Parameters);
                }
                else
                {
                    parameters.Add(start.Actor, start.Parameters);
                }

                return Decision.Commit;
            });
    }
}

public sealed partial class ActivityRuntime
{
    private readonly List<IPendingAdapter> _adapters = [];
    private readonly List<Action> _sealingAdapters = [];
    private ComponentStore<PendingActivation>? _pending;
    private Operation<PendingReference, CommitResult>? _activate;
    private Operation<PendingReference, CommitResult>? _discard;

    internal ComponentStore<PendingActivation> PendingStore =>
        _pending ?? throw new ActivityException("activity.deferral", "No activity is deferrable.");

    /// <summary>
    /// Starts the pending activation and consumes it in one scope. Refused while the actor is busy, when the
    /// awaited run is not finished or when the revision is not the outstanding one; a refused start leaves the
    /// reservation as it was.
    /// </summary>
    public Operation<PendingReference, CommitResult> Activate =>
        _activate ?? throw new ActivityException("activity.unsealed", "Seal a runtime with a deferrable activity first.");

    /// <summary>Withdraws an outstanding activation, if it is still the one named.</summary>
    public Operation<PendingReference, CommitResult> Discard =>
        _discard ?? throw new ActivityException("activity.unsealed", "Seal a runtime with a deferrable activity first.");

    /// <summary>Gives an activity a typed pending slot. Compose before sealing, once per activity.</summary>
    public DeferredActivation<TState> Deferrable<TState>(Activity<TState> activity)
        where TState : unmanaged
    {
        ArgumentNullException.ThrowIfNull(activity);
        CheckOpen(null);
        _pending ??= World.RegisterComponent<PendingActivation>("activity.pending");
        var deferred = new DeferredActivation<TState>(activity, _adapters.Count);
        _adapters.Add(deferred);
        _sealingAdapters.Add(deferred.Seal);
        return deferred;
    }

    /// <summary>What reading the pending record needs.</summary>
    public AccessSet PendingReadAccess() => _pending is null ? AccessSet.None : AccessSet.Of(Access.Read(_pending));

    /// <summary>The actor's pending record, outstanding or not.</summary>
    public bool TryReadPending(SimContext context, EntityId actor, out PendingActivation pending)
    {
        pending = default;
        return _pending is not null && context.Read(_pending).TryGet(actor, out pending);
    }

    internal bool Waiting(SimContext context, EntityId actor) =>
        TryReadPending(context, actor, out var pending) && pending.Outstanding;

    internal bool TryBusy(SimContext context, EntityId actor, out ActivityGroup group, out ActivityRoot root)
    {
        foreach (var candidate in _groups)
        {
            if (context.Read(candidate.Roots).TryGet(actor, out root) &&
                root.Status is ActivityStatus.Running or ActivityStatus.Suspended or ActivityStatus.Ending)
            {
                group = candidate;
                return true;
            }
        }

        (group, root) = (null!, default);
        return false;
    }

    private void SealActivation()
    {
        if (_pending is null)
        {
            return;
        }

        foreach (var seal in _sealingAdapters)
        {
            seal();
        }

        _activate = Composed.Atomic<PendingReference>(
            "activity.activate",
            AccessSet.Union(
            [
                AccessSet.Of([Access.Structure(_pending), .. _adapters.Select(a => a.Parameters)]),
                .. _adapters.Select(a => a.StartAccess),
            ]),
            (context, named) =>
            {
                if (!TryReadPending(context, named.Actor, out var pending) || !pending.Outstanding ||
                    pending.Revision != named.Revision)
                {
                    return Decision.Reject(ActivityRejection.Superseded);
                }

                context.Write(_pending).Set(named.Actor, pending with { Outstanding = false });
                return _adapters[pending.Activity].Begin(context, named.Actor);
            });
        _discard = Composed.Atomic<PendingReference>(
            "activity.discard",
            AccessSet.Of(Access.Write(_pending)),
            (context, named) =>
            {
                if (!TryReadPending(context, named.Actor, out var pending) || !pending.Outstanding ||
                    pending.Revision != named.Revision)
                {
                    return Decision.Reject(ActivityRejection.Superseded);
                }

                context.Write(_pending).Set(named.Actor, pending with { Outstanding = false });
                return Decision.Commit;
            });
    }
}
