using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>How one kind of actor moves. Its circle of the profile's radius is its movement collision shape.</summary>
public sealed record MovementPolicy
{
    public required string Name { get; init; }

    /// <summary>The navigation profile it is routed and clearance tested with.</summary>
    public required string Profile { get; init; }

    /// <summary>Centimetres per second on unmodified ground.</summary>
    public required double Speed { get; init; }

    /// <summary>Speed factors by authored material, positive; others are 1.</summary>
    public IReadOnlyDictionary<string, double> MaterialSpeeds { get; init; } = new Dictionary<string, double>();

    /// <summary>
    /// How long, in semantic time, a request may stay refused before it ends blocked. Null, the default, never
    /// ends it: waiting is then the game's to judge.
    /// </summary>
    public SimulationDuration? BlockedTolerance { get; init; }

    /// <summary>Name of the strategy an acquired actor starts with.</summary>
    public string Locomotion { get; init; } = "direct";
}

/// <summary>
/// The persistent physical interaction of one actor, independent of who controls its movement. Make it with
/// <see cref="MovementService.Interaction"/> and write it to <see cref="MovementService.Interactions"/>.
/// </summary>
/// <param name="Radius">The actor's body circle against other actors, in centimetres.</param>
/// <param name="Collides">
/// Categories it is kept apart from. Two actors with an interaction are kept apart when either names the other;
/// zero names nobody.
/// </param>
/// <param name="PassiveRole">Catalog role whose map stands for an actor without an interaction.</param>
public readonly record struct ActorInteraction(int Radius, uint Collides, int PassiveRole);

public enum MovementIntent
{
    None,
    Direction,
    Destination,
}

public enum MovementStatus
{
    /// <summary>No control owner.</summary>
    Released,

    /// <summary>Owned, with nothing requested.</summary>
    Idle,
    Active,

    /// <summary>The last step could not be taken; terminal only past the policy's tolerance.</summary>
    Blocked,

    /// <summary>At the entry of a connection, waiting for the game to complete or refuse the transition.</summary>
    AwaitingTransition,
    Arrived,
    Unreachable,
    Cancelled,
    Failed,

    /// <summary>Only in inspection: the receipt is no longer the actor's current one.</summary>
    Superseded,
}

public enum MovementReason
{
    None,
    Obstructed,
    InvalidStart,
    InvalidGoal,
    NoDomain,
    Unreachable,
    Unavailable,
    TransitionRefused,

    /// <summary>A relative destination's body is gone, outside navigation or in another context.</summary>
    InvalidTarget,

    /// <summary>The locomotion strategy chose to stand.</summary>
    Waiting,
}

/// <summary>Who controls an actor: a direct caller's tag, or one run of one activity group.</summary>
/// <param name="Group">Index of the activity group among those movement was composed with, or -1.</param>
public readonly record struct MovementOwner(int Group, uint Run, int Tag)
{
    public static MovementOwner Direct(int tag = 0) => new(-1, 0, tag);
}

/// <summary>
/// One request of one generation of control over an actor. Neither number is ever used again for the actor, so a
/// receipt never names a later control or a later request.
/// </summary>
/// <param name="Actor">The actor, with its generation.</param>
/// <param name="Token">The control: enough to redirect or release.</param>
/// <param name="Request">
/// The intent: needed to inspect or cancel it and to answer its transitions. Every accepted direction or
/// destination starts a new one; read it with <see cref="MovementService.Current"/>.
/// </param>
public readonly record struct MovementReceipt(EntityId Actor, long Token, long Request);

