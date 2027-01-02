using Engine.Simulation;

namespace Engine.Gameplay.Activities;

/// <summary>Arguments of an activity's start command.</summary>
public readonly record struct ActivityStart<TState>(EntityId Actor, TState Parameters)
    where TState : unmanaged;

/// <summary>A compiled activity, ready to start once the runtime is sealed.</summary>
public sealed class Activity<TState>
    where TState : unmanaged
{
    private Operation<ActivityStart<TState>, CommitResult>? _start;

    internal Activity(ActivityGroup group, CompiledActivity compiled)
    {
        Group = group;
        Compiled = compiled;
    }

    public string Name => Compiled.Name;

    public ActivityGroup Group { get; }

    /// <summary>Starts it on an actor without a running, suspended or ending activity.</summary>
    public Operation<ActivityStart<TState>, CommitResult> Start =>
        _start ?? throw new ActivityException("activity.unsealed", "Seal the runtime before starting activities.");

    internal CompiledActivity Compiled { get; }

    internal void Seal() => _start = Composed.Atomic<ActivityStart<TState>>(
        $"{Group.Name}.start.{Name}",
        Group.StartAccess(),
        (context, start) =>
        {
            var waiting = Group.Runtime.Waiting(context, start.Actor);
            return waiting ? Decision.Reject(ActivityRejection.Pending) : Begin(context, start);
        });

    /// <summary>The start itself; activation of a pending start uses it after its own checks.</summary>
    internal Decision Begin(SimContext context, ActivityStart<TState> start)
    {
        var begun = Group.Begin(context, Compiled, start.Actor);
        if (begun.RejectionReason is null)
        {
            context.Write(((StateSlot<TState>)Group.RootState(Compiled)).Store).Set(start.Actor, start.Parameters);
            Group.Publish(context, start.Actor, ActivityNoticeKind.Started);
        }

        return begun;
    }
}

/// <summary>
/// How a domain tells a waiter to look again: a request into the group's queue, scheduled in the domain's own
/// commit. It carries no knowledge of the graph. A wait that ended or changed meanwhile ignores it.
/// </summary>
public sealed class ActivityNotifier
{
    private readonly RequestQueue<ActivityWake> _queue;

    internal ActivityNotifier(RequestQueue<ActivityWake> queue)
    {
        _queue = queue;
        Access = AccessSet.Of(Engine.Simulation.Access.Structure(queue));
    }

    /// <summary>What a domain operation that notifies must include in its access.</summary>
    public AccessSet Access { get; }

    public void Notify(SimContext context, ActivityWaiter waiter)
    {
        if (!waiter.IsNone)
        {
            context.Write(_queue).Schedule(context.Now, new ActivityWake(waiter.Actor, waiter.Branch, waiter.Ticket));
        }
    }
}

/// <summary>
/// A static execution group: its own wake queue and its own continuation stores, and one handler whose access
/// is the union of everything its graphs invoke. Activities of one group serialize; groups whose stores do
/// not conflict may run at the same time.
/// </summary>
public sealed class ActivityGroup
{
    private readonly Dictionary<(string, Type, int), Slot> _keyed = [];
    private readonly List<Slot> _slots = [];
    private readonly List<CompiledActivity> _compiled = [];
    private readonly List<Action> _sealing = [];
    private readonly List<(Func<Operation<ActivityNotice, CommitResult>> Consumer, WorkSource[] After, RequestQueue<ActivityNotice> Queue)> _consumers = [];
    private Operation<ActivityWake, CommitResult>? _advance;

    internal ActivityGroup(ActivityRuntime runtime, string name)
    {
        Runtime = runtime;
        Index = runtime.AllGroups.Count;
        Name = name;
        Roots = runtime.World.RegisterComponent<ActivityRoot>($"{name}.activity");
        Branches = [runtime.World.RegisterComponent<ActivityBranch>($"{name}.branch.0")];
        Queue = runtime.Clock.RegisterRequests<ActivityWake>($"{name}.wake");
        Notifier = new ActivityNotifier(Queue);
    }

    public string Name { get; }

    /// <summary>Its position in the runtime, which notices and pending activations name it by.</summary>
    public int Index { get; }

    public ActivityNotifier Notifier { get; }

    /// <summary>The one handler of this group's wakeups; its access is the group's declared access.</summary>
    public Operation<ActivityWake, CommitResult> Advance =>
        _advance ?? throw new ActivityException("activity.unsealed", "Seal the runtime first.");

