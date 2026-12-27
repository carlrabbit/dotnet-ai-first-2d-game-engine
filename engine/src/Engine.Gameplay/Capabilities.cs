using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Engine.Simulation;

namespace Engine.Gameplay;

// Development metadata only: nothing here is needed, or consulted, to execute gameplay. It is not what a
// game character knows about its world.

public sealed record ClaimDescription(string Store, string Mode, string Keys);

/// <summary>One real operation of a capability; name, types and access are read from the operation itself.</summary>
public sealed record OperationDescription(
    string Name,
    string Role,
    string Arguments,
    string Result,
    bool Exclusive,
    ImmutableArray<ClaimDescription> Access,
    string Summary,
    ImmutableArray<string> Outcomes);

public sealed record CapabilityDescription(
    string Id,
    string Summary,
    string Applicability,
    ImmutableArray<string> Requires,
    ImmutableArray<string> Configuration,
    ImmutableArray<string> Guarantees,
    ImmutableArray<string> Examples,
    ImmutableArray<string> Tests,
    ImmutableArray<OperationDescription> Operations);

/// <summary>The authored semantics of one capability, collected while it is registered.</summary>
public sealed class CapabilityBuilder
{
    private readonly List<(object Instance, OperationDescription Description)> _operations = [];
    private readonly List<string> _requires = [];
    private readonly List<string> _configuration = [];
    private readonly List<string> _guarantees = [];
    private readonly List<string> _examples = [];
    private readonly List<string> _tests = [];
    private string _applicability = string.Empty;

    internal CapabilityBuilder()
    {
    }

    internal IReadOnlyList<(object Instance, OperationDescription Description)> Operations => _operations;

    /// <summary>The executable query that answers whether it applies, declaring at most reads, and the same in words.</summary>
    public CapabilityBuilder Applies<TArgs>(Operation<TArgs, bool> query, string when)
    {
        _applicability = when;
        return Add("applicability", query, when, []);
    }

    /// <summary>Capabilities that must be registered too. Nothing is added automatically.</summary>
    public CapabilityBuilder Requires(params string[] capabilityIds) => Append(_requires, capabilityIds);

    public CapabilityBuilder Configured(params string[] by) => Append(_configuration, by);

    public CapabilityBuilder Guarantees(params string[] guarantees) => Append(_guarantees, guarantees);

    public CapabilityBuilder Example(params string[] examples) => Append(_examples, examples);

    public CapabilityBuilder TestedBy(params string[] tests) => Append(_tests, tests);

    public CapabilityBuilder Command<TArgs, TResult>(Operation<TArgs, TResult> operation, string summary, params string[] outcomes) =>
        Add("command", operation, summary, outcomes);

    /// <summary>Feasibility, an estimate or current state. Declares at most reads.</summary>
    public CapabilityBuilder Query<TArgs, TResult>(Operation<TArgs, TResult> operation, string summary, params string[] outcomes) =>
        Add("query", operation, summary, outcomes);

    internal CapabilityDescription Build(string id, string summary) => new(
        id,
        summary,
        _applicability,
        Sorted(_requires),
        Sorted(_configuration),
        Sorted(_guarantees),
        Sorted(_examples),
        Sorted(_tests),
        [.. _operations.Select(o => o.Description).OrderBy(o => o.Name, StringComparer.Ordinal).ThenBy(o => o.Role, StringComparer.Ordinal)]);

    private static ImmutableArray<string> Sorted(List<string> entries) => [.. entries.Order(StringComparer.Ordinal)];

    private CapabilityBuilder Append(List<string> to, string[] entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        to.AddRange(entries);
        return this;
    }

    private CapabilityBuilder Add<TArgs, TResult>(string role, Operation<TArgs, TResult> operation, string summary, string[] outcomes)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);
        // Judged by what is declared, which is also what a standalone execution is held to.
        if (role != "command" && (operation.Access.IsExclusive || operation.Access.Claims.Any(c => c.Mode != AccessMode.Read)))
        {
            throw new CapabilityException($"'{operation.Name}' is registered as {role} but does not declare read only access.");
        }

        _operations.Add((operation, new OperationDescription(
            operation.Name,
            role,
            Metadata.TypeName(typeof(TArgs)),
            Metadata.TypeName(typeof(TResult)),
            operation.Access.IsExclusive,
            Metadata.Claims(operation.Access),
            summary,
            Sorted([.. outcomes]))));
        return this;
    }
}

