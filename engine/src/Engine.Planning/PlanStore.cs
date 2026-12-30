using System.Collections.Immutable;
using Engine.Simulation;

namespace Engine.Planning;

public enum PlanStatus : byte
{
    /// <summary>No plan: never published, or cleared.</summary>
    None,
    Active,
    Completed,
    Invalidated,
}

/// <summary>What is known about an actor's plan besides its actions.</summary>
/// <param name="Revision">Increases with every publication and survives clearing.</param>
/// <param name="Cursor">The action in progress or next; the length once completed.</param>
/// <param name="Status">Whether the remainder is still intended.</param>
/// <param name="Group">The activity group of the action in progress.</param>
/// <param name="Run">Its run; zero while no activity carries the current action.</param>
public readonly record struct PlanHeader(long Revision, int Cursor, PlanStatus Status, int Group, uint Run);

public static class PlanRejection
{
    /// <summary>The plan changed since the revision or cursor the caller saw.</summary>
    public const string Obsolete = "plan.obsolete";

    public const string Inactive = "plan.inactive";
    public const string Empty = "plan.empty";
}

/// <summary>A detached copy of a plan.</summary>
public sealed record PlanInspection<TAction>(PlanHeader Header, ImmutableArray<TAction> Actions)
    where TAction : unmanaged;

/// <summary>
/// One committed action sequence per actor, in a native sequence store beside its header. Advancing moves a
/// cursor and copies nothing. Every change needs an atomic scope and <see cref="WriteAccess"/>.
/// </summary>
public sealed class PlanStore<TAction>
    where TAction : unmanaged
{
    public PlanStore(SimulationWorld world, string name)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Actions = world.RegisterSequence<TAction>($"{name}.actions");
        Headers = world.RegisterComponent<PlanHeader>($"{name}.plan");
        ReadAccess = AccessSet.Of(Access.Read(Actions), Access.Read(Headers));
        WriteAccess = AccessSet.Of(Access.Structure(Actions), Access.Structure(Headers));
        Inspect = Operation.Define<EntityId, PlanInspection<TAction>?>($"{name}.inspect", ReadAccess, InspectBody);
    }

    public SequenceStore<TAction> Actions { get; }

    public ComponentStore<PlanHeader> Headers { get; }

    public AccessSet ReadAccess { get; }

    public AccessSet WriteAccess { get; }

    public Operation<EntityId, PlanInspection<TAction>?> Inspect { get; }

    /// <summary>False for an actor that never had a plan.</summary>
    public bool TryRead(SimContext context, EntityId actor, out PlanHeader header) =>
        context.Read(Headers).TryGet(actor, out header);

    /// <summary>The action at the cursor of an active plan.</summary>
    public bool TryCurrent(SimContext context, EntityId actor, out PlanHeader header, out TAction action)
    {
        action = default;
        return TryRead(context, actor, out header) && header.Status == PlanStatus.Active &&
            context.Read(Actions).TryGet(actor, header.Cursor, out action);
    }

    /// <summary>Copies the actions from the cursor on, or nothing when they do not fit.</summary>
    public bool CopyRemaining(SimContext context, EntityId actor, Span<TAction> destination, out int required)
    {
        required = 0;
        if (!TryRead(context, actor, out var header) || header.Status == PlanStatus.None)
        {
            return true;
        }

        var actions = context.Read(Actions);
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

    /// <summary>Replaces the plan if the actor's revision is still the one the caller saw.</summary>
    public string? Publish(SimContext context, EntityId actor, long expectedRevision, ReadOnlySpan<TAction> actions)
    {
        if (actions.IsEmpty)
        {
            return PlanRejection.Empty;
        }

        var headers = context.Write(Headers);
        var had = headers.TryGet(actor, out var header);
        if (header.Revision != expectedRevision)
        {
            return PlanRejection.Obsolete;
        }

        var sequence = context.Write(Actions);
        if (!sequence.Has(actor))
        {
            sequence.Attach(actor, actions.Length);
        }

        sequence.Replace(actor, actions);
        var next = new PlanHeader(header.Revision + 1, 0, PlanStatus.Active, 0, 0);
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

    /// <summary>Records the activity that carries the action at the cursor.</summary>
    public string? Bind(SimContext context, EntityId actor, long revision, int group, uint run)
    {
        if (!TryRevision(context, actor, revision, out var header))
        {
            return PlanRejection.Obsolete;
        }

        context.Write(Headers).Set(actor, header with { Group = group, Run = run });
        return null;
    }

    /// <summary>Finishes the action at <paramref name="cursor"/>; after the last one the plan is completed.</summary>
    public string? Advance(SimContext context, EntityId actor, long revision, int cursor)
    {
        if (!TryRead(context, actor, out var header) || header.Revision != revision || header.Cursor != cursor)
        {
            return PlanRejection.Obsolete;
        }

        if (header.Status != PlanStatus.Active)
        {
            return PlanRejection.Inactive;
        }

        var last = cursor + 1 >= context.Read(Actions).Count(actor);
        context.Write(Headers).Set(actor, header with
        {
            Cursor = cursor + 1,
            Status = last ? PlanStatus.Completed : PlanStatus.Active,
            Group = 0,
            Run = 0,
        });
        return null;
    }

    public string? Invalidate(SimContext context, EntityId actor, long revision)
    {
        if (!TryRevision(context, actor, revision, out var header))
        {
            return PlanRejection.Obsolete;
        }

        context.Write(Headers).Set(actor, header with { Status = PlanStatus.Invalidated, Group = 0, Run = 0 });
        return null;
    }

    /// <summary>Drops the actions and keeps the revision.</summary>
    public string? Clear(SimContext context, EntityId actor, long revision)
    {
        if (!TryRevision(context, actor, revision, out var header))
        {
            return PlanRejection.Obsolete;
        }

        context.Write(Headers).Set(actor, new PlanHeader(header.Revision, 0, PlanStatus.None, 0, 0));
        context.Write(Actions).Clear(actor);
        return null;
    }

    private bool TryRevision(SimContext context, EntityId actor, long revision, out PlanHeader header) =>
        TryRead(context, actor, out header) && header.Revision == revision;

    private PlanInspection<TAction>? InspectBody(SimContext context, EntityId actor)
    {
        if (!TryRead(context, actor, out var header))
        {
            return null;
        }

        var actions = context.Read(Actions);
        var copy = new TAction[actions.Has(actor) ? actions.Count(actor) : 0];
        if (copy.Length != 0)
        {
            actions.CopyTo(actor, copy, out _);
        }

        return new(header, [.. copy]);
    }
}
