using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Simulation;

namespace Engine.Gameplay.Activities;

// Development metadata read from the compiled node tables and the operations they invoke. Execution never
// consults it, and it infers nothing about what arbitrary C# functions do.

/// <summary>A real operation a node invokes.</summary>
internal sealed record OperationReference(string Role, string Name, Type Arguments, Type Result, AccessSet Access)
{
    public static OperationReference Of<TArgs, TResult>(string role, Operation<TArgs, TResult> operation) =>
        new(role, operation.Name, typeof(TArgs), typeof(TResult), operation.Access);
}

public sealed record NodeOperationDescription(
    string Role,
    string Name,
    string Arguments,
    string Result,
    bool Exclusive,
    ImmutableArray<ClaimDescription> Access);

/// <param name="Id">The structural path of the authored step; stable for an unchanged definition.</param>
public sealed record NodeDescription(
    string Id,
    string Kind,
    string? Next,
    string? OnFalse,
    ImmutableArray<string> Branches,
    string? Cue,
    string? Reason,
    long? FallbackMicroseconds,
    ImmutableArray<NodeOperationDescription> Operations);

public sealed record ActivityDescription(
    string Name,
    string Group,
    string State,
    string Entry,
    int BranchSlots,
    ImmutableArray<string> Stores,
    ImmutableArray<NodeDescription> Nodes);

public sealed record GroupDescription(string Name, string Queue, ImmutableArray<ClaimDescription> Access);

public sealed class ActivityCatalog
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private ActivityCatalog(ImmutableArray<GroupDescription> groups, ImmutableArray<ActivityDescription> activities)
    {
        Groups = groups;
        Activities = activities;
    }

    public ImmutableArray<GroupDescription> Groups { get; }

    /// <summary>Ordered by name.</summary>
    public ImmutableArray<ActivityDescription> Activities { get; }

    /// <summary>Deterministic JSON with <c>\n</c> line ends and no runtime identities.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            JsonSerializer.Serialize(writer, new { groups = Groups, activities = Activities }, Options);
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    internal static ActivityCatalog From(ActivityRuntime runtime) => new(
        [
            .. runtime.Groups.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g => new GroupDescription(
                g.Name,
                g.Queue.Name,
                Metadata.Claims(g.Advance.Access))),
        ],
        [
            .. runtime.Groups
                .SelectMany(g => g.Compiled.Select(a => Describe(g, a)))
                .OrderBy(a => a.Name, StringComparer.Ordinal),
        ]);

    private static ActivityDescription Describe(ActivityGroup group, CompiledActivity activity)
    {
        var nodes = activity.Nodes;
        string? Id(Node node, int index) => node.Kind == "complete" ? null : nodes[index].Path;
        return new ActivityDescription(
            activity.Name,
            group.Name,
            Metadata.TypeName(activity.StateType),
            nodes[activity.Entry].Path,
            activity.BranchCount,
            [.. activity.Slots.Select(s => s.Untyped.Name).Order(StringComparer.Ordinal)],
            [
                // Emitted back to front, so this is roughly the order of execution.
                .. nodes.Reverse().Select(node => new NodeDescription(
                    node.Path,
                    node.Kind,
                    node.Kind is "fork" ? null : Id(node, node.Next),
                    node is ITestNode test ? nodes[test.OnFalse].Path : null,
                    node is IForkNode fork ? [.. fork.Entries.Select(e => nodes[e].Path)] : [],
                    node.Cue,
                    node is IRequireNode require ? require.Reason : null,
                    node is IWaitNode wait ? wait.Fallback?.Microseconds : null,
                    [
                        .. node.Operations.Select(o => new NodeOperationDescription(
                            o.Role,
                            o.Name,
                            Metadata.TypeName(o.Arguments),
                            Metadata.TypeName(o.Result),
                            o.Access.IsExclusive,
                            Metadata.Claims(o.Access))),
                    ])),
            ]);
    }
}
