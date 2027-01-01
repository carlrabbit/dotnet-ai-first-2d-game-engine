using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// What a save keeps of the activities: every store of every group, the group, activity and text numbers by
// name, and the shape of each compiled graph, which a run in progress depends on.
public sealed partial class ActivityRuntime
{
    /// <summary>
    /// Declares every store of the composed groups and deferrals. Call it once the runtime is composed. The
    /// types of activity states, obligations and watches are stored as they are; a number in one of them that
    /// names something needs a reference of the game.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.EngineNames("activity.groups", [.. _groups.Select(g => g.Name)]);
        save.EngineNames("activity.texts", _reasonTexts, first: 1, none: 0, intern: Intern);
        save.Reference<ActivityNotice>("Group", "activity.groups");
        foreach (var group in _groups)
        {
            group.Declare(save);
        }

        if (_pending is not null)
        {
            save.Saved(_pending);
            save.Reference(_pending, "Group", "activity.groups");
            save.Reference(_pending, "AwaitedGroup", "activity.groups");
            save.EngineNames("activity.deferrable", [.. _adapters.Select(a => a.Name)]);
            save.Reference(_pending, "Activity", "activity.deferrable");
        }

        foreach (var parameters in _parameters.Values)
        {
            save.Saved(parameters.Untyped);
        }

        save.Check(Stranded);
    }

    // A branch that waits for a time names the wakeup that ends the wait. That the request still exists cannot
    // be required: after an acknowledged fault it is gone, and the world is saved as it is, to be recovered.
    private IEnumerable<string> Stranded(SimContext context)
    {
        var findings = new List<string>();
        foreach (var group in _groups)
        {
            foreach (var actor in context.Read(group.Roots))
            {
                var root = context.Read(group.Roots).Get(actor);
                if (root.Status != ActivityStatus.Running)
                {
                    continue;
                }

                var activity = group.ActivityOf(in root);
                for (var i = 0; i < activity.BranchCount; i++)
                {
                    var branch = context.Read(group.Branches[i]).Get(actor);
                    if (branch.Phase is BranchPhase.Delay or BranchPhase.Deadline && branch.Wake.IsNone)
                    {
                        findings.Add($"{group.Name}: {actor} waits in '{activity.Nodes[branch.Node].Path}' without a wakeup.");
                    }
                }
            }
        }

        return findings;
    }
}
