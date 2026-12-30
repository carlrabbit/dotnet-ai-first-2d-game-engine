using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning;

/// <summary>What one actor wants to do, and what it was decided from.</summary>
/// <param name="Actor">With its generation, the incarnation decided for.</param>
/// <param name="Revision">The plan revision the decision saw.</param>
/// <param name="Cursor">The plan cursor the decision saw.</param>
/// <param name="Basis">The caller's identity of the evaluation.</param>
/// <param name="Actions">The desired plan, first action first. Copied into authority on acceptance.</param>
public readonly record struct Proposal<TAction>(
    EntityId Actor, long Revision, int Cursor, long Basis, ReadOnlyMemory<TAction> Actions)
    where TAction : unmanaged;

public enum CommitmentOutcome
{
    /// <summary>The actor or its plan moved on since the decision; nothing changed.</summary>
    Obsolete,

    /// <summary>The first action is not possible now; nothing changed.</summary>
    Refused,

    /// <summary>The plan is published and its first activity started.</summary>
    Accepted,

    /// <summary>The plan is published and its first activity waits for cleanup of the previous one.</summary>
    Deferred,
}

public readonly record struct CommitmentResult(CommitmentOutcome Outcome, long Revision, string? Reason);

/// <summary>
/// How a game turns its actions into activities. Every member runs inside the caller's atomic scope. The same
/// validation guards an immediate start, a deferred activation and every following action.
/// </summary>
public interface IPlanExecutor<TAction>
    where TAction : unmanaged
{
    /// <summary>What the members read and write besides activity control.</summary>
    AccessSet Access { get; }

    /// <summary>Null when the action is possible now.</summary>
    string? Validate(SimContext context, EntityId actor, in TAction action);

    CommitResult Start(SimContext context, EntityId actor, in TAction action);

    /// <summary>Reserves the action's activity behind the current one.</summary>
    CommitResult Defer(SimContext context, EntityId actor, in TAction action, long correlation);
}

