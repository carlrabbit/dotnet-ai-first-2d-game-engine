using Engine.Simulation;

namespace Engine.Gameplay.Activities;

public enum ActivityNoticeKind
{
    Started,
    Suspended,
    Resumed,

    /// <summary>Progression is over; obligations are still held.</summary>
    Ending,

    /// <summary>The run is finished and holds nothing. Exactly once per run.</summary>
    Terminated,

    /// <summary>A release was refused during cleanup; the run is still ending.</summary>
    CleanupBlocked,
}

/// <summary>One committed lifecycle transition.</summary>
/// <param name="Group">The group's <see cref="ActivityGroup.Index"/>.</param>
/// <param name="Actor">With its generation, the actor's incarnation.</param>
/// <param name="Run">Which activity of the actor in the group.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Outcome">How it ends for Ending and Terminated; otherwise the status entered.</param>
/// <param name="Sequence">Orders the transitions of one actor in one group.</param>
/// <param name="At">The instant of the transition.</param>
public readonly record struct ActivityNotice(
    int Group,
    EntityId Actor,
    uint Run,
    ActivityNoticeKind Kind,
    ActivityStatus Outcome,
    long Sequence,
    SimulationInstant At);
