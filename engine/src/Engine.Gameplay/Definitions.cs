using System.Collections.Frozen;
using System.Collections.Immutable;
using Engine.Simulation;

namespace Engine.Gameplay;

/// <summary>
/// Immutable data shared by many individuals. Implement as a sealed type without setters; keep collections
/// as immutable copies. Individual configuration and state belong in components, not here.
/// </summary>
public interface IDefinition
{
    /// <summary>The authored name, stable across runs. Unique within its catalog.</summary>
    string Name { get; }
}

/// <summary>
/// Runtime identity of a definition: the catalog that issued it and a slot in it. It is unmanaged, so a
/// component can hold it. <c>default</c> names nothing. It is not a persistence identity: store names.
/// </summary>
public readonly record struct DefinitionId<TDefinition> : ISaveTranslated
    where TDefinition : class, IDefinition
{
    internal DefinitionId(int catalog, int slot)
    {
        Catalog = catalog;
        Slot = slot;
    }

    internal int Catalog { get; }

    /// <summary>One based; zero is no definition.</summary>
    internal int Slot { get; }

    public bool IsNone => Slot == 0;

    public override string ToString() => IsNone ? "definition:none" : $"definition:{Catalog}/{Slot}";
}

/// <summary>
/// A frozen set of definitions of one type. Recommended: one per definition type per authored world
/// configuration. An id of another catalog is rejected, also a catalog of the same type and content.
/// </summary>
public sealed class DefinitionCatalog<TDefinition>
    where TDefinition : class, IDefinition
{
    private static int _catalogs;

    private readonly TDefinition[] _definitions;
    private readonly FrozenDictionary<string, int> _slots;
    private readonly int _catalog;

    /// <summary>
    /// Copies the definitions and validates all of them before any id exists. <paramref name="validate"/> is
    /// the domain's own check: it returns what is wrong or missing. Every finding is reported at once.
    /// </summary>
    public DefinitionCatalog(IEnumerable<TDefinition> definitions, Func<TDefinition, IEnumerable<string>>? validate = null)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        _definitions = [.. definitions];
        var slots = new Dictionary<string, int>(StringComparer.Ordinal);
        var findings = new List<string>();
        for (var i = 0; i < _definitions.Length; i++)
        {
            var definition = _definitions[i] ?? throw new ArgumentException("A definition is null.", nameof(definitions));
            if (string.IsNullOrWhiteSpace(definition.Name))
            {
                findings.Add($"definition {i} has no name");
                continue;
            }

            if (!slots.TryAdd(definition.Name, i + 1))
            {
                findings.Add($"'{definition.Name}' is defined twice");
            }

            if (validate is not null)
            {
                findings.AddRange(validate(definition).Select(finding => $"'{definition.Name}': {finding}"));
            }
        }

        if (findings.Count != 0)
        {
            throw new DefinitionException(typeof(TDefinition), [.. findings]);
        }

        _slots = slots.ToFrozenDictionary(StringComparer.Ordinal);
        _catalog = Interlocked.Increment(ref _catalogs);
        if (_catalog <= 0)
        {
            // A wrapped counter could give two catalogs one identity.
            throw new InvalidOperationException("Catalog identities are exhausted.");
        }
    }

    public int Count => _definitions.Length;

    /// <summary>The process wide number its ids carry.</summary>
    internal int Number => _catalog;

    /// <summary>The ids in authored order.</summary>
    public IEnumerable<DefinitionId<TDefinition>> Ids => Enumerable.Range(1, Count).Select(slot => new DefinitionId<TDefinition>(_catalog, slot));

    /// <summary>The same identities in the same order, enumerated without allocating.</summary>
    public IdentitySequence Identities => new(_catalog, Count);

    public readonly struct IdentitySequence
    {
        private readonly int _catalog;
        private readonly int _count;

        internal IdentitySequence(int catalog, int count) => (_catalog, _count) = (catalog, count);

        public Enumerator GetEnumerator() => new(_catalog, _count);

        public struct Enumerator
        {
            private readonly int _catalog;
            private readonly int _count;
            private int _slot;

            internal Enumerator(int catalog, int count) => (_catalog, _count, _slot) = (catalog, count, 0);

            public readonly DefinitionId<TDefinition> Current => new(_catalog, _slot);

            public bool MoveNext() => _slot < _count && ++_slot > 0;
        }
    }

    /// <summary>The id of an authored name, for authoring and setup.</summary>
    public DefinitionId<TDefinition> IdOf(string name) =>
        _slots.TryGetValue(name, out var slot)
            ? new(_catalog, slot)
            : throw new KeyNotFoundException($"No {typeof(TDefinition).Name} is named '{name}'.");

    public bool Contains(DefinitionId<TDefinition> id) => id.Catalog == _catalog && (uint)(id.Slot - 1) < (uint)_definitions.Length;

    public bool TryGet(DefinitionId<TDefinition> id, out TDefinition definition)
    {
        if (Contains(id))
        {
            definition = _definitions[id.Slot - 1];
            return true;
        }

        definition = null!;
        return false;
    }

    /// <summary>Array lookup. Throws for <c>default</c> and for an id of another catalog.</summary>
    public TDefinition this[DefinitionId<TDefinition> id] =>
        Contains(id)
            ? _definitions[id.Slot - 1]
            : throw new ArgumentException($"{id} is not a {typeof(TDefinition).Name} of this catalog.", nameof(id));
}

/// <summary>A definition set that cannot be used; nothing was created from it.</summary>
public sealed class DefinitionException : Exception
{
    public DefinitionException(Type definitionType, ImmutableArray<string> findings)
        : base($"Invalid {definitionType?.Name} definitions: {string.Join("; ", findings)}.")
    {
        Findings = findings;
    }

    public DefinitionException()
        : this("Invalid definitions.")
    {
    }

    public DefinitionException(string message)
        : base(message)
    {
        Findings = [];
    }

    public DefinitionException(string message, Exception innerException)
        : base(message, innerException)
    {
        Findings = [];
    }

    public ImmutableArray<string> Findings { get; }
}