/// <summary>
/// Commits proposals one actor at a time and carries the plan forward as its activities finish. Compose after
/// the runtime's activities; give <see cref="OnNotice"/> to every group that carries plan actions.
/// </summary>
public sealed class PlanCommitment<TAction>
    where TAction : unmanaged
{
    private readonly ActivityRuntime _runtime;
    private readonly IPlanExecutor<TAction> _executor;
    private readonly AtomicBody<Proposal<TAction>> _commit;
    private readonly AtomicBody<ActivityNotice> _activate;
    private readonly AtomicBody<ActivityNotice> _continue;
    private readonly AtomicBody<(ActivityNotice Notice, int Reason)> _abandon;
    private Operation<Proposal<TAction>, CommitmentResult>? _operation;
    private Operation<ActivityNotice, CommitResult>? _notices;

    public PlanCommitment(PlanStore<TAction> plans, ActivityRuntime runtime, IPlanExecutor<TAction> executor)
    {
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(executor);
        Plans = plans;
        _runtime = runtime;
        _executor = executor;
        _commit = CommitBody;
        _activate = ActivateBody;
        _continue = ContinueBody;
        _abandon = AbandonBody;
    }

    public PlanStore<TAction> Plans { get; }

    /// <summary>Accepts, defers or refuses one proposal in one scope.</summary>
    public Operation<Proposal<TAction>, CommitmentResult> Commit =>
        _operation ??= Operation.Define<Proposal<TAction>, CommitmentResult>("plan.commit", Access, CommitProposal);

    /// <summary>The lifecycle consumer. Idempotent: a repeated or stale notice changes nothing.</summary>
    public Operation<ActivityNotice, CommitResult> OnNotice =>
        _notices ??= Operation.Define<ActivityNotice, CommitResult>("plan.progress", Access, Progress);

    private AccessSet Access => AccessSet.Union(_runtime.ControlAccess(), Plans.WriteAccess, _executor.Access);

    private CommitmentResult CommitProposal(SimContext context, Proposal<TAction> proposal)
    {
        if (!context.IsAlive(proposal.Actor))
        {
            return new(CommitmentOutcome.Obsolete, 0, ActivityRejection.NoActor);
        }

        var result = context.Atomic(proposal, _commit);
        Plans.TryRead(context, proposal.Actor, out var header);
        if (result.Status == CommitStatus.Rejected)
        {
            var outcome = result.Reason == PlanRejection.Obsolete ? CommitmentOutcome.Obsolete : CommitmentOutcome.Refused;
            return new(outcome, header.Revision, result.Reason);
        }

        var deferred = _runtime.TryReadPending(context, proposal.Actor, out var pending) && pending.Outstanding;
        return new(deferred ? CommitmentOutcome.Deferred : CommitmentOutcome.Accepted, header.Revision, null);
    }

    private Decision CommitBody(SimContext context, Proposal<TAction> proposal)
    {
        var actor = proposal.Actor;
        Plans.TryRead(context, actor, out var header);
        if (header.Revision != proposal.Revision || header.Cursor != proposal.Cursor)
        {
            return Decision.Reject(PlanRejection.Obsolete);
        }

        var actions = proposal.Actions.Span;
        if (actions.IsEmpty)
        {
            return Decision.Reject(PlanRejection.Empty);
        }

        var first = actions[0];
        if (_executor.Validate(context, actor, in first) is { } refused)
        {
            return Decision.Reject(refused);
        }

        if (_runtime.TryReadPending(context, actor, out var pending) && pending.Outstanding)
        {
            var discarded = _runtime.Discard.Invoke(context, new(actor, pending.Revision));
            if (!discarded.Succeeded())
            {
                return Decision.Reject(discarded.Reason!);
            }
        }

        if (_runtime.TryReadActive(context, actor, out _, out var root) && root.Status != ActivityStatus.Ending)
        {
            var cancelled = _runtime.Cancel.Invoke(context, actor);
            if (!cancelled.Succeeded())
            {
                return Decision.Reject(cancelled.Reason!);
            }
        }

        if (Plans.Publish(context, actor, header.Revision, actions) is { } unpublished)
        {
            return Decision.Reject(unpublished);
        }

        if (_runtime.TryReadActive(context, actor, out _, out _))
        {
            var reserved = _executor.Defer(context, actor, in first, header.Revision + 1);
            return reserved.Succeeded() ? Decision.Commit : Decision.Reject(reserved.Reason!);
        }

        return Start(context, actor, header.Revision + 1, in first);
    }

    private Decision Start(SimContext context, EntityId actor, long revision, in TAction action)
    {
        var started = _executor.Start(context, actor, in action);
        if (!started.Succeeded())
        {
            return Decision.Reject(started.Reason!);
        }

        return Bind(context, actor, revision);
    }

    private Decision Bind(SimContext context, EntityId actor, long revision)
    {
        if (!_runtime.TryReadActive(context, actor, out var group, out var root))
        {
            return Decision.Reject(ActivityRejection.Inactive);
        }

        return Plans.Bind(context, actor, revision, group.Index, root.Run) is { } reason
            ? Decision.Reject(reason)
            : Decision.Commit;
    }

    private CommitResult Progress(SimContext context, ActivityNotice notice)
    {
        if (notice.Kind != ActivityNoticeKind.Terminated || !context.IsAlive(notice.Actor))
        {
            return new(CommitStatus.NoChange, 0, null);
        }

        var body = Awaits(context, in notice) ? _activate : _continue;
        var result = context.Atomic(notice, body);
        if (result.Status == CommitStatus.Rejected)
        {
            // The attempt is rolled back; what it could not do is recorded on its own, and not retried.
            context.Atomic((notice, 0), _abandon);
        }

        return result;
    }

    private bool Awaits(SimContext context, in ActivityNotice notice) =>
        _runtime.TryReadPending(context, notice.Actor, out var pending) && pending.Outstanding &&
        pending.AwaitedGroup == notice.Group && pending.AwaitedRun == notice.Run;

    private Decision ActivateBody(SimContext context, ActivityNotice notice)
    {
        var actor = notice.Actor;
        _runtime.TryReadPending(context, actor, out var pending);
        if (!Plans.TryCurrent(context, actor, out var header, out var action) || header.Revision != pending.Correlation)
        {
            var dropped = _runtime.Discard.Invoke(context, new(actor, pending.Revision));
            return dropped.Succeeded() ? Decision.Commit : Decision.Reject(dropped.Reason!);
        }

        if (_executor.Validate(context, actor, in action) is { } refused)
        {
            return Decision.Reject(refused);
        }

        var started = _runtime.Activate.Invoke(context, new(actor, pending.Revision));
        return started.Succeeded() ? Bind(context, actor, header.Revision) : Decision.Reject(started.Reason!);
    }

    private Decision ContinueBody(SimContext context, ActivityNotice notice)
    {
        var actor = notice.Actor;
        if (!Plans.TryCurrent(context, actor, out var header, out _) || header.Run != notice.Run || header.Group != notice.Group)
        {
            return Decision.Commit;
        }

        if (notice.Outcome != ActivityStatus.Completed)
        {
            Plans.Invalidate(context, actor, header.Revision);
            return Decision.Commit;
        }

        Plans.Advance(context, actor, header.Revision, header.Cursor);
        if (!Plans.TryCurrent(context, actor, out _, out var next))
        {
            return Decision.Commit;
        }

        return _executor.Validate(context, actor, in next) is { } refused
            ? Decision.Reject(refused)
            : Start(context, actor, header.Revision, in next);
    }

    private Decision AbandonBody(SimContext context, (ActivityNotice Notice, int Reason) abandoned)
    {
        var notice = abandoned.Notice;
        var actor = notice.Actor;
        if (Awaits(context, in notice))
        {
            _runtime.TryReadPending(context, actor, out var pending);
            var dropped = _runtime.Discard.Invoke(context, new(actor, pending.Revision));
            if (!dropped.Succeeded())
            {
                return Decision.Reject(dropped.Reason!);
            }
        }

        if (Plans.TryRead(context, actor, out var header) && header.Status == PlanStatus.Active)
        {
            Plans.Invalidate(context, actor, header.Revision);
        }

        return Decision.Commit;
    }
}