    /// <summary>Pending wakeups and the capacity reserved for them.</summary>
    public RequestStorage Storage => Runtime.Clock.Storage(Queue);

    internal ActivityRuntime Runtime { get; }

    internal ComponentStore<ActivityRoot> Roots { get; }

    internal List<ComponentStore<ActivityBranch>> Branches { get; }

    internal RequestQueue<ActivityWake> Queue { get; }

    internal IReadOnlyList<CompiledActivity> Compiled => _compiled;

    /// <summary>What an operation that reads this group's lifecycle through <see cref="TryReadRoot"/> declares.</summary>
    public Claim RootClaim => Access.Read(Roots);

    /// <summary>
    /// The actor's root header in this group: status, run and last lifecycle instant. Usable before the
    /// runtime is sealed, inside any operation that declares <see cref="RootClaim"/>. Allocates nothing.
    /// </summary>
    public bool TryReadRoot(SimContext context, EntityId actor, out ActivityRoot root) =>
        context.Read(Roots).TryGet(actor, out root) && root.Status != ActivityStatus.None;

    /// <summary>Validates and flattens a definition into this group. Refused once sealed.</summary>
    public Activity<TState> Add<TState>(ActivityDefinition<TState> definition)
        where TState : unmanaged
    {
        ArgumentNullException.ThrowIfNull(definition);
        Runtime.CheckOpen(definition.Name);
        var compiled = new Compiler(this).Compile(definition, _compiled.Count);
        // Fails here, not at seal, on an operation of another world.
        _ = AccessSet.Union([AccessSet.Of(Access.Read(Roots)), .. OperationAccess(compiled)]);
        while (Branches.Count < compiled.BranchCount)
        {
            Branches.Add(Runtime.World.RegisterComponent<ActivityBranch>($"{Name}.branch.{Branches.Count}"));
        }

        _compiled.Add(compiled);
        Runtime.Added(definition.Name);
        var activity = new Activity<TState>(this, compiled);
        _sealing.Add(activity.Seal);
        return activity;
    }

    internal void Declare(SaveDeclaration save)
    {
        save.Saved(Roots);
        foreach (var branch in Branches)
        {
            save.Saved(branch);
        }

        save.Saved(Queue);
        foreach (var (_, _, queue) in _consumers)
        {
            save.Saved(queue);
        }

        foreach (var slot in _slots)
        {
            save.Saved(slot.Untyped);
        }

        var list = $"activity.{Name}";
        save.EngineNames(list, [.. _compiled.Select(a => a.Name)]);
        save.Reference(Roots, "Activity", list);
        save.Reference(Roots, "Reason", "activity.texts");
        save.Reference(Roots, "Blocker", "activity.texts");

        var groupSlots = _slots.Select(s => s.Untyped).ToArray();
        foreach (var activity in _compiled)
        {
            var graph = $"activity.graph.{Name}.{activity.Name}";
            var slots = activity.Slots.Select(s => s.Untyped).ToArray();
            string[] shape =
            [
                .. activity.Nodes.Select(n => $"{n.Path}|{KindOf(n)}"),
                $"branches|{activity.BranchCount}",
                .. slots.Select(s => $"slot|{s.Name}").Order(StringComparer.Ordinal),
            ];
            save.EngineNames(graph, shape);
            save.Graphs.Add(new(
                Roots, activity.Index, graph, [.. Branches], activity.BranchCount, groupSlots, slots,
                status => (ActivityStatus)status is ActivityStatus.Running or ActivityStatus.Suspended or ActivityStatus.Ending));
        }
    }

    private static string KindOf(Node node)
    {
        var name = node.GetType().Name;
        var generic = name.IndexOf('`', StringComparison.Ordinal);
        return generic < 0 ? name : name[..generic];
    }

    internal TSlot Slot<TSlot>((string Kind, Type Type, int Index) key, Func<SimulationWorld, string, TSlot> create)
        where TSlot : Slot
    {
        if (!_keyed.TryGetValue(key, out var slot))
        {
            slot = create(Runtime.World, $"{Name}.{key.Kind}.{SaveNames.Of(key.Type)}.{key.Index}");
            _keyed.Add(key, slot);
            _slots.Add(slot);
        }

        return (TSlot)slot;
    }

