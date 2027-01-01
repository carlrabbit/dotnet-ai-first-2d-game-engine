using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Engine.Simulation;

// What a game says about its state so that it can be saved and loaded. Nothing here touches a file: the
// declaration is data that persistence reads. See docs/greenfield/persistence.md.

/// <summary>A composed game that persistence can save and load.</summary>
public interface IPersistentGame
{
    SimulationCoordinator Clock { get; }

    /// <summary>Declares every store and list of the composition. Called once for each attach and each load.</summary>
    void Declare(SaveDeclaration save);

    /// <summary>Refills plain C# lists from the stores after a load. The context can only read.</summary>
    void AfterLoad(SimContext context);
}

/// <summary>
/// Marks a value whose numbers mean something only in the process that wrote them. A stored type that contains
/// one without a translation counts as undeclared.
/// </summary>
public interface ISaveTranslated;

/// <summary>
/// The name a type is saved under where a store is named after it, so that the type can be renamed or moved.
/// Without it the C# name is used.
/// </summary>
[AttributeUsage(AttributeTargets.Struct | AttributeTargets.Class | AttributeTargets.Enum, Inherited = false)]
public sealed class SaveNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

internal static class SaveNames
{
    /// <summary>
    /// <see cref="Type.ToString"/> with every type that states a save name replaced, also inside generic
    /// arguments. It never contains an assembly version.
    /// </summary>
    public static string Of(Type type)
    {
        var stated = type.GetCustomAttributes(typeof(SaveNameAttribute), inherit: false);
        var name = stated.Length != 0 ? ((SaveNameAttribute)stated[0]).Name : null;
        if (!type.IsGenericType)
        {
            return name ?? type.ToString();
        }

        var definition = type.GetGenericTypeDefinition().ToString();
        var bracket = definition.IndexOf('[', StringComparison.Ordinal);
        name ??= bracket < 0 ? definition : definition[..bracket];
        return $"{name}[{string.Join(',', type.GetGenericArguments().Select(Of))}]";
    }
}

/// <summary>Translates saved numbers into the numbers of the loading build, by name.</summary>
public sealed class LoadNames
{
    private readonly Func<string, int, int> _map;

    internal LoadNames(Func<string, int, int> map) => _map = map;

    /// <summary>
    /// The number that has the name <paramref name="number"/> had when saved. A name that is missing now
    /// rejects the load; the number returned then is meaningless.
    /// </summary>
    public int Map(string list, int number) => _map(list, number);
}

internal sealed record StoreEntry(string SaveName, bool Scratch);

/// <param name="Names">Position <c>i</c> names the number <c>First + i</c>.</param>
/// <param name="None">The number that means nothing and stays as it is.</param>
/// <param name="Intern">For a list of texts: a missing text is added instead of rejecting.</param>
internal sealed record NameList(IReadOnlyList<string> Names, int First, int? None, Func<string, int>? Intern);

/// <summary>A number field, at an offset inside the type or store it is declared for.</summary>
internal sealed record NumberReference(string Field, int Offset, int Size, string List);

internal abstract class ValueTranslator
{
    internal abstract Type Type { get; }

    internal abstract int Size { get; }

    internal abstract void Apply(Span<byte> value, LoadNames names);
}

internal sealed class ValueTranslator<T>(Func<T, LoadNames, T> translate) : ValueTranslator
    where T : unmanaged
{
    internal override Type Type => typeof(T);

    internal override int Size => Unsafe.SizeOf<T>();

    internal override void Apply(Span<byte> value, LoadNames names)
    {
        var translated = translate(MemoryMarshal.Read<T>(value), names);
        MemoryMarshal.Write(value, in translated);
    }
}

internal abstract class ValueReset
{
    internal abstract void Apply(Span<byte> value);
}

internal sealed class ValueReset<T>(Func<T, T> reset) : ValueReset
    where T : unmanaged
{
    internal override void Apply(Span<byte> value)
    {
        var result = reset(MemoryMarshal.Read<T>(value));
        MemoryMarshal.Write(value, in result);
    }
}

/// <summary>
/// The compiled graph of one activity, which a save in the middle of it depends on, with the stores an actor's
/// run of it uses.
/// </summary>
/// <param name="Roots">The root records of the group; their activity number selects the graph.</param>
/// <param name="Number">The number of the activity in the root record.</param>
/// <param name="List">The list with one entry for each node.</param>
/// <param name="Branches">Every branch store of the group; a run of this activity uses the first <paramref name="BranchCount"/>.</param>
/// <param name="GroupSlots">Every slot store of the group.</param>
/// <param name="Slots">The slot stores this activity attaches.</param>
/// <param name="InProgress">Whether a status of the root record means that the run is not over.</param>
internal sealed record GraphEntry(
    Store Roots, int Number, string List, IReadOnlyList<Store> Branches, int BranchCount, IReadOnlyList<Store> GroupSlots,
    IReadOnlyList<Store> Slots, Func<int, bool> InProgress);

