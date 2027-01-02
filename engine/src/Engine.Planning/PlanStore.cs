using System.Collections.Immutable;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning;

public enum PlanStatus : byte
{
    /// <summary>No plan: never published, or cleared.</summary>
    None,
    Active,
    Completed,
    /// <summary>Withdrawn for good: the actions remain for inspection.</summary>
    Invalidated,

    /// <summary>Still intended but not being carried out: nothing advances it until it is resumed or replaced.</summary>
    Retained,
}

/// <summary>What is known about an actor's plan besides its actions.</summary>
/// <param name="Revision">Identifies the published action sequence: rises with every publication only.</param>
/// <param name="Cursor">
/// The action in progress or next: how many the plan has got past. Less than the count when a plan was finished early.
/// </param>
/// <param name="Status">Whether the remainder is still intended.</param>
/// <param name="Group">The activity group of the action in progress.</param>
/// <param name="Run">Its run; zero while no activity carries the current action.</param>
/// <param name="Stamp">
/// The commitment stamp: rises with every change of this actor's plan. A decision names the stamp it was made from.
/// Both numbers survive clearing, and overflow faults rather than wraps.
/// </param>
/// <param name="Since">When the run was bound.</param>
public readonly record struct PlanHeader(
    long Revision, int Cursor, PlanStatus Status, int Group, uint Run, long Stamp, SimulationInstant Since);

public static class PlanRejection
{
    /// <summary>The plan changed since the stamp the caller saw.</summary>
    public const string Obsolete = "plan.obsolete";

    /// <summary>The plan's status does not allow this.</summary>
    public const string Inactive = "plan.inactive";

    public const string Empty = "plan.empty";
}

/// <summary>A detached copy of a plan.</summary>
public sealed record PlanInspection<TAction>(PlanHeader Header, ImmutableArray<TAction> Actions)
    where TAction : unmanaged;

