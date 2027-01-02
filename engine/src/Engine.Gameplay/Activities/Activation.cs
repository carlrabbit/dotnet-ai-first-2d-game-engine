using Engine.Simulation;

namespace Engine.Gameplay.Activities;

/// <summary>
/// The one activation of an actor that waits for its current activity to finish. Its parameters are held only
/// while it is outstanding, in a store shared by every deferrable activity of the same parameter type. A
/// consumed or discarded record stays as the high water of its revision.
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

    IPendingParameters Parameters { get; }

    /// <summary>The name of the deferrable activity, which saves know it by.</summary>
    string Name { get; }

    Decision Begin(SimContext context, EntityId actor);
}

/// <summary>The pending parameters of one type: at most one record per actor with an outstanding activation.</summary>
internal interface IPendingParameters
{
    Claim Structure { get; }

    Claim Read { get; }

    Store Untyped { get; }

    void Remove(SimContext context, EntityId actor);

    int Count(SimContext context);
}

internal sealed class PendingParameters<TState>(ComponentStore<TState> store) : IPendingParameters
    where TState : unmanaged
{
    public ComponentStore<TState> Store => store;

    public Store Untyped => store;

    public Claim Structure => Access.Structure(store);

    public Claim Read => Access.Read(store);

    public void Remove(SimContext context, EntityId actor) => context.Write(store).Remove(actor);

    public int Count(SimContext context)
    {
        var count = 0;
        foreach (var _ in context.Read(store))
        {
            count++;
        }

        return count;
    }
}

/// <summary>Deferred starting of one activity, with its parameters held typed until then.</summary>
public sealed class DeferredActivation<TState> : IPendingAdapter
    where TState : unmanaged
{
    private readonly Activity<TState> _activity;
    private readonly PendingParameters<TState> _parameters;
    private readonly int _index;
    private Operation<DeferredStart<TState>, CommitResult>? _reserve;

    internal DeferredActivation(Activity<TState> activity, int index)
    {
        _activity = activity;
        _index = index;
        _parameters = activity.Group.Runtime.ParametersOf<TState>();
    }

    /// <summary>
    /// Reserves the start behind the actor's current activity. It does not end that activity; a caller that
    /// wants it cancelled does so in the same atomic scope.
    /// </summary>
    public Operation<DeferredStart<TState>, CommitResult> Reserve =>
        _reserve ?? throw new ActivityException("activity.unsealed", "Seal the runtime before deferring activities.");

    string IPendingAdapter.Name => _activity.Name;

    AccessSet IPendingAdapter.StartAccess => _activity.Group.StartAccess();

    IPendingParameters IPendingAdapter.Parameters => _parameters;

    Decision IPendingAdapter.Begin(SimContext context, EntityId actor)
    {
        if (!context.Read(_parameters.Store).TryGet(actor, out var parameters))
        {
            return Decision.Reject(ActivityRejection.Superseded);
        }

        // The record goes with the reservation; a refused start restores both.
        _parameters.Remove(context, actor);
        return _activity.Begin(context, new ActivityStart<TState>(actor, parameters));
    }

    internal void Seal()
    {
        var runtime = _activity.Group.Runtime;
        _reserve = Composed.Atomic<DeferredStart<TState>>(
            $"activity.defer.{_activity.Name}",
            AccessSet.Union(
            [
                AccessSet.Of([Access.Structure(runtime.PendingStore), .. runtime.ParameterClaims]),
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

                // A superseded reservation of another type leaves no record behind.
                if (had && previous.Outstanding)
                {
                    runtime.Adapter(previous.Activity).Parameters.Remove(context, start.Actor);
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

                var parameters = context.Write(_parameters.Store);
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
    private readonly Dictionary<Type, IPendingParameters> _parameters = [];
    private ComponentStore<PendingActivation>? _pending;
    private Operation<PendingReference, CommitResult>? _activate;
    private Operation<PendingReference, CommitResult>? _discard;

    internal IEnumerable<Claim> ParameterClaims => _parameters.Values.Select(p => p.Structure);

    internal IPendingAdapter Adapter(int index) => _adapters[index];

    internal PendingParameters<TState> ParametersOf<TState>()
        where TState : unmanaged
    {
        if (!_parameters.TryGetValue(typeof(TState), out var parameters))
        {
            parameters = new PendingParameters<TState>(World.RegisterComponent<TState>($"activity.pending.{SaveNames.Of(typeof(TState))}"));
            _parameters.Add(typeof(TState), parameters);
        }

        return (PendingParameters<TState>)parameters;
    }

    /// <summary>What <see cref="CountPendingParameters"/> needs.</summary>
    public AccessSet PendingParameterAccess() => AccessSet.Of([.. _parameters.Values.Select(p => p.Read)]);

    /// <summary>Parameter records held now: one for each actor with an outstanding activation, whatever its type.</summary>
    public int CountPendingParameters(SimContext context)
    {
        var count = 0;
        foreach (var parameters in _parameters.Values)
        {
            count += parameters.Count(context);
        }

        return count;
    }

    internal ComponentStore<PendingActivation> PendingStore =>
        _pending ?? throw new ActivityException("activity.deferral", "No activity is deferrable.");

    /// <summary>
    /// Starts the pending activation and consumes it in one scope. Refused when the revision is not the
    /// outstanding one, while the awaited run is not finished, when it is no longer the last run of its group
    /// (<see cref="ActivityRejection.Obsolete"/>: withdraw it with <see cref="Discard"/>), and when the start
    /// itself is refused. A refusal leaves the reservation as it was.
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
                AccessSet.Of([Access.Structure(_pending), .. ParameterClaims]),
                .. _adapters.Select(a => a.StartAccess),
            ]),
            (context, named) =>
            {
                if (!TryOutstanding(context, named, out var pending))
                {
                    return Decision.Reject(ActivityRejection.Superseded);
                }

                // The awaited run, of this incarnation and group, must be the one that ended.
                if (!context.Read(_groups[pending.AwaitedGroup].Roots).TryGet(named.Actor, out var awaited) ||
                    awaited.Run != pending.AwaitedRun || awaited.Status == ActivityStatus.None)
                {
                    return Decision.Reject(ActivityRejection.Obsolete);
                }

                if (awaited.Status is not (ActivityStatus.Completed or ActivityStatus.Failed or ActivityStatus.Cancelled))
                {
                    return Decision.Reject(ActivityRejection.Busy);
                }

                context.Write(_pending).Set(named.Actor, pending with { Outstanding = false });
                return _adapters[pending.Activity].Begin(context, named.Actor);
            });
        _discard = Composed.Atomic<PendingReference>(
            "activity.discard",
            AccessSet.Of([Access.Write(_pending), .. ParameterClaims]),
            (context, named) =>
            {
                if (!TryOutstanding(context, named, out var pending))
                {
                    return Decision.Reject(ActivityRejection.Superseded);
                }

                context.Write(_pending).Set(named.Actor, pending with { Outstanding = false });
                _adapters[pending.Activity].Parameters.Remove(context, named.Actor);
                return Decision.Commit;
            });
    }

    private bool TryOutstanding(SimContext context, PendingReference named, out PendingActivation pending) =>
        TryReadPending(context, named.Actor, out pending) && pending.Outstanding && pending.Actor == named.Actor &&
        pending.Revision == named.Revision;
}
