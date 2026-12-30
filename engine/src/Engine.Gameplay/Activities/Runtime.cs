using System.Collections.ObjectModel;
using Engine.Simulation;

namespace Engine.Gameplay.Activities;

/// <summary>
/// The activities of one coordinated world. Compose at world construction: add groups, build domains that
/// need their notifiers, add activities, then <see cref="Seal"/> once. It holds no activity state of its own:
/// that is in the world's stores, and everything here is definitions, slot assignment and operations.
/// </summary>
public sealed partial class ActivityRuntime
{
    private readonly List<ActivityGroup> _groups = [];
    private readonly ReadOnlyCollection<ActivityGroup> _groupsView;
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly Lock _reasons = new();
    private readonly Dictionary<string, int> _reasonIds = new(StringComparer.Ordinal);
    private readonly List<string> _reasonTexts = [];
    private Sealed? _sealed;

    /// <param name="clock">The world's clock authority.</param>
    /// <param name="transitionLimit">
    /// Immediate steps and cleanup releases of one activation before it yields at the same instant.
    /// </param>
    public ActivityRuntime(SimulationCoordinator clock, int transitionLimit = 32)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(transitionLimit);
        Clock = clock;
        TransitionLimit = transitionLimit;
        _groupsView = _groups.AsReadOnly();
    }

    public SimulationCoordinator Clock { get; }

    public int TransitionLimit { get; }

    public IReadOnlyList<ActivityGroup> Groups => _groupsView;

    /// <summary>Stops progression and keeps the time still owed; held obligations are retained.</summary>
    public Operation<EntityId, CommitResult> Suspend => Operations.Suspend;

    public Operation<EntityId, CommitResult> Resume => Operations.Resume;

    /// <summary>
    /// Ends progression at once. With held obligations the activity is <see cref="ActivityStatus.Ending"/> and
    /// cleanup runs as scheduled work of the same instant, one commit per release.
    /// </summary>
    public Operation<EntityId, CommitResult> Cancel => Operations.Cancel;

    /// <summary>Tries refused cleanup again.</summary>
    public Operation<EntityId, CommitResult> Retry => Operations.Retry;

    /// <summary>
    /// Gameplay removal of an actor: refused while its activity is running, suspended or still has
    /// obligations. Needs exclusive access, as every destruction does.
    /// </summary>
    public Operation<EntityId, CommitResult> RemoveActor => Operations.RemoveActor;

    public Operation<EntityId, ActivityStatus> Status => Operations.Status;

    /// <summary>The admitted state of an actor's activity, or null. Allocates.</summary>
    public Operation<EntityId, ActivitySnapshot?> Inspect => Operations.Inspect;

    internal SimulationWorld World => Clock.World;

    /// <summary>For hot paths: enumerating the public read only view allocates.</summary>
    internal List<ActivityGroup> AllGroups => _groups;

    private Sealed Operations => _sealed ?? throw new ActivityException("activity.unsealed", "Seal the runtime first.");

    public ActivityGroup AddGroup(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        CheckOpen(null);
        if (_groups.Any(g => g.Name == name))
        {
            throw new ActivityException("activity.duplicate", $"A group '{name}' exists.");
        }

        var group = new ActivityGroup(this, name);
        _groups.Add(group);
        return group;
    }

    /// <summary>Composes each group's declared access and binds its handler.</summary>
    public void Seal()
    {
        CheckOpen(null);
        foreach (var group in _groups)
        {
            group.Seal();
        }

        _sealed = new Sealed(this);
        SealActivation();
        foreach (var group in _groups)
        {
            group.HandleNotices();
        }
    }

    /// <summary>
    /// Explicit recovery after a fault was acknowledged: a wakeup that no longer exists is replaced, and
    /// nothing committed runs again. Refused while the fault is unacknowledged and when a wakeup is pending.
    /// </summary>
    public CommitResult Recover(EntityId actor) => Clock.Fault is null
        ? Clock.Execute(Operations.Recover, actor)
        : new CommitResult(CommitStatus.Rejected, 0, ActivityRejection.Faulted);

    /// <summary>What reading which activity an actor is busy with needs.</summary>
    public AccessSet StatusAccess() => AccessSet.Of([.. _groups.Select(g => g.RootClaim)]);

    /// <summary>
    /// Everything that starting, cancelling, deferring and activating any activity may touch, for an operation
    /// that composes them. Meaningful once every activity, notice consumer and deferral is composed.
    /// </summary>
    public AccessSet ControlAccess() => AccessSet.Union(
    [
        .. _groups.Select(g => g.StartAccess()),
        .. _groups.Select(g => g.LifecycleAccess()),
        _pending is null
            ? AccessSet.None
            : AccessSet.Of([Access.Structure(_pending), .. _adapters.Select(a => a.Parameters)]),
    ]);

    /// <summary>The activity that has the actor busy: running, suspended or ending.</summary>
    public bool TryReadActive(SimContext context, EntityId actor, out ActivityGroup group, out ActivityRoot root) =>
        TryBusy(context, actor, out group, out root);

    /// <summary>Discovery of every compiled graph, from the compiled tables and the real operations.</summary>
    public ActivityCatalog Describe() => ActivityCatalog.From(this);

    internal void CheckOpen(string? activity)
    {
        if (_sealed is not null)
        {
            throw new ActivityException("activity.sealed", "The runtime is sealed.");
        }

        if (activity is not null && _names.Contains(activity))
        {
            throw new ActivityException("activity.duplicate", $"An activity '{activity}' exists.");
        }
    }

    internal void Added(string activity) => _names.Add(activity);

    /// <summary>Records hold reason codes; the texts are runtime identities like definition ids.</summary>
    internal int Intern(string reason)
    {
        lock (_reasons)
        {
            if (!_reasonIds.TryGetValue(reason, out var id))
            {
                _reasonTexts.Add(reason);
                _reasonIds.Add(reason, id = _reasonTexts.Count);
            }

            return id;
        }
    }

    internal string? Reason(int id)
    {
        lock (_reasons)
        {
            return id == 0 ? null : _reasonTexts[id - 1];
        }
    }

    private bool TryFind(SimContext context, EntityId actor, out ActivityGroup group, out ActivityRoot root)
    {
        foreach (var candidate in _groups)
        {
            if (context.Read(candidate.Roots).TryGet(actor, out root) && root.Status != ActivityStatus.None)
            {
                group = candidate;
                return true;
            }
        }

        (group, root) = (null!, default);
        return false;
    }

    private delegate Decision Transition(ActivityGroup group, SimContext context, EntityId actor, in ActivityRoot root);

    private sealed class Sealed
    {
        public Sealed(ActivityRuntime runtime)
        {
            var groups = runtime._groups;
            var lifecycle = AccessSet.Union([.. groups.Select(g => g.LifecycleAccess())]);
            var read = AccessSet.Union([.. groups.Select(g => g.ReadAccess())]);

            Operation<EntityId, CommitResult> Define(string name, Transition transition) => Composed.Atomic<EntityId>(
                name,
                lifecycle,
                (context, actor) => runtime.TryFind(context, actor, out var group, out var root)
                    ? transition(group, context, actor, in root)
                    : Decision.Reject(ActivityRejection.Inactive));

            Suspend = Define("activity.suspend", static (ActivityGroup g, SimContext c, EntityId a, in ActivityRoot r) => g.Suspend(c, a, in r));
            Resume = Define("activity.resume", static (ActivityGroup g, SimContext c, EntityId a, in ActivityRoot r) => g.Resume(c, a, in r));
            Cancel = Define("activity.cancel", static (ActivityGroup g, SimContext c, EntityId a, in ActivityRoot r) => g.Cancel(c, a, in r));
            Retry = Define("activity.retry", static (ActivityGroup g, SimContext c, EntityId a, in ActivityRoot r) => g.Retry(c, a, in r));
            Recover = Define("activity.recover", static (ActivityGroup g, SimContext c, EntityId a, in ActivityRoot r) => g.Recover(c, a, in r));
            RemoveActor = Composed.Atomic<EntityId>("activity.remove-actor", AccessSet.Exclusive, (context, actor) =>
            {
                if (!context.IsAlive(actor))
                {
                    return Decision.Reject(ActivityRejection.NoActor);
                }

                if (runtime.TryFind(context, actor, out _, out var root))
                {
                    if (root.Status is ActivityStatus.Running or ActivityStatus.Suspended)
                    {
                        return Decision.Reject(ActivityRejection.Active);
                    }

                    if (root.Status == ActivityStatus.Ending)
                    {
                        return Decision.Reject(ActivityRejection.Obligations);
                    }
                }

                context.DestroyEntity(actor);
                return Decision.Commit;
            });
            Status = Operation.Define<EntityId, ActivityStatus>(
                "activity.status",
                read,
                (context, actor) => runtime.TryFind(context, actor, out _, out var root) ? root.Status : ActivityStatus.None);
            Inspect = Operation.Define<EntityId, ActivitySnapshot?>(
                "activity.inspect",
                read,
                (context, actor) => runtime.TryFind(context, actor, out var group, out var root)
                    ? ActivitySnapshot.Read(context, group, actor, in root)
                    : null);
        }

        public Operation<EntityId, CommitResult> Suspend { get; }

        public Operation<EntityId, CommitResult> Resume { get; }

        public Operation<EntityId, CommitResult> Cancel { get; }

        public Operation<EntityId, CommitResult> Retry { get; }

        public Operation<EntityId, CommitResult> Recover { get; }

        public Operation<EntityId, CommitResult> RemoveActor { get; }

        public Operation<EntityId, ActivityStatus> Status { get; }

        public Operation<EntityId, ActivitySnapshot?> Inspect { get; }
    }
}