/// <summary>
/// One committed action sequence per actor, in a native sequence store beside its header; both are private to
/// this type. Advancing moves a cursor and copies nothing. Every change needs an atomic scope and
/// <see cref="WriteAccess"/>, names the stamp the caller saw, and changes nothing when refused.
/// </summary>
public sealed class PlanStore<TAction>
    where TAction : unmanaged
{
    private readonly SequenceStore<TAction> _actions;
    private readonly ComponentStore<PlanHeader> _headers;
    private readonly IPlanObligations<TAction>[] _obligations;

    /// <param name="obligations">What revisions promise; retired here when a revision stops being intended.</param>
    public PlanStore(SimulationWorld world, string name, params IPlanObligations<TAction>[] obligations)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _actions = world.RegisterSequence<TAction>($"{name}.actions");
        _headers = world.RegisterComponent<PlanHeader>($"{name}.plan");
        ReadAccess = AccessSet.Of(Access.Read(_actions), Access.Read(_headers));
        _obligations = [.. obligations];
        WriteAccess = AccessSet.Of(Access.Structure(_actions), Access.Structure(_headers));
        foreach (var obligation in _obligations)
        {
            WriteAccess = AccessSet.Union(WriteAccess, obligation.Access);
        }
        Inspect = Operation.Define<EntityId, PlanInspection<TAction>?>($"{name}.inspect", ReadAccess, InspectBody);
    }

    public AccessSet ReadAccess { get; }

    public AccessSet WriteAccess { get; }

    /// <summary>Whether revisions carry obligations, which need an actual revision to be admitted under.</summary>
    internal bool HasObligations => _obligations.Length != 0;

    public Operation<EntityId, PlanInspection<TAction>?> Inspect { get; }

    /// <summary>Makes room for an actor's plans ahead of the first.</summary>
    public void Prepare(SimContext context, EntityId actor, int capacity)
    {
        var sequence = context.Write(_actions);
        if (sequence.Has(actor))
        {
            sequence.Reserve(actor, capacity);
        }
        else
        {
            sequence.Attach(actor, capacity);
        }
    }

    /// <summary>
    /// Declares the plans. Actions are stored as they are; a number in them that names something needs a
    /// reference of the game.
    /// </summary>
    /// <param name="runtime">The activity runtime whose runs carry these plans, or null.</param>
    public void Declare(SaveDeclaration save, ActivityRuntime? runtime)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(_actions);
        save.Saved(_headers);
        if (runtime is not null)
        {
            // Only a plan with a run names a group.
            save.TranslateOnce<PlanHeader>((header, names) =>
                header.Run == 0 ? header : header with { Group = names.Map("activity.groups", header.Group) });
        }
    }

    /// <summary>What the action sequences of all actors hold and retain.</summary>
    public SequenceStatistics Measure() => _actions.Measure();

    /// <summary>False for an actor that never had a plan.</summary>
    public bool TryRead(SimContext context, EntityId actor, out PlanHeader header) =>
        context.Read(_headers).TryGet(actor, out header);

    /// <summary>The action at the cursor of an active plan.</summary>
    public bool TryCurrent(SimContext context, EntityId actor, out PlanHeader header, out TAction action)
    {
        action = default;
        return TryRead(context, actor, out header) && header.Status == PlanStatus.Active &&
            context.Read(_actions).TryGet(actor, header.Cursor, out action);
    }

    /// <summary>Copies the actions from the cursor on, or nothing when they do not fit.</summary>
    public bool CopyRemaining(SimContext context, EntityId actor, Span<TAction> destination, out int required)
    {
        required = 0;
        if (!TryRead(context, actor, out var header) || header.Status == PlanStatus.None)
        {
            return true;
        }

        var actions = context.Read(_actions);
        required = Math.Max(0, actions.Count(actor) - header.Cursor);
        if (destination.Length < required)
        {
            return false;
        }

        for (var i = 0; i < required; i++)
        {
            actions.TryGet(actor, header.Cursor + i, out destination[i]);
        }

        return true;
    }

    /// <summary>Replaces the plan, whatever its status. An actor that never had one has stamp zero.</summary>
    public string? Publish(SimContext context, EntityId actor, long stamp, ReadOnlySpan<TAction> actions)
    {
        if (actions.IsEmpty)
        {
            return PlanRejection.Empty;
        }

        var headers = context.Write(_headers);
        var had = headers.TryGet(actor, out var header);
        if (header.Stamp != stamp)
        {
            return PlanRejection.Obsolete;
        }

        if (had && Retire(context, actor, in header) is { } held)
        {
            return held;
        }

        var next = new PlanHeader(
            checked(header.Revision + 1), 0, PlanStatus.Active, 0, 0, checked(header.Stamp + 1), default);
        var sequence = context.Write(_actions);
        if (!sequence.Has(actor))
        {
            sequence.Attach(actor, actions.Length);
        }

        sequence.Replace(actor, actions);
        if (had)
        {
            headers.Set(actor, next);
        }
        else
        {
            headers.Add(actor, next);
        }

        return null;
    }

    /// <summary>Records the activity that carries the action at the cursor. Only the commitment knows real runs.</summary>
    internal string? Bind(SimContext context, EntityId actor, long stamp, int group, uint run)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        if (header.Status != PlanStatus.Active)
        {
            return PlanRejection.Inactive;
        }

        return Write(context, actor, header with { Group = group, Run = run, Since = context.Now });
    }

    /// <summary>Goes past the action at the cursor; after the last one the plan is completed.</summary>
    public string? Advance(SimContext context, EntityId actor, long stamp)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        if (header.Status != PlanStatus.Active)
        {
            return PlanRejection.Inactive;
        }

        var last = header.Cursor + 1 >= context.Read(_actions).Count(actor);
        if (last && Retire(context, actor, in header) is { } held)
        {
            return held;
        }

        return Write(context, actor, header with
        {
            Cursor = header.Cursor + 1,
            Status = last ? PlanStatus.Completed : PlanStatus.Active,
            Group = 0,
            Run = 0,
        });
    }

    /// <summary>
    /// Completes an active or retained plan without running what remains. <paramref name="pastCurrent"/> counts
    /// the action at the cursor as done.
    /// </summary>
    public string? Finish(SimContext context, EntityId actor, long stamp, bool pastCurrent)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        if (header.Status is not (PlanStatus.Active or PlanStatus.Retained))
        {
            return PlanRejection.Inactive;
        }

        if (Retire(context, actor, in header) is { } held)
        {
            return held;
        }

        return Write(context, actor, header with
        {
            Cursor = header.Cursor + (pastCurrent ? 1 : 0),
            Status = PlanStatus.Completed,
            Group = 0,
            Run = 0,
        });
    }

    /// <summary>Stops carrying out an active plan while keeping it intended. Already retained changes nothing.</summary>
    public string? Retain(SimContext context, EntityId actor, long stamp)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        return header.Status switch
        {
            PlanStatus.Retained => null,
            PlanStatus.Active => Write(context, actor, header with { Status = PlanStatus.Retained, Group = 0, Run = 0 }),
            _ => PlanRejection.Inactive,
        };
    }

    /// <summary>Makes a retained plan active again, to be bound in the same scope.</summary>
    internal string? Reactivate(SimContext context, EntityId actor, long stamp)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        return header.Status == PlanStatus.Retained
            ? Write(context, actor, header with { Status = PlanStatus.Active })
            : PlanRejection.Inactive;
    }

    /// <summary>
    /// Withdraws an active or retained plan. An invalidated or cleared one is left as it is, and a completed one
    /// is refused.
    /// </summary>
    public string? Invalidate(SimContext context, EntityId actor, long stamp)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        return header.Status switch
        {
            PlanStatus.Active or PlanStatus.Retained => Retire(context, actor, in header) ??
                Write(context, actor, header with { Status = PlanStatus.Invalidated, Group = 0, Run = 0 }),
            PlanStatus.Completed => PlanRejection.Inactive,
            _ => null,
        };
    }

    /// <summary>Drops the actions and keeps revision and stamp. Already cleared changes nothing.</summary>
    public string? Clear(SimContext context, EntityId actor, long stamp)
    {
        if (!TryStamp(context, actor, stamp, out var header))
        {
            return PlanRejection.Obsolete;
        }

        if (header.Status == PlanStatus.None)
        {
            return null;
        }

        if (Retire(context, actor, in header) is { } held)
        {
            return held;
        }

        Write(context, actor, new PlanHeader(header.Revision, 0, PlanStatus.None, 0, 0, header.Stamp, default));
        context.Write(_actions).Clear(actor);
        return null;
    }

    /// <summary>Admits a prospective revision's obligations; the publication must follow in the same scope.</summary>
    internal string? Admit(SimContext context, EntityId actor, long revision, ReadOnlySpan<TAction> actions)
    {
        foreach (var obligation in _obligations)
        {
            if (obligation.Admit(context, actor, revision, checked(revision + 1), actions) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    // The only place a revision's obligations end. A revision no longer intended has none left.
    private string? Retire(SimContext context, EntityId actor, in PlanHeader header)
    {
        if (header.Status is not (PlanStatus.Active or PlanStatus.Retained))
        {
            return null;
        }

        foreach (var obligation in _obligations)
        {
            if (obligation.Retire(context, actor, header.Revision) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    // Every change of an existing header goes through here, so none can leave the stamp behind.
    private string? Write(SimContext context, EntityId actor, PlanHeader header)
    {
        context.Write(_headers).Set(actor, header with { Stamp = checked(header.Stamp + 1) });
        return null;
    }

    private bool TryStamp(SimContext context, EntityId actor, long stamp, out PlanHeader header) =>
        TryRead(context, actor, out header) && header.Stamp == stamp;

    private PlanInspection<TAction>? InspectBody(SimContext context, EntityId actor)
    {
        if (!TryRead(context, actor, out var header))
        {
            return null;
        }

        var actions = context.Read(_actions);
        var copy = new TAction[actions.Has(actor) ? actions.Count(actor) : 0];
        if (copy.Length != 0)
        {
            actions.CopyTo(actor, copy, out _);
        }

        return new(header, [.. copy]);
    }
}
