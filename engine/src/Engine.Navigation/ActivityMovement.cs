using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Navigation;

public readonly record struct ActivityMover(EntityId Actor, int Policy);

public readonly record struct ActivityDestination(EntityId Actor, NavDestination Goal);

/// <summary>The state of the reusable movement subactivity; set policy and goal when calling it.</summary>
public readonly record struct MoveJob(int Policy, NavDestination Goal, MovementReceipt Receipt, MovementStatus Outcome)
{
    /// <summary>How long without meaningful progress before the job gives up; zero waits for the request's end.</summary>
    public SimulationDuration Patience { get; init; }
}

/// <summary>Movement owned by the running activity of one group: ownership names the actor's current run.</summary>
public sealed class ActivityMovement
{
    public const string NotArrived = "movement.not-arrived";

    internal ActivityMovement(
        Operation<ActivityMover, CommitResult> acquire,
        Operation<ActivityMover, CommitResult> release,
        Operation<ActivityDestination, CommitResult> go,
        Operation<EntityId, MovementReceipt> current,
        Operation<MovementReceipt, bool> settled,
        Operation<MovementReceipt, MovementStatus> outcome,
        Operation<MovementWatch, bool> watched,
        Operation<MovementReceipt, MovementReport> report)
    {
        (Acquire, Release, Go, Current, Settled, Outcome, Watched, Report) =
            (acquire, release, go, current, settled, outcome, watched, report);
    }

    /// <summary>Whether the request ended, or has made no progress for the watch's patience.</summary>
    public Operation<MovementWatch, bool> Watched { get; }

    /// <summary>Status, reason and progress, for a game's own thresholds.</summary>
    public Operation<MovementReceipt, MovementReport> Report { get; }

    /// <summary>Takes control for the actor's run. A run already holding it is refused and keeps it.</summary>
    public Operation<ActivityMover, CommitResult> Acquire { get; }

    /// <summary>Releases only what this run holds, also while the activity is ending.</summary>
    public Operation<ActivityMover, CommitResult> Release { get; }

    public Operation<ActivityDestination, CommitResult> Go { get; }

    /// <summary>The receipt of the request this run last made with <see cref="Go"/>.</summary>
    public Operation<EntityId, MovementReceipt> Current { get; }

    /// <summary>Whether the request can make no further progress.</summary>
    public Operation<MovementReceipt, bool> Settled { get; }

    public Operation<MovementReceipt, MovementStatus> Outcome { get; }

    /// <summary>
    /// Acquire, go to the goal, wait until the request settles, release. Anything but arrival fails the
    /// activity with <see cref="NotArrived"/>. <paramref name="poll"/> reevaluates the waiting actor alone.
    /// </summary>
    public ActivityDefinition<MoveJob> Define(string name, SimulationDuration poll) => Activity.Define<MoveJob>(name, activity => activity
        .Holding(
            Acquire,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            Release,
            static (actor, job) => new ActivityMover(actor, job.Policy),
            held => held
                .Command(Go, static (actor, job) => new ActivityDestination(actor, job.Goal))
                .Query(Current, static (actor, _) => actor, static (job, receipt) => job with { Receipt = receipt })
                .WaitFor(ActivityCondition.Polled(
                    Watched, static (EntityId _, MoveJob job) => new MovementWatch(job.Receipt, job.Patience), poll))
                .Query(Outcome, static (_, job) => job.Receipt, static (job, status) => job with { Outcome = status })
                .Require(static job => job.Outcome == MovementStatus.Arrived, NotArrived)));
}

public sealed partial class MovementService
{
    /// <summary>The operations activities of <paramref name="group"/> compose. Call before the group is sealed.</summary>
    public ActivityMovement ForActivity(ActivityGroup group)
    {
        var index = Array.IndexOf(_groups, group);
        if (index < 0)
        {
            throw new SimulationException("movement.invalid", "Movement was not composed with that activity group.");
        }

        var prefix = $"{group.Name}.movement";
        bool Owner(SimContext context, EntityId actor, out MovementOwner owner)
        {
            var found = group.TryReadRoot(context, actor, out var root);
            owner = new MovementOwner(index, root.Run, 0);
            return found;
        }

        return new ActivityMovement(
            Composed.Atomic<ActivityMover>($"{prefix}.acquire", ControlAccess, (context, args) =>
            {
                if (!Owner(context, args.Actor, out var owner) || !Running(context, args.Actor, in owner, out _))
                {
                    return Decision.Reject(MovementRejection.NotRunning);
                }

                // Overlapping scopes of one run would release each other's control, so there is only ever one.
                if (context.Read(Movers).TryGet(args.Actor, out var held) && held.Status != MovementStatus.Released && held.Owner == owner)
                {
                    return Decision.Reject(MovementRejection.Held);
                }

                return TryAcquire(context, args.Actor, args.Policy, owner);
            }),
            Composed.Atomic<ActivityMover>($"{prefix}.release", ControlAccess, (context, args) =>
            {
                if (Owner(context, args.Actor, out var owner) && context.Read(Movers).TryGet(args.Actor, out var mover) &&
                    mover.Status != MovementStatus.Released && mover.Owner == owner)
                {
                    Drop(context, args.Actor, in mover);
                }

                return Decision.Commit;
            }),
            Composed.Atomic<ActivityDestination>($"{prefix}.go", ControlAccess, (context, args) =>
            {
                if (!Owner(context, args.Actor, out var owner) || !context.Read(Movers).TryGet(args.Actor, out var mover) || mover.Owner != owner)
                {
                    return Decision.Reject(MovementRejection.Stale);
                }

                var control = new MovementReceipt(args.Actor, mover.Token, mover.Request);
                if (Destination.Invoke(context, new MoveDestination(control, args.Goal)) is { Reason: { } refused })
                {
                    return Decision.Reject(refused);
                }

                // Noted in the commit that makes the request, so that a redirection after it cannot be taken for it.
                var movers = context.Write(Movers);
                var made = movers.Get(args.Actor);
                movers.Set(args.Actor, made with { Sent = made.Request });
                return Decision.Commit;
            }),
            Operation.Define<EntityId, MovementReceipt>($"{prefix}.sent", Current.Access, (context, actor) =>
                Owner(context, actor, out var owner) && context.Read(Movers).TryGet(actor, out var mover) &&
                mover.Status != MovementStatus.Released && mover.Owner == owner
                    ? new MovementReceipt(actor, mover.Token, mover.Sent)
                    : new MovementReceipt(actor, 0, 0)),
            Operation.Define<MovementReceipt, bool>($"{prefix}.settled", Inspect.Access, (context, receipt) =>
                Inspect.Invoke(context, receipt).Terminal),
            Operation.Define<MovementReceipt, MovementStatus>($"{prefix}.outcome", Inspect.Access, (context, receipt) =>
                Inspect.Invoke(context, receipt).Status),
            Operation.Define<MovementWatch, bool>($"{prefix}.watched", Report.Access, (context, watch) =>
            {
                var report = Report.Invoke(context, watch.Receipt);
                return Inspect.Invoke(context, watch.Receipt).Terminal ||
                    (watch.Patience > SimulationDuration.Zero && report.Progress.Stalled(context.Now, watch.Patience));
            }),
            Report);
    }
}