/// <summary>
/// The authoritative movement request of an actor. Routes are derived from it and discarded freely.
/// </summary>
public readonly record struct Mover
{
    public MovementOwner Owner { get; init; }

    public long Token { get; init; }

    /// <summary>Never reused per actor; names the current intent.</summary>
    public long Request { get; init; }

    /// <summary>The request the owning activity run last made, which is the one it waits for.</summary>
    public long Sent { get; init; }

    public int Policy { get; init; }

    public MovementIntent Intent { get; init; }

    public MovementStatus Status { get; init; }

    public MovementReason Reason { get; init; }

    public bool Terminal { get; init; }

    public double DirectionX { get; init; }

    public double DirectionZ { get; init; }

    public NavDestination Goal { get; init; }

    /// <summary>Offset of the exact position from the pose, at most half a centimetre per axis.</summary>
    public double FractionX { get; init; }

    public double FractionZ { get; init; }

    /// <summary>The derived corridor <see cref="Leg"/> and <see cref="Waypoint"/> count in.</summary>
    public long Route { get; init; }

    /// <summary>The leg of the corridor being walked.</summary>
    public int Leg { get; init; }

    /// <summary>The next waypoint of that leg.</summary>
    public int Waypoint { get; init; }

    public int Blocked { get; init; }

    /// <summary>Since when steps have been refused, when <see cref="Blocked"/> is not zero.</summary>
    public SimulationInstant BlockedSince { get; init; }

    /// <summary>Index of the selected strategy.</summary>
    public int Locomotion { get; init; }

    public Maneuver Maneuver { get; init; }

    public MovementProgress Progress { get; init; }

    /// <summary>Accepted velocity of the last step that moved, in centimetres a second.</summary>
    public double VelocityX { get; init; }

    public double VelocityZ { get; init; }

    public SimulationInstant MovedAt { get; init; }

    /// <summary>The awaited connection, or -1.</summary>
    public int Connection { get; init; }

    /// <summary>
    /// Whether the awaited connection was entered at its <see cref="TerrainConnection.To"/> end, against its
    /// authored direction. False when none is awaited.
    /// </summary>
    public bool EntryAtTo { get; init; }

    /// <summary>Never reused per actor; names one pending transition.</summary>
    public long Transition { get; init; }

    /// <summary>Up to where semantic time has been accounted for.</summary>
    public SimulationInstant Since { get; init; }

    /// <summary>
    /// How much suspended time of the owner's run has been taken out of <see cref="BlockedSince"/> and
    /// <see cref="MovementProgress.Advanced"/>.
    /// </summary>
    public SimulationDuration Paused { get; init; }
}

/// <param name="Connection">The awaited connection, or -1.</param>
public readonly record struct MovementState(
    MovementStatus Status, MovementReason Reason, bool Terminal, MovementIntent Intent, int Connection, long Transition);

public readonly record struct MovementAcquire(EntityId Actor, int Policy, int Tag = 0);

public readonly record struct MoveDirection(MovementReceipt Receipt, double X, double Z);

public readonly record struct MoveDestination(MovementReceipt Receipt, NavDestination Goal);

/// <summary>What completing a pending transition would do now. Neither a claim nor a guarantee.</summary>
public enum TransitionFeasibility
{
    Feasible,

    /// <summary>The receipt, owner or transition number is not the one pending.</summary>
    NotPending,

    /// <summary>The actor no longer stands at the entry.</summary>
    NotAtEntry,

    /// <summary>The structure or the profile does not permit the exit.</summary>
    Invalid,

    /// <summary>Actors stand in the exit; it may clear.</summary>
    Occupied,
}

public readonly record struct TransitionQuery(MovementReceipt Receipt, long Transition);

public readonly record struct MoveLocomotion(MovementReceipt Receipt, int Locomotion);

/// <summary>Watches a request for its end or, with a patience, for lack of progress.</summary>
public readonly record struct MovementWatch(MovementReceipt Receipt, SimulationDuration Patience);

/// <param name="Y">Elevation to present the actor at on the far side; null keeps it.</param>
public readonly record struct TransitionCompletion(MovementReceipt Receipt, long Transition, int? Y = null);

public readonly record struct TransitionRefusal(MovementReceipt Receipt, long Transition, bool Retry);

public static class MovementRejection
{
    public const string NoActor = "movement.no-actor";
    public const string Owned = "movement.owned";
    public const string Stale = "movement.stale";

    /// <summary>A running activity holds the control: it is not acquired again, nor released from outside.</summary>
    public const string Held = "movement.held";
    public const string NotRunning = "movement.not-running";
    public const string NotAwaiting = "movement.not-awaiting";
    public const string Moved = "movement.not-at-entry";
    public const string ExitInvalid = "movement.exit-invalid";
    public const string ExitOccupied = "movement.exit-occupied";
    public const string Invalid = "movement.invalid";

    /// <summary>Only an actor with a physical interaction is moved.</summary>
    public const string NoInteraction = "movement.no-interaction";
}