    internal void Seal()
    {
        var access = AccessSet.Union(
        [
            AccessSet.Of(
            [
                Access.Write(Roots),
                .. Branches.Select(Access.Write),
                .. _slots.Select(s => Access.Write(s.Untyped)),
                Access.Structure(Queue),
                .. NoticeClaims,
            ]),
            .. _compiled.SelectMany(OperationAccess),
        ]);
        _advance = Operation.Define<ActivityWake, CommitResult>($"{Name}.advance", access, Progress);
        Runtime.Clock.Handle(Queue, _advance);
        foreach (var seal in _sealing)
        {
            seal();
        }
    }

    /// <summary>Attaching and detaching records, and superseding what other groups finished.</summary>
    internal AccessSet StartAccess() => AccessSet.Union(
    [
        AccessSet.Of(
        [
            Access.Structure(Roots),
            .. Branches.Select(Access.Structure),
            .. _slots.Select(s => Access.Structure(s.Untyped)),
            Access.Structure(Queue),
            .. NoticeClaims,
        ]),
        AccessSet.Of([.. Runtime.Groups.Where(g => g != this).Select(g => Access.Write(g.Roots))]),
        Runtime.PendingReadAccess(),
    ]);

    /// <summary>What suspending, resuming, cancelling, retrying and recovering may touch.</summary>
    internal AccessSet LifecycleAccess() => AccessSet.Union(
    [
        AccessSet.Of(
        [
            Access.Write(Roots),
            .. Branches.Select(Access.Write),
            .. _slots.Select(s => Access.Write(s.Untyped)),
            Access.Structure(Queue),
            .. NoticeClaims,
        ]),
        .. _compiled.SelectMany(OperationAccess),
    ]);

    internal AccessSet ReadAccess() => AccessSet.Of(
    [
        Access.Read(Roots),
        .. Branches.Select(Access.Read),
        .. _slots.Select(s => Access.Read(s.Untyped)),
        Access.Read(Queue),
    ]);

