using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// The whole authoritative continuation of an activity: unmanaged records in component stores of the actor.
// Nothing about where an activity is, what it waits for or what it still has to clean up is kept elsewhere.

public enum ActivityStatus
{
    /// <summary>No activity, or a finished one that a later start of another group superseded.</summary>
    None,
    Running,
    Suspended,

    /// <summary>No more progression; cleanup obligations are still outstanding.</summary>
    Ending,
    Completed,
    Failed,
    Cancelled,
}

public enum BranchPhase
{
    Inactive,

    /// <summary>The node has not run yet.</summary>
    Ready,

    /// <summary>A wait of the character's own time; suspension keeps what remains.</summary>
    Delay,

    /// <summary>A wait for a world instant, which passes whether or not the character is suspended.</summary>
    Deadline,
    Condition,

    /// <summary>Waiting for the branches it forked.</summary>
    Joining,

    /// <summary>A normal release of a held obligation was refused; see the blocker.</summary>
    Blocked,
    Done,
}

/// <summary>The root header, one per actor and execution group.</summary>
/// <param name="Activity">Index of the graph within the group.</param>
/// <param name="Status">Lifecycle.</param>
/// <param name="Outcome">The status an ending activity takes once its cleanup is settled.</param>
/// <param name="Reason">Why it failed; a runtime id resolved by inspection.</param>
/// <param name="Blocker">Why cleanup cannot proceed; zero when it can.</param>
/// <param name="FailedNode">The node that was refused, when failed.</param>
/// <param name="Cleanup">The pending cleanup wakeup of an ending activity.</param>
/// <param name="Tickets">Never reused wait identities, kept across restarts.</param>
/// <param name="Acquisitions">Orders held obligations; they are released in reverse.</param>
/// <param name="Run">How many activities this actor started in this group.</param>
/// <param name="Changed">The instant of the last start, suspension, resumption or ending.</param>
/// <param name="Suspended">How long this run has been suspended in suspensions that ended.</param>
public readonly record struct ActivityRoot(
    int Activity,
    ActivityStatus Status,
    ActivityStatus Outcome,
    int Reason,
    int Blocker,
    int FailedNode,
    RequestHandle Cleanup,
    long Tickets,
    long Acquisitions,
    uint Run,
    SimulationInstant Changed,
    long Transitions = 0,
    SimulationDuration Suspended = default);

/// <summary>Position and wait of one statically assigned branch.</summary>
/// <param name="Node">Index into the graph's node table.</param>
/// <param name="Phase">What the branch is doing at that node.</param>
/// <param name="Wake">
/// The pending wakeup, if any. A notification is admitted by ticket and named here while it is evaluated.
/// </param>
/// <param name="Due">The instant of a timed wait.</param>
/// <param name="Remaining">What was left of a delay when it was suspended.</param>
/// <param name="Ticket">Identity of the current condition wait, which a notification must name.</param>
public readonly record struct ActivityBranch(
    int Node,
    BranchPhase Phase,
    RequestHandle Wake,
    SimulationInstant Due,
    SimulationDuration Remaining,
    long Ticket);

/// <summary>A held cleanup obligation, with the release arguments captured when it was acquired.</summary>
public readonly record struct Obligation<TArgs>(long Order, int Node, TArgs Args)
    where TArgs : unmanaged
{
    public bool IsHeld => Order != 0;
}

/// <summary>A registered interest, with the arguments needed to withdraw exactly it.</summary>
public readonly record struct Interest<TArgs>(bool Active, TArgs Args, ActivityWaiter Waiter)
    where TArgs : unmanaged;

/// <summary>
/// Who waits, opaque to the domain that stores it. A domain keeps it beside whatever the wait is about and
/// hands it to <see cref="ActivityNotifier.Notify"/>; it never needs to know the graph.
/// </summary>
public readonly record struct ActivityWaiter(EntityId Actor, int Branch, long Ticket)
{
    public bool IsNone => Actor.IsNone;
}

/// <summary>Arguments of a condition's register and unregister commands.</summary>
public readonly record struct Watch<TArgs>(TArgs Args, ActivityWaiter Waiter)
    where TArgs : unmanaged;

/// <summary>The request of an execution group's queue. A branch of -1 is cleanup.</summary>
public readonly record struct ActivityWake(EntityId Actor, int Branch, long Ticket);

public static class ActivityRejection
{
    public const string NoActor = "activity.no-actor";
    public const string Busy = "activity.busy";

    /// <summary>A pending activation is outstanding; a direct start must not pass it.</summary>
    public const string Pending = "activity.pending";

    /// <summary>The pending activation, its awaited run or its revision is not the one named.</summary>
    public const string Superseded = "activity.superseded";

    /// <summary>The awaited run is no longer the one that ended last: the reservation can only be discarded.</summary>
    public const string Obsolete = "activity.obsolete";

    /// <summary>A deferred start was asked for an actor with nothing to wait for.</summary>
    public const string NotBusy = "activity.not-busy";
    public const string Inactive = "activity.inactive";
    public const string NotRunning = "activity.not-running";
    public const string NotSuspended = "activity.not-suspended";
    public const string Active = "activity.active";
    public const string Obligations = "activity.obligations";
    public const string NotBlocked = "activity.not-blocked";
    public const string NotRecoverable = "activity.not-recoverable";
    public const string Faulted = "activity.fault-unacknowledged";
    public const string Stale = "activity.stale";
    public const string Exhausted = "activity.runs-exhausted";
    public const string Nested = "activity.nested-progression";
    public const string NegativeDuration = "activity.negative-duration";
}

/// <summary>A definition or composition that cannot be executed. <see cref="Code"/> is stable.</summary>
public sealed class ActivityException : Exception
{
    public ActivityException(string code, string message)
        : base($"{code}: {message}") => Code = code;

    public ActivityException()
        : this("activity.invalid", "Invalid activity.")
    {
    }

    public ActivityException(string message)
        : this("activity.invalid", message)
    {
    }

    public ActivityException(string message, Exception innerException)
        : base(message, innerException) => Code = "activity.invalid";

    public string Code { get; }
}