/// <summary>
/// The stores, lists, references and checks of one composition. Mistakes are collected, not thrown:
/// persistence reports all of them when it is attached.
/// </summary>
public sealed class SaveDeclaration
{
    /// <summary>First words of the list names of the engine.</summary>
    private static readonly string[] Reserved = ["definitions", "physical", "terrain", "navigation", "movement", "activity"];

    private PhysicalCatalog? _physical;

    internal SaveDeclaration()
    {
    }

    internal Dictionary<Store, StoreEntry> Stores { get; } = [];

    internal Dictionary<string, NameList> Lists { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, List<Func<int, string>>> FactsByList { get; } = new(StringComparer.Ordinal);

    /// <summary>Facts of definitions, by type: the list is the one the game named that type's catalog with.</summary>
    internal List<(Type Definition, Func<int, int, string> Fact)> DefinitionFacts { get; } = [];

    internal Dictionary<Type, (string List, int Catalog)> Catalogs { get; } = [];

    internal Dictionary<Type, List<NumberReference>> TypeReferences { get; } = [];

    internal Dictionary<Store, List<NumberReference>> StoreReferences { get; } = [];

    internal Dictionary<Type, ValueTranslator> Translators { get; } = [];

    internal Dictionary<Store, ValueReset> Resets { get; } = [];

    internal Dictionary<string, string> Maps { get; } = new(StringComparer.Ordinal);

    internal List<Func<SimContext, IEnumerable<string>>> Checks { get; } = [];

    internal List<GraphEntry> Graphs { get; } = [];

    internal List<string> Problems { get; } = [];

    /// <summary>Written with every consistent point and restored.</summary>
    /// <param name="saveName">The name in the file; the store's own name when absent.</param>
    public void Saved(Store store, string? saveName = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        Add(store, new(saveName ?? store.Name, Scratch: false));
        if (store is ComponentStore<SpatialBody> { Index: SpatialIndex spatial })
        {
            Physical(spatial.Catalog);
        }
    }

    /// <summary>Must be empty when a consistent point is closed; nothing of it is written.</summary>
    public void Scratch(Store store)
    {
        ArgumentNullException.ThrowIfNull(store);
        Add(store, new(store.Name, Scratch: true));
    }

    /// <summary>
    /// Names the numbers of a list: position <c>i</c> has the number <paramref name="first"/> + <c>i</c>. The
    /// list is read again whenever a pass closes, so it may grow.
    /// </summary>
    /// <param name="none">The number that means nothing and stays as it is.</param>
    public void Names(string list, IReadOnlyList<string> names, int first = 0, int? none = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(list);
        ArgumentNullException.ThrowIfNull(names);
        var word = list.Split('.')[0];
        if (Reserved.Contains(word, StringComparer.Ordinal))
        {
            Problems.Add($"List '{list}': names beginning with '{word}' belong to the engine.");
            return;
        }

        EngineNames(list, names, first, none);
    }

    /// <summary>A text per number of a list, such as a unit mass, that a save depends on unchanged.</summary>
    public void Facts(string list, Func<int, string> fact)
    {
        ArgumentException.ThrowIfNullOrEmpty(list);
        ArgumentNullException.ThrowIfNull(fact);
        if (!FactsByList.TryGetValue(list, out var facts))
        {
            FactsByList.Add(list, facts = []);
        }

        facts.Add(fact);
    }

    /// <summary>A number field of <typeparamref name="T"/> that names an entry of a list, wherever T is stored.</summary>
    public void Reference<T>(string field, string list)
        where T : unmanaged
    {
        ArgumentException.ThrowIfNullOrEmpty(field);
        ArgumentException.ThrowIfNullOrEmpty(list);
        var layout = ValueSchema<T>.Fields.FirstOrDefault(f => f.Name == field);
        if (layout is null)
        {
            Problems.Add($"Type '{typeof(T).Name}' has no field '{field}'.");
            return;
        }

        if (!IsNumber(layout.ValueType))
        {
            Problems.Add($"Field '{typeof(T).Name}.{field}' is not a number of at most 32 bits.");
            return;
        }

        Add(TypeReferences, typeof(T), new(field, layout.Offset, layout.Size, list), $"Field '{typeof(T).Name}.{field}'");
    }

    /// <summary>The same for one store only; it wins over a declaration for the type.</summary>
    public void Reference(Store store, string field, string list)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(field);
        ArgumentException.ThrowIfNullOrEmpty(list);
        var found = store.Leaves.FirstOrDefault(f => f.Name == field);
        if (found is null)
        {
            Problems.Add($"Store '{store.Name}' has no field '{field}'.");
            return;
        }

        if (!IsNumber(found.ValueType))
        {
            Problems.Add($"Field '{store.Name}.{field}' is not a number of at most 32 bits.");
            return;
        }

        Add(StoreReferences, store, new(field, found.Offset, found.Size, list), $"Field '{store.Name}.{field}'");
    }