    /// <summary>
    /// Has every lifecycle transition of this group delivered to a consumer, as a request at the instant of
    /// the transition, scheduled in the transition's own commit. Configure before sealing; the consumer is
    /// built at the end of sealing, when the access it may need is known. Delivery runs as a separate admitted
    /// operation and consumes the request whatever it returns, so a consumer must be idempotent and able to
    /// reconcile from <see cref="TryReadRoot"/>.
    /// </summary>
    public void Observe(Func<Operation<ActivityNotice, CommitResult>> consumer, params WorkSource[] after)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        ArgumentNullException.ThrowIfNull(after);
        Runtime.CheckOpen(null);
        var queue = Runtime.Clock.RegisterRequests<ActivityNotice>($"{Name}.notice.{_consumers.Count}");
        _consumers.Add((consumer, after, queue));
    }

    internal void HandleNotices()
    {
        foreach (var (consumer, after, queue) in _consumers)
        {
            Runtime.Clock.Handle(queue, consumer(), after);
        }
    }

    private IEnumerable<Claim> NoticeClaims => _consumers.Select(c => Access.Structure(c.Queue));

    /// <summary>Tells every consumer of one transition, inside the transition's scope.</summary>
    internal void Publish(SimContext context, EntityId actor, ActivityNoticeKind kind)
    {
        if (_consumers.Count == 0)
        {
            return;
        }

        var roots = context.Write(Roots);
        var root = roots.Get(actor);
        root = root with { Transitions = root.Transitions + 1 };
        roots.Set(actor, root);
        var notice = new ActivityNotice(
            Index, actor, root.Run, kind,
            kind is ActivityNoticeKind.Ending or ActivityNoticeKind.Terminated ? root.Outcome : root.Status,
            root.Transitions, context.Now);
        foreach (var (_, _, queue) in _consumers)
        {
            context.Write(queue).Schedule(context.Now, notice);
        }
    }

    internal Slot RootState(CompiledActivity activity) => _keyed[("state", activity.StateType, 0)];

    internal Decision Begin(SimContext context, CompiledActivity activity, EntityId actor)
    {
        if (!context.IsAlive(actor))
        {
            return Decision.Reject(ActivityRejection.NoActor);
        }

        foreach (var group in Runtime.AllGroups)
        {
            if (context.Read(group.Roots).TryGet(actor, out var other) &&
                other.Status is ActivityStatus.Running or ActivityStatus.Suspended or ActivityStatus.Ending)
            {
                return Decision.Reject(ActivityRejection.Busy);
            }
        }

        // A run number names one activity of an actor forever; it never wraps.
        if (context.Read(Roots).TryGet(actor, out var previous) && previous.Run == uint.MaxValue)
        {
            return Decision.Reject(ActivityRejection.Exhausted);
        }

        foreach (var group in Runtime.AllGroups)
        {
            if (group != this && context.Read(group.Roots).TryGet(actor, out var finished) && finished.Status != ActivityStatus.None)
            {
                context.Write(group.Roots).Set(actor, finished with { Status = ActivityStatus.None });
            }
        }

        foreach (var slot in _slots)
        {
            if (Array.IndexOf(activity.Slots, slot) >= 0)
            {
                slot.Reset(context, actor);
            }
            else
            {
                slot.Remove(context, actor);
            }
        }

        var cursor = new Cursor(this, activity, actor, 0);
        var first = new ActivityBranch(
            activity.Entry,
            BranchPhase.Ready,
            cursor.Schedule(context, context.Now, 0),
            default,
            default,
            0);
        for (var i = 0; i < Branches.Count; i++)
        {
            var records = context.Write(Branches[i]);
            if (i >= activity.BranchCount)
            {
                records.Remove(actor);
            }
            else if (records.Has(actor))
            {
                records.Set(actor, i == 0 ? first : default);
            }
            else
            {
                records.Add(actor, i == 0 ? first : default);
            }
        }

        var roots = context.Write(Roots);
        var had = roots.TryGet(actor, out var root);
        root = new ActivityRoot(
            activity.Index, ActivityStatus.Running, ActivityStatus.None, 0, 0, 0, default, root.Tickets, root.Acquisitions, root.Run + 1, context.Now, root.Transitions);
        if (had)
        {
            roots.Set(actor, root);
        }
        else
        {
            roots.Add(actor, root);
        }

        return Decision.Commit;
    }

    internal CompiledActivity ActivityOf(in ActivityRoot root) => _compiled[root.Activity];

    private static IEnumerable<AccessSet> OperationAccess(CompiledActivity activity) =>
        activity.Nodes.SelectMany(n => n.Operations).Select(o => o.Access);

    // The progression driver. It owns its atomic scopes: one per step, so that earlier steps stay committed
    // whatever happens to a later one.

    private static readonly AtomicBody<Cursor> StepBody = static (context, cursor) =>
    {
        var branch = cursor.Read(context);
        var node = cursor.Activity.Nodes[branch.Node];
        if (branch.Phase is BranchPhase.Delay or BranchPhase.Deadline)
        {
            cursor.MoveTo(context, node.Next);
            return Decision.Commit;
        }

        return node.Run(context, cursor);
    };

    private static readonly AtomicBody<Cursor> YieldBody = static (context, cursor) =>
    {
        cursor.Write(context, cursor.Read(context) with { Wake = cursor.Schedule(context, context.Now, cursor.Branch) });
        return Decision.Commit;
    };

    private static readonly AtomicBody<(Cursor Cursor, RequestHandle Request)> NameBody = static (context, named) =>
    {
        named.Cursor.Write(context, named.Cursor.Read(context) with { Wake = named.Request });
        return Decision.Commit;
    };

    private static CommitResult Refused(string reason) => new(CommitStatus.Rejected, 0, reason);

    private CommitResult Progress(SimContext context, ActivityWake wake)
    {
        // Independent commits cannot be promised inside somebody else's scope.
        if (context.InAtomicScope)
        {
            return Refused(ActivityRejection.Nested);
        }

        var request = context.Request;
        if (request.IsNone || !context.Read(Roots).TryGet(wake.Actor, out var root))
        {
            return Refused(ActivityRejection.Stale);
        }

        var activity = ActivityOf(in root);
        if (wake.Branch < 0)
        {
            return root.Status == ActivityStatus.Ending && root.Cleanup == request
                ? CleanUp(context, activity, wake.Actor, Runtime.TransitionLimit)
                : Refused(ActivityRejection.Stale);
        }

        if (root.Status != ActivityStatus.Running || wake.Branch >= activity.BranchCount)
        {
            return Refused(ActivityRejection.Stale);
        }

        var cursor = new Cursor(this, activity, wake.Actor, wake.Branch);
        var branch = cursor.Read(context);
        var current = wake.Ticket != 0
            ? branch.Phase == BranchPhase.Condition && branch.Ticket == wake.Ticket
            : branch.Wake == request && branch.Phase is BranchPhase.Ready or BranchPhase.Delay or BranchPhase.Deadline or BranchPhase.Condition;
        if (!current)
        {
            return Refused(ActivityRejection.Stale);
        }

        // The domain scheduled a notification, so the branch does not know its handle. Name it before
        // evaluating: if it faults, the retired handle tells this wait apart from a healthy one, which
        // names no wakeup. A pending fallback stays named instead and will reevaluate.
        if (wake.Ticket != 0 && branch.Wake.IsNone)
        {
            context.Atomic((cursor, request), NameBody);
        }

        for (var i = 0; i < Runtime.TransitionLimit; i++)
        {
            var step = context.Atomic(cursor, StepBody);
            if (step.Status == CommitStatus.Rejected)
            {
                // The refused scope has settled: record what happened in a scope of its own.
                return Refuse(context, cursor, step.Reason!, Runtime.TransitionLimit - (i + 1));
            }

            if (cursor.Read(context).Phase != BranchPhase.Ready ||
                context.Read(Roots).Get(wake.Actor).Status != ActivityStatus.Running)
            {
                return default;
            }

        }

        // Still the same instant: the coordinator's wave limit bounds a graph that never waits.
        context.Atomic(cursor, YieldBody);
        return default;
    }

    private CommitResult Refuse(SimContext context, in Cursor cursor, string reason, int budget)
    {
        var node = cursor.Activity.Nodes[cursor.Read(context).Node];
        var code = Runtime.Intern(reason);
        if (node is IReleaseNode)
        {
            context.Atomic((cursor, code), static (scope, s) =>
            {
                var (cursor, code) = s;
                var branch = cursor.Read(scope);
                cursor.Cancel(scope, branch.Wake);
                cursor.Write(scope, branch with { Phase = BranchPhase.Blocked, Wake = default });
                var roots = scope.Write(cursor.Group.Roots);
                roots.Set(cursor.Actor, roots.Get(cursor.Actor) with { Blocker = code });
                return Decision.Commit;
            });
            return Refused(reason);
        }

        var failed = context.Atomic((cursor, code), static (scope, s) =>
        {
            var (cursor, code) = s;
            var index = cursor.Read(scope).Node;
            var stopped = cursor.Group.Stop(scope, cursor.Activity, cursor.Actor);
            cursor.Group.End(scope, cursor.Activity, cursor.Actor, ActivityStatus.Failed, code, index);
            return stopped;
        });
        if (failed.Status == CommitStatus.Rejected)
        {
            throw new ActivityException("activity.unregister", $"A condition of '{cursor.Activity.Name}' refused to unregister: {failed.Reason}");
        }

        CleanUp(context, cursor.Activity, cursor.Actor, budget);
        return Refused(reason);
    }

    /// <summary>
    /// Releases held obligations in reverse order, each in its own commit, then settles the outcome. At most
    /// <paramref name="budget"/> releases run here; the rest follow as scheduled work of the same instant.
    /// </summary>
    private CommitResult CleanUp(SimContext context, CompiledActivity activity, EntityId actor, int budget)
    {
        while (true)
        {
            if (context.Read(Roots).Get(actor).Status != ActivityStatus.Ending)
            {
                return default;
            }

            ObligationSlot? latest = null;
            var order = 0L;
            foreach (var slot in activity.Obligations)
            {
                var held = slot.Held(context, actor);
                if (held > order)
                {
                    (latest, order) = (slot, held);
                }
            }

            if (latest is null)
            {
                context.Atomic((Group: this, Roots, actor), static (scope, s) =>
                {
                    var roots = scope.Write(s.Roots);
                    var root = roots.Get(s.actor);
                    roots.Set(s.actor, root with { Status = root.Outcome, Blocker = 0, Cleanup = default });
                    s.Group.Publish(scope, s.actor, ActivityNoticeKind.Terminated);
                    return Decision.Commit;
                });
                return default;
            }

            if (budget-- <= 0)
            {
                context.Atomic((Group: this, activity, actor), static (scope, s) =>
                {
                    s.Group.ScheduleCleanUp(scope, s.activity, s.actor);
                    return Decision.Commit;
                });
                return default;
            }

            var released = context.Atomic((latest, actor), static (scope, s) => s.latest.Settle(scope, s.actor));
            if (released.Status == CommitStatus.Rejected)
            {
                context.Atomic((Group: this, Roots, actor, Code: Runtime.Intern(released.Reason!)), static (scope, s) =>
                {
                    var roots = scope.Write(s.Roots);
                    roots.Set(s.actor, roots.Get(s.actor) with { Blocker = s.Code, Cleanup = default });
                    s.Group.Publish(scope, s.actor, ActivityNoticeKind.CleanupBlocked);
                    return Decision.Commit;
                });
                return Refused(released.Reason!);
            }
        }
    }

    // Single transitions of the lifecycle, each inside the caller's atomic scope.

    /// <summary>Cancels every wakeup and registration; obligations stay.</summary>
    internal Decision Stop(SimContext context, CompiledActivity activity, EntityId actor)
    {
        for (var i = 0; i < activity.BranchCount; i++)
        {
            var cursor = new Cursor(this, activity, actor, i);
            var branch = cursor.Read(context);
            if (branch.Phase == BranchPhase.Condition && activity.Nodes[branch.Node] is IConditionNode condition)
            {
                var withdrawn = condition.Withdraw(context, cursor);
                if (withdrawn.RejectionReason is not null)
                {
                    return withdrawn;
                }
            }

            cursor.Cancel(context, branch.Wake);
            cursor.Write(context, branch with { Phase = BranchPhase.Inactive, Wake = default, Ticket = 0 });
        }

        return Decision.Commit;
    }

    /// <summary>Records the outcome; terminal at once when nothing is held.</summary>
    internal bool End(SimContext context, CompiledActivity activity, EntityId actor, ActivityStatus outcome, int reason, int failedNode)
    {
        var held = false;
        foreach (var slot in activity.Obligations)
        {
            held |= slot.Held(context, actor) != 0;
        }

        var roots = context.Write(Roots);
        var root = roots.Get(actor);
        new Cursor(this, activity, actor, 0).Cancel(context, root.Cleanup);
        roots.Set(actor, root with
        {
            Status = held ? ActivityStatus.Ending : outcome,
            Outcome = outcome,
            Reason = reason,
            Blocker = 0,
            FailedNode = failedNode,
            Cleanup = default,
            Suspended = root.Status == ActivityStatus.Suspended ? root.Suspended + (context.Now - root.Changed) : root.Suspended,
            Changed = context.Now,
        });
        Publish(context, actor, held ? ActivityNoticeKind.Ending : ActivityNoticeKind.Terminated);
        return held;
    }

    internal Decision Cancel(SimContext context, EntityId actor, in ActivityRoot root)
    {
        if (root.Status is not (ActivityStatus.Running or ActivityStatus.Suspended))
        {
            return Decision.Reject(root.Status == ActivityStatus.Ending ? ActivityRejection.Obligations : ActivityRejection.Inactive);
        }

        var activity = ActivityOf(in root);
        var stopped = Stop(context, activity, actor);
        if (stopped.RejectionReason is not null)
        {
            return stopped;
        }

        if (End(context, activity, actor, ActivityStatus.Cancelled, 0, 0))
        {
            ScheduleCleanUp(context, activity, actor);
        }

        return Decision.Commit;
    }

    internal Decision Suspend(SimContext context, EntityId actor, in ActivityRoot root)
    {
        if (root.Status != ActivityStatus.Running)
        {
            return Decision.Reject(ActivityRejection.NotRunning);
        }

        var activity = ActivityOf(in root);
        for (var i = 0; i < activity.BranchCount; i++)
        {
            var cursor = new Cursor(this, activity, actor, i);
            var branch = cursor.Read(context);
            if (branch.Phase == BranchPhase.Condition && activity.Nodes[branch.Node] is IConditionNode condition)
            {
                var withdrawn = condition.Withdraw(context, cursor);
                if (withdrawn.RejectionReason is not null)
                {
                    return withdrawn;
                }
            }

            cursor.Cancel(context, branch.Wake);
            var remaining = branch.Phase == BranchPhase.Delay && branch.Due > context.Now ? branch.Due - context.Now : default;
            cursor.Write(context, branch with { Wake = default, Remaining = remaining });
        }

        var roots = context.Write(Roots);
        roots.Set(actor, roots.Get(actor) with { Status = ActivityStatus.Suspended, Changed = context.Now });
        Publish(context, actor, ActivityNoticeKind.Suspended);
        return Decision.Commit;
    }

    internal Decision Resume(SimContext context, EntityId actor, in ActivityRoot root)
    {
        if (root.Status != ActivityStatus.Suspended)
        {
            return Decision.Reject(ActivityRejection.NotSuspended);
        }

        var activity = ActivityOf(in root);
        for (var i = 0; i < activity.BranchCount; i++)
        {
            var cursor = new Cursor(this, activity, actor, i);
            var branch = cursor.Read(context);
            if (branch.Phase is not (BranchPhase.Ready or BranchPhase.Delay or BranchPhase.Deadline or BranchPhase.Condition))
            {
                continue;
            }

            var due = branch.Phase switch
            {
                BranchPhase.Delay => context.Now + branch.Remaining,
                BranchPhase.Deadline when branch.Due > context.Now => branch.Due,
                _ => context.Now,
            };
            cursor.Write(context, branch with
            {
                Due = branch.Phase == BranchPhase.Delay ? due : branch.Due,
                Remaining = default,
                Wake = cursor.Schedule(context, due, i),
            });
        }

        var roots = context.Write(Roots);
        var suspended = roots.Get(actor);
        roots.Set(actor, suspended with
        {
            Status = ActivityStatus.Running,
            Suspended = suspended.Suspended + (context.Now - suspended.Changed),
            Changed = context.Now,
        });
        Publish(context, actor, ActivityNoticeKind.Resumed);
        return Decision.Commit;
    }

    internal Decision Retry(SimContext context, EntityId actor, in ActivityRoot root)
    {
        if (root.Blocker == 0)
        {
            return Decision.Reject(ActivityRejection.NotBlocked);
        }

        var activity = ActivityOf(in root);
        var roots = context.Write(Roots);
        roots.Set(actor, root with { Blocker = 0 });
        if (root.Status == ActivityStatus.Ending)
        {
            ScheduleCleanUp(context, activity, actor);
            return Decision.Commit;
        }

        if (root.Status != ActivityStatus.Running)
        {
            return Decision.Reject(ActivityRejection.NotRunning);
        }

        for (var i = 0; i < activity.BranchCount; i++)
        {
            var cursor = new Cursor(this, activity, actor, i);
            var branch = cursor.Read(context);
            if (branch.Phase == BranchPhase.Blocked)
            {
                cursor.Write(context, branch with { Phase = BranchPhase.Ready, Wake = cursor.Schedule(context, context.Now, i) });
            }
        }

        return Decision.Commit;
    }

    /// <summary>Replaces wakeups that no longer exist. Committed steps are never run again.</summary>
    internal Decision Recover(SimContext context, EntityId actor, in ActivityRoot root)
    {
        if (root.Status == ActivityStatus.Ending)
        {
            if (root.Blocker != 0 || Live(context, root.Cleanup))
            {
                return Decision.Reject(ActivityRejection.NotRecoverable);
            }

            ScheduleCleanUp(context, ActivityOf(in root), actor);
            return Decision.Commit;
        }

        if (root.Status != ActivityStatus.Running)
        {
            return Decision.Reject(ActivityRejection.NotRecoverable);
        }

        var activity = ActivityOf(in root);
        var recovered = false;
        for (var i = 0; i < activity.BranchCount; i++)
        {
            var cursor = new Cursor(this, activity, actor, i);
            var branch = cursor.Read(context);
            // A condition wait naming no wakeup is waiting for its notification, not stranded.
            if (branch.Phase is not (BranchPhase.Ready or BranchPhase.Delay or BranchPhase.Deadline or BranchPhase.Condition) ||
                (branch.Phase == BranchPhase.Condition && branch.Wake.IsNone) ||
                Live(context, branch.Wake))
            {
                continue;
            }

            var due = branch.Phase is BranchPhase.Delay or BranchPhase.Deadline && branch.Due > context.Now ? branch.Due : context.Now;
            cursor.Write(context, branch with { Wake = cursor.Schedule(context, due, i) });
            recovered = true;
        }

        return recovered ? Decision.Commit : Decision.Reject(ActivityRejection.NotRecoverable);
    }

    private bool Live(SimContext context, RequestHandle wake) => !wake.IsNone && context.Write(Queue).TryGet(wake, out _);

    private void ScheduleCleanUp(SimContext context, CompiledActivity activity, EntityId actor)
    {
        var wake = new Cursor(this, activity, actor, 0).Schedule(context, context.Now, -1);
        var roots = context.Write(Roots);
        roots.Set(actor, roots.Get(actor) with { Cleanup = wake });
    }
}
