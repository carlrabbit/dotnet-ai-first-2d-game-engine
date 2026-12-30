using System.Collections.Frozen;

namespace Engine.Gameplay;

/// <summary>
/// An immutable lookup from an authored key to the definitions of one catalog that carry it. Built once; a
/// lookup is a span over one contiguous array and allocates nothing. A definition is listed once per key, in
/// authored order, and a key nothing carries has an empty span.
/// </summary>
public sealed class DefinitionIndex<TDefinition, TKey>
    where TDefinition : class, IDefinition
    where TKey : notnull
{
    private readonly FrozenDictionary<TKey, (int Start, int Count)> _ranges;
    private readonly DefinitionId<TDefinition>[] _ids;

    public DefinitionIndex(DefinitionCatalog<TDefinition> catalog, Func<TDefinition, TKey> key)
        : this(catalog, Single(key))
    {
    }

    /// <summary>Several keys per definition; a repeated key of one definition counts once.</summary>
    public DefinitionIndex(DefinitionCatalog<TDefinition> catalog, Func<TDefinition, IEnumerable<TKey>> keys)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(keys);
        Catalog = catalog;
        var members = new Dictionary<TKey, List<DefinitionId<TDefinition>>>();
        var order = new List<TKey>();
        foreach (var id in catalog.Ids)
        {
            foreach (var key in keys(catalog[id]))
            {
                if (!members.TryGetValue(key, out var list))
                {
                    members.Add(key, list = []);
                    order.Add(key);
                }

                if (list.Count == 0 || list[^1] != id)
                {
                    list.Add(id);
                }
            }
        }

        var ids = new List<DefinitionId<TDefinition>>();
        var ranges = new Dictionary<TKey, (int, int)>();
        foreach (var key in order)
        {
            ranges.Add(key, (ids.Count, members[key].Count));
            ids.AddRange(members[key]);
        }

        _ids = [.. ids];
        _ranges = ranges.ToFrozenDictionary();
    }

    public DefinitionCatalog<TDefinition> Catalog { get; }

    public int KeyCount => _ranges.Count;

    public ReadOnlySpan<DefinitionId<TDefinition>> this[TKey key] =>
        _ranges.TryGetValue(key, out var range) ? _ids.AsSpan(range.Start, range.Count) : [];

    private static Func<TDefinition, IEnumerable<TKey>> Single(Func<TDefinition, TKey> key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return definition => [key(definition)];
    }
}