    /// <summary>Translates a stored type on load, when a list of one field is not enough.</summary>
    public void Translate<T>(Func<T, LoadNames, T> translate)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(translate);
        if (!Translators.TryAdd(typeof(T), new ValueTranslator<T>(translate)))
        {
            Problems.Add($"The translation of '{typeof(T).Name}' is declared twice.");
        }
    }

    /// <summary>Changes every loaded value of a store, for state that is recomputed rather than kept.</summary>
    public void AfterLoad<T>(ComponentStore<T> store, Func<T, T> reset)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(reset);
        if (!Resets.TryAdd(store, new ValueReset<T>(reset)))
        {
            Problems.Add($"The reset of store '{store.Name}' is declared twice.");
        }
    }

    /// <summary>Static content that saved positions and numbers are valid on. A changed hash rejects the load.</summary>
    public void Map(string name, string sha256)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentException.ThrowIfNullOrEmpty(sha256);
        if (!Maps.TryAdd(name, sha256))
        {
            Problems.Add($"Map '{name}' is declared twice.");
        }
    }

    /// <summary>
    /// What one store alone cannot show, checked after a load with read access. Every returned text is a
    /// finding that rejects the load.
    /// </summary>
    public void Check(Func<SimContext, IEnumerable<string>> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        Checks.Add(findings);
    }

    /// <summary><see cref="Names"/> for the lists of the engine.</summary>
    internal void EngineNames(string list, IReadOnlyList<string> names, int first = 0, int? none = null, Func<string, int>? intern = null)
    {
        if (!Lists.TryAdd(list, new(names, first, none, intern)))
        {
            Problems.Add($"List '{list}' is declared twice.");
        }
    }

    /// <summary>For a translation that several subsystems of one engine library declare alike.</summary>
    internal void TranslateOnce<T>(Func<T, LoadNames, T> translate)
        where T : unmanaged => Translators.TryAdd(typeof(T), new ValueTranslator<T>(translate));

    private static bool IsNumber(Type type)
    {
        var code = Type.GetTypeCode(type);
        return code is TypeCode.Byte or TypeCode.SByte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32;
    }

    private void Add<TKey>(Dictionary<TKey, List<NumberReference>> into, TKey key, NumberReference reference, string what)
        where TKey : notnull
    {
        if (!into.TryGetValue(key, out var references))
        {
            into.Add(key, references = []);
        }

        if (references.Any(r => r.Field == reference.Field))
        {
            Problems.Add($"{what} is declared twice.");
            return;
        }

        references.Add(reference);
    }

    private void Add(Store store, StoreEntry entry)
    {
        if (!Stores.TryAdd(store, entry))
        {
            Problems.Add($"Store '{store.Name}' is declared twice.");
        }
    }

    // Bodies name their definition and state by number, and other components name roles of the same catalog.
    private void Physical(PhysicalCatalog catalog)
    {
        if (_physical is not null)
        {
            if (_physical != catalog)
            {
                Problems.Add("Bodies of two physical catalogs cannot be saved in one game.");
            }

            return;
        }

        _physical = catalog;
        var definitions = catalog.Definitions.Select(d => d.Name).ToArray();
        EngineNames("physical.definitions", definitions, first: 1, none: 0);
        EngineNames("physical.roles", catalog.Roles);
        foreach (var definition in catalog.Definitions)
        {
            EngineNames($"physical.states.{definition.Name}", [.. definition.States.Select(s => s.Name)]);
        }

        Translators.Add(typeof(SpatialBody), new ValueTranslator<SpatialBody>((body, names) =>
        {
            if (body.Definition.IsNone)
            {
                return body;
            }

            var number = names.Map("physical.definitions", body.Definition.Value);
            return (uint)(number - 1) < (uint)definitions.Length
                ? body with
                {
                    Definition = new(number),
                    State = names.Map($"physical.states.{definitions[number - 1]}", body.State),
                }
                : body;
        }));
    }
}
