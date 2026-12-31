using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning;

/// <summary>What one actor wants to do, and what it was decided from.</summary>
/// <param name="Actor">With its generation, the incarnation decided for.</param>
/// <param name="Stamp">The plan's commitment stamp as the decision saw it; zero when there was no plan.</param>
/// <param name="Basis">The caller's identity of the evaluation.</param>
/// <param name="Actions">The desired plan, first action first. Copied into authority on acceptance.</param>
public readonly record struct Proposal<TAction>(EntityId Actor, long Stamp, long Basis, ReadOnlyMemory<TAction> Actions)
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

/// <summary>A retained plan to carry out again, as the caller saw it.</summary>
public readonly record struct PlanResume(EntityId Actor, long Stamp);

/// <summary>What becomes of a plan when the activity of its current action has ended.</summary>
public enum PlanProgression
{
    /// <summary>Go past the action and start the next.</summary>
    Advance,

    /// <summary>Start a fresh run of the same action. A run that ended the instant it began is retained instead.</summary>
    Repeat,

    /// <summary>Complete the plan and leave the rest undone.</summary>
    Finish,

    /// <summary>Keep the plan intended and idle, to be resumed or replaced.</summary>
    Retain,

    /// <summary>Withdraw the plan. A policy that wants a new decision asks for one itself.</summary>
    Invalidate,
}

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

    /// <summary>
    /// The authored progression policy, asked once when the run bound to the current action has ended. What it
    /// writes belongs to the same scope as the plan change, and rolls back with a refused next start. A policy
    /// that changes the plan itself supersedes what it returns.
    /// </summary>
    PlanProgression OnTerminal(
        SimContext context, in ActivityNotice notice, in PlanHeader header, in TAction action) =>
        notice.Outcome == ActivityStatus.Completed ? PlanProgression.Advance : PlanProgression.Invalidate;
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
    private readonly AtomicBody<PlanResume> _resume;
    private Operation<PlanResume, CommitmentResult>? _resumption;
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
        _resume = ResumeBody;
    }

    public PlanStore<TAction> Plans { get; }

    /// <summary>Accepts, defers or refuses one proposal in one scope.</summary>
    public Operation<Proposal<TAction>, CommitmentResult> Commit =>
        _operation ??= Operation.Define<Proposal<TAction>, CommitmentResult>("plan.commit", Access, CommitProposal);

    /// <summary>Starts the current action of a retained plan again, under the same validation.</summary>
    public Operation<PlanResume, CommitmentResult> Resume =>
        _resumption ??= Operation.Define<PlanResume, CommitmentResult>("plan.resume", Access, ResumeRetained);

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

        return Outcome(context, proposal.Actor, context.Atomic(proposal, _commit));
    }

    private CommitmentResult ResumeRetained(SimContext context, PlanResume resume) =>
        context.IsAlive(resume.Actor)
            ? Outcome(context, resume.Actor, context.Atomic(resume, _resume))
            : new(CommitmentOutcome.Obsolete, 0, ActivityRejection.NoActor);

    private CommitmentResult Outcome(SimContext context, EntityId actor, CommitResult result)
    {
        Plans.TryRead(context, actor, out var header);
        if (result.Status == CommitStatus.Rejected)
        {
            var outcome = result.Reason == PlanRejection.Obsolete ? CommitmentOutcome.Obsolete : CommitmentOutcome.Refused;
            return new(outcome, header.Revision, result.Reason);
        }

        var deferred = _runtime.TryReadPending(context, actor, out var pending) && pending.Outstanding;
        return new(deferred ? CommitmentOutcome.Deferred : CommitmentOutcome.Accepted, header.Revision, null);
    }

    private Decision CommitBody(SimContext context, Proposal<TAction> proposal)
    {
        var actor = proposal.Actor;
        Plans.TryRead(context, actor, out var header);
        if (header.Stamp != proposal.Stamp)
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

        // Admitted before the publication retires the old revision, so what both need is not asked for twice. A
        // refusal here or later rolls the whole scope back.
        if (Plans.Admit(context, actor, header.Revision, actions) is { } unmet)
        {
            return Decision.Reject(unmet);
        }

        if (Plans.Publish(context, actor, header.Stamp, actions) is { } unpublished)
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

    private Decision ResumeBody(SimContext context, PlanResume resume)
    {
        var actor = resume.Actor;
        if (Plans.Reactivate(context, actor, resume.Stamp) is { } reason)
        {
            return Decision.Reject(reason);
        }

        Plans.TryCurrent(context, actor, out var header, out var action);
        return ValidateAndStart(context, actor, header.Revision, in action);
    }

    private Decision ValidateAndStart(SimContext context, EntityId actor, long revision, in TAction action) =>
        _executor.Validate(context, actor, in action) is { } refused
            ? Decision.Reject(refused)
            : Start(context, actor, revision, in action);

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

        if (!Plans.TryRead(context, actor, out var header) || header.Revision != revision)
        {
            return Decision.Reject(PlanRejection.Obsolete);
        }

        return Plans.Bind(context, actor, header.Stamp, group.Index, root.Run) is { } reason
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
            var abandoned = context.Atomic((notice, 0), _abandon);
            if (abandoned.Status == CommitStatus.Rejected)
            {
                // A plan left neither carried nor withdrawn would hold its obligations for good.
                throw new SimulationException("plan.abandon", $"Abandoning the attempt of {notice.Actor} was refused: {abandoned.Reason}.");
            }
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
        if (!Plans.TryCurrent(context, actor, out var header, out var action) || !Carries(in header, in notice))
        {
            return Decision.Commit;
        }

        var progression = _executor.OnTerminal(context, in notice, in header, in action);
        if (!context.IsAlive(actor) || !Plans.TryRead(context, actor, out var now) || now.Stamp != header.Stamp)
        {
            return Decision.Commit;
        }

        string? refused;
        switch (progression)
        {
            case PlanProgression.Advance:
                refused = Plans.Advance(context, actor, header.Stamp);
                if (refused is null && Plans.TryCurrent(context, actor, out _, out var next))
                {
                    return ValidateAndStart(context, actor, header.Revision, in next);
                }

                break;
            case PlanProgression.Repeat when notice.At != header.Since:
                return ValidateAndStart(context, actor, header.Revision, in action);
            case PlanProgression.Repeat:
            case PlanProgression.Retain:
                refused = Plans.Retain(context, actor, header.Stamp);
                break;
            case PlanProgression.Finish:
                refused = Plans.Finish(context, actor, header.Stamp, notice.Outcome == ActivityStatus.Completed);
                break;
            case PlanProgression.Invalidate:
                refused = Plans.Invalidate(context, actor, header.Stamp);
                break;
            default:
                throw new SimulationException("plan.progression", $"Unknown progression {progression}.");
        }

        return refused is null ? Decision.Commit : Decision.Reject(refused);
    }

    private static bool Carries(in PlanHeader header, in ActivityNotice notice) =>
        header.Run == notice.Run && header.Group == notice.Group;

    // Records that an attempt could not be carried through, on the plan that made it and no other.
    private Decision AbandonBody(SimContext context, (ActivityNotice Notice, int Reason) abandoned)
    {
        var notice = abandoned.Notice;
        var actor = notice.Actor;
        var planned = Plans.TryRead(context, actor, out var header) && header.Status == PlanStatus.Active;
        var mine = planned && Carries(in header, in notice);
        if (Awaits(context, in notice))
        {
            _runtime.TryReadPending(context, actor, out var pending);
            mine = planned && header.Revision == pending.Correlation;
            var dropped = _runtime.Discard.Invoke(context, new(actor, pending.Revision));
            if (!dropped.Succeeded())
            {
                return Decision.Reject(dropped.Reason!);
            }
        }

        return mine && Plans.Invalidate(context, actor, header.Stamp) is { } reason
            ? Decision.Reject(reason)
            : Decision.Commit;
    }
}
