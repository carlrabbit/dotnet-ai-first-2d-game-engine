using System.Collections.ObjectModel;

namespace Engine.Simulation;

/// <summary>
/// A context of one <see cref="TerrainContent"/>: a planar navigation space. It belongs to the content
/// that issued it and is refused by every other, including another load of the same manifest.
/// <c>default</c> names none.
/// </summary>
public readonly record struct TerrainContextId : ISaveTranslated
{
    internal TerrainContextId(long owner, int value)
    {
        Owner = owner;
        Value = value;
    }

    /// <summary>The position in the owner's <see cref="TerrainContent.Contexts"/>, plus one.</summary>
    public int Value { get; }

    internal long Owner { get; }

    public bool IsNone => Value == 0;
}

/// <summary>A shared visual definition: one produced package directory per view profile.</summary>
public sealed record TerrainDefinition(string Id, IReadOnlyDictionary<string, string> Packages);

/// <summary>One static visual instance. It implies no body, obstruction or support.</summary>
public readonly record struct TerrainPlacement(string Id, int Definition, WorldPosition Position, Yaw Yaw);

/// <summary>An end of an authored connection: a planar point of a context and a presentation height.</summary>
public readonly record struct TerrainEndpoint(TerrainContextId Context, WorldPosition Position);

/// <summary>An authored link between two contexts or points. A fact, not a traversal policy.</summary>
public readonly record struct TerrainConnection(string Id, TerrainEndpoint From, TerrainEndpoint To, bool Bidirectional);

/// <summary>
/// Resolved terrain composition, exchange v1 to v3: immutable definitions, static placements, planar
/// semantics. It is content, not simulation state; nothing here changes after <see cref="Load"/>, and
/// there is no terrain height, slope, support or path. Loading is all or nothing.
/// </summary>
public sealed partial class TerrainContent
{
    public const int SchemaVersion = 1;

    /// <summary>Version 1 plus the required <c>navigationDomains</c> array.</summary>
    public const int NavigationSchemaVersion = 2;

    private static long _lastIdentity;

    private readonly long _identity;
    private readonly TerrainPlacement[] _placements;
    private readonly string[] _contexts;
    private readonly string[] _materials;
    private readonly Dictionary<string, TerrainContextId> _contextIds;
    private readonly RectIndex[] _materialRects;
    private readonly RectIndex[] _restrictionRects;
    private readonly TerrainRect[][] _materialRegions;
    private readonly TerrainRect[][] _restrictionRegions;

    private TerrainContent(
        long identity,
        TerrainDefinition[] definitions,
        TerrainPlacement[] placements,
        string[] contexts,
        Dictionary<string, TerrainContextId> contextIds,
        string[] materials,
        RectIndex[] materialRects,
        RectIndex[] restrictionRects,
        TerrainConnection[] connections,
        int version,
        NavigationDomain[] domains,
        TerrainRect[][] materialRegions,
        TerrainRect[][] restrictionRegions)
    {
        Version = version;
        NavigationDomains = Array.AsReadOnly(domains);
        _materialRegions = materialRegions;
        _restrictionRegions = restrictionRegions;
        _identity = identity;
        _placements = placements;
        _contexts = contexts;
        _contextIds = contextIds;
        _materials = materials;
        _materialRects = materialRects;
        _restrictionRects = restrictionRects;
        Definitions = Array.AsReadOnly(definitions);
        Placements = Array.AsReadOnly(placements);
        Contexts = Array.AsReadOnly(contexts);
        Materials = Array.AsReadOnly(materials);
        Connections = Array.AsReadOnly(connections);
    }

    public ReadOnlyCollection<TerrainDefinition> Definitions { get; }

    public ReadOnlyCollection<TerrainPlacement> Placements { get; }

    /// <summary>Context names, in the order of <see cref="TerrainContextId.Value"/>.</summary>
    public ReadOnlyCollection<string> Contexts { get; }

    /// <summary>The opaque game-authored ground material ids in use.</summary>
    public ReadOnlyCollection<string> Materials { get; }

    public ReadOnlyCollection<TerrainConnection> Connections { get; }

    /// <summary>The schema version of the loaded manifest.</summary>
    public int Version { get; }

    /// <summary>SHA-256 of the manifest file, in hexadecimal. The tile packages it names are not part of it.</summary>
    public string ManifestSha256 { get; private set; } = string.Empty;

    /// <summary>Authored positive navigation extents; empty for version 1.</summary>
    public ReadOnlyCollection<NavigationDomain> NavigationDomains { get; }

    /// <summary>The authored material rectangles of a context; values index <see cref="Materials"/>.</summary>
    public ReadOnlySpan<TerrainRect> MaterialRegions(TerrainContextId context) => _materialRegions[Index(context)];

    public ReadOnlySpan<TerrainRect> RestrictionRegions(TerrainContextId context) => _restrictionRegions[Index(context)];

    /// <summary>The index in <see cref="Materials"/> at a point, or -1 where none is declared.</summary>
    public int MaterialAt(TerrainContextId context, int x, int z) => _materialRects[Index(context)].Find(x, z);

    public TerrainContextId Context(string name) => TryContext(name, out var id)
        ? id
        : throw Invalid($"unknown context '{name}'");

    public bool TryContext(string name, out TerrainContextId id) => _contextIds.TryGetValue(name, out id);

    public string ContextName(TerrainContextId context) => _contexts[Index(context)];

    /// <summary>The package directory of a definition for one view profile.</summary>
    public string PackageDirectory(int definition, string profile)
    {
        var found = Definitions[definition];
        return found.Packages.TryGetValue(profile, out var directory)
            ? directory
            : throw Invalid($"definition '{found.Id}' has no '{profile}' package");
    }

    /// <summary>
    /// The authored ground material at a point, in centimetres. Regions are half open. False where the
    /// context declares none, which says nothing about traversal.
    /// </summary>
    public bool TryGetMaterial(TerrainContextId context, int x, int z, out string material)
    {
        var value = _materialRects[Index(context)].Find(x, z);
        material = value < 0 ? string.Empty : _materials[value];
        return value >= 0;
    }

    /// <summary>Whether an authored binary restriction of this context covers the point.</summary>
    public bool IsRestricted(TerrainContextId context, int x, int z) => _restrictionRects[Index(context)].Find(x, z) >= 0;

    private int Index(TerrainContextId context) =>
        context.Owner == _identity && context.Value > 0 && context.Value <= _contexts.Length
            ? context.Value - 1
            : throw Invalid($"context {context.Value} does not belong to this content");

    private static SimulationException Invalid(string message) => new("terrain.invalid", message);
}
