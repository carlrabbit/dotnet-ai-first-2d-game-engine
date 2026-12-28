using System.Collections.Immutable;
using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// Detached values read under admitted access from the authoritative records. Nothing is logged or shadowed.

public sealed record BranchSnapshot(
    int Branch,
    string Node,
    string Kind,
    BranchPhase Phase,
    SimulationInstant? Due,
    SimulationDuration? Remaining,
    string? Cue,
    bool WakePending);

/// <summary>A state or interest record, by the store that holds it.</summary>
public sealed record SlotSnapshot(string Store, object Value);

public sealed record ObligationSnapshot(string AcquiredAt, string Release, object Arguments, long Order);

public sealed record ActivitySnapshot(
    EntityId Actor,
    string Group,
    string Activity,
    ActivityStatus Status,
    ActivityStatus Outcome,
    string? Reason,
    string? Blocker,
    string? FailedNode,
    uint Run,
    bool CleanupPending,
    ImmutableArray<BranchSnapshot> Branches,
    ImmutableArray<SlotSnapshot> Bindings,
    ImmutableArray<ObligationSnapshot> Obligations)
{
    internal static ActivitySnapshot Read(SimContext context, ActivityGroup group, EntityId actor, in ActivityRoot root)
    {
        var activity = group.ActivityOf(in root);
        var queue = context.Read(group.Queue);
        var branches = ImmutableArray.CreateBuilder<BranchSnapshot>();
        for (var i = 0; i < activity.BranchCount; i++)
        {
            var branch = context.Read(group.Branches[i]).Get(actor);
            if (branch.Phase == BranchPhase.Inactive && root.Status != ActivityStatus.Suspended && i != 0)
            {
                continue;
            }

            var node = activity.Nodes[branch.Node];
            var timed = branch.Phase is BranchPhase.Delay or BranchPhase.Deadline ||
                (branch.Phase == BranchPhase.Condition && branch.Due != default);
            branches.Add(new BranchSnapshot(
                i,
                node.Path,
                node.Kind,
                branch.Phase,
                timed && root.Status == ActivityStatus.Running ? branch.Due : null,
                branch.Phase == BranchPhase.Delay && root.Status == ActivityStatus.Suspended ? branch.Remaining : null,
                node.Cue,
                !branch.Wake.IsNone && queue.TryGet(branch.Wake, out _)));
        }

        var bindings = ImmutableArray.CreateBuilder<SlotSnapshot>();
        foreach (var slot in activity.Slots)
        {
            // Held obligations are reported below.
            if (slot.Untyped.Name.StartsWith($"{group.Name}.hold.", StringComparison.Ordinal))
            {
                continue;
            }

            if (slot.Peek(context, actor) is { } value)
            {
                bindings.Add(new SlotSnapshot(slot.Untyped.Name, value));
            }
        }

        var obligations = ImmutableArray.CreateBuilder<ObligationSnapshot>();
        foreach (var slot in activity.Obligations)
        {
            if (slot.Held(context, actor) != 0)
            {
                var (node, arguments, order) = slot.Describe(context, actor);
                obligations.Add(new ObligationSnapshot(activity.Nodes[node].Path, slot.ReleaseReference.Name, arguments, order));
            }
        }

        return new ActivitySnapshot(
            actor,
            group.Name,
            activity.Name,
            root.Status,
            root.Outcome,
            group.Runtime.Reason(root.Reason),
            group.Runtime.Reason(root.Blocker),
            root.Status == ActivityStatus.Failed || (root.Status == ActivityStatus.Ending && root.Outcome == ActivityStatus.Failed)
                ? activity.Nodes[root.FailedNode].Path
                : null,
            root.Run,
            !root.Cleanup.IsNone && queue.TryGet(root.Cleanup, out _),
            branches.ToImmutable(),
            bindings.ToImmutable(),
            [.. obligations.OrderBy(o => o.Order)]);
    }
}