/// <summary>How capability and activity descriptions write types and access.</summary>
internal static class Metadata
{
    public static ImmutableArray<ClaimDescription> Claims(AccessSet access) =>
    [
        .. access.Claims
            .Select(c => new ClaimDescription(
                c.Store.Name,
                c.Mode.ToString(),
                c.Keys == KeyRange.All ? "all" : $"{c.Keys.Start}..{c.Keys.End}"))
            .Distinct()
            .OrderBy(c => c.Store, StringComparer.Ordinal)
            .ThenBy(c => c.Mode, StringComparer.Ordinal)
            .ThenBy(c => c.Keys, StringComparer.Ordinal),
    ];

    /// <summary>A readable name without assembly identity, so the output does not change between builds.</summary>
    public static string TypeName(Type type)
    {
        var name = type.Name;
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
        {
            name = name[..tick];
        }

        if (type.DeclaringType is { } outer && !type.IsGenericParameter)
        {
            name = $"{outer.Name}.{name}";
        }

        return type.IsGenericType ? $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>" : name;
    }
}

/// <summary>
/// The capabilities of one composed game, registered once from the real operations. Not a component registry:
/// which entities have a capability is answered by its applicability query over authoritative state.
/// </summary>
public sealed class CapabilityCatalog
{
    private readonly ImmutableSortedDictionary<string, CapabilityDescription> _capabilities;

    private CapabilityCatalog(ImmutableSortedDictionary<string, CapabilityDescription> capabilities) => _capabilities = capabilities;

    /// <summary>Ordered by id.</summary>
    public IEnumerable<CapabilityDescription> All => _capabilities.Values;

    public bool TryFind(string id, out CapabilityDescription capability) => _capabilities.TryGetValue(id, out capability!);

    public static CapabilityCatalog Create(Action<Registration> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        var registration = new Registration();
        register(registration);
        return registration.Complete();
    }

    /// <summary>Deterministic JSON of the whole catalog, or of one capability.</summary>
    public string ToJson(string? id = null)
    {
        object document = id is null
            ? new { capabilities = All.ToArray() }
            : TryFind(id, out var capability) ? capability : throw new KeyNotFoundException($"No capability '{id}'.");
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            JsonSerializer.Serialize(writer, document, document.GetType(), Options);
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public sealed class Registration
    {
        private readonly Dictionary<string, CapabilityDescription> _capabilities = new(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _operations = new(StringComparer.Ordinal);

        internal Registration()
        {
        }

        public Registration Capability(string id, string summary, Action<CapabilityBuilder> describe)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentException.ThrowIfNullOrWhiteSpace(summary);
            ArgumentNullException.ThrowIfNull(describe);
            var builder = new CapabilityBuilder();
            describe(builder);
            var capability = builder.Build(id, summary);
            if (string.IsNullOrWhiteSpace(capability.Applicability) || !capability.Operations.Any(o => o.Role == "applicability"))
            {
                throw new CapabilityException($"'{id}' has no applicability query.");
            }

            if (capability.Operations.All(o => o.Role == "applicability"))
            {
                throw new CapabilityException($"'{id}' has no operation beyond its applicability query.");
            }

            if (capability.Operations.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() != capability.Operations.Length)
            {
                throw new CapabilityException($"'{id}' lists an operation name twice.");
            }

            // One name, one operation: several capabilities may share it, two operations may not.
            foreach (var (instance, operation) in builder.Operations)
            {
                if (_operations.TryGetValue(operation.Name, out var known) && !ReferenceEquals(known, instance))
                {
                    throw new CapabilityException($"Two different operations are named '{operation.Name}'.");
                }

                _operations[operation.Name] = instance;
            }

            if (!_capabilities.TryAdd(id, capability))
            {
                throw new CapabilityException($"Capability '{id}' is registered twice.");
            }

            return this;
        }

        internal CapabilityCatalog Complete()
        {
            var missing = _capabilities.Values
                .SelectMany(c => c.Requires.Where(r => r == c.Id || !_capabilities.ContainsKey(r)).Select(r => $"'{c.Id}' requires '{r}'"))
                .Order(StringComparer.Ordinal)
                .ToArray();
            return missing.Length == 0
                ? new CapabilityCatalog(_capabilities.ToImmutableSortedDictionary(StringComparer.Ordinal))
                : throw new CapabilityException($"Unsatisfied capability references: {string.Join("; ", missing)}.");
        }
    }
}

/// <summary>A registration that would make discovery wrong or ambiguous.</summary>
public sealed class CapabilityException : Exception
{
    public CapabilityException()
    {
    }

    public CapabilityException(string message)
        : base(message)
    {
    }

    public CapabilityException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
