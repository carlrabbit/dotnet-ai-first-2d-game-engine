using System.Collections.ObjectModel;
using System.Text.Json;

namespace Engine.Simulation;

/// <summary>One role of a physical definition: a produced ground map over a local interval, or explicitly empty.</summary>
/// <param name="Role">A game-authored role name.</param>
/// <param name="Map">The producer's ground map name; null declares the role empty.</param>
/// <param name="Elevation">Local metres; meaningful only with a map.</param>
public sealed record TerrainPhysicalRole(string Role, string? Map, MeterRange Elevation);

/// <summary>Which produced sample gives the geometry of a shared physical definition. Declared, not yet resolved.</summary>
public sealed record TerrainPhysicalDefinition(
    string Id,
    string PackageDirectory,
    int TimeIndex,
    int OrientationIndex,
    float BakedYaw,
    ReadOnlyCollection<TerrainPhysicalRole> Roles);

/// <summary>One static contribution. It needs no visual placement and implies no walkability.</summary>
public readonly record struct TerrainPhysicalPlacement(string Id, int Definition, WorldPosition Position, Yaw Yaw);

public sealed partial class TerrainContent
{
    /// <summary>Version 2 plus the required <c>physicalDefinitions</c> and <c>physicalPlacements</c> arrays.</summary>
    public const int PhysicalSchemaVersion = 3;

    /// <summary>
    /// Declared physical definitions; empty before version 3. Loading the manifest checks the declarations
    /// only: whether packages, samples and maps exist is established by the headless physical loader.
    /// </summary>
    public ReadOnlyCollection<TerrainPhysicalDefinition> PhysicalDefinitions { get; private init; } = ReadOnlyCollection<TerrainPhysicalDefinition>.Empty;

    public ReadOnlyCollection<TerrainPhysicalPlacement> PhysicalPlacements { get; private init; } = ReadOnlyCollection<TerrainPhysicalPlacement>.Empty;

    private static (TerrainPhysicalDefinition[] Definitions, TerrainPhysicalPlacement[] Placements) ReadPhysical(JsonElement manifest, string root)
    {
        var definitionArray = Items(manifest, "physicalDefinitions");
        var placementArray = Items(manifest, "physicalPlacements");
        var definitions = new TerrainPhysicalDefinition[definitionArray.GetArrayLength()];
        var definitionIds = new Dictionary<string, int>(definitions.Length, StringComparer.Ordinal);
        foreach (var element in definitionArray.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = definitionIds.Count;
            if (!definitionIds.TryAdd(id, index))
            {
                throw Invalid($"physical definition '{id}' is declared twice");
            }

            var time = Integer(element, "timeIndex");
            var orientation = Integer(element, "orientationIndex");
            var baked = element.GetProperty("bakedYaw").GetDouble();
            if (time < 0 || orientation < 0 || !(baked >= 0 && baked < 360))
            {
                throw Invalid($"physical definition '{id}': indices must be nonnegative and bakedYaw in [0, 360)");
            }

            var roles = new List<TerrainPhysicalRole>();
            foreach (var role in element.GetProperty("roles").EnumerateObject())
            {
                if (role.Name.Length == 0)
                {
                    throw Invalid($"physical definition '{id}' has an unnamed role");
                }

                if (role.Value.ValueKind == JsonValueKind.Null)
                {
                    roles.Add(new TerrainPhysicalRole(role.Name, null, default));
                    continue;
                }

                var min = role.Value.GetProperty("minY").GetDouble();
                var max = role.Value.GetProperty("maxY").GetDouble();
                if (!(double.IsFinite(min) && double.IsFinite(max) && min < max))
                {
                    throw Invalid($"physical definition '{id}', role '{role.Name}': the interval must be finite with minY < maxY");
                }

                roles.Add(new TerrainPhysicalRole(role.Name, Text(role.Value, "map"), new MeterRange(min, max)));
            }

            definitions[index] = new TerrainPhysicalDefinition(
                id, Confined(root, element.GetProperty("package").GetString(), id), time, orientation, (float)baked, roles.AsReadOnly());
        }

        var placements = new TerrainPhysicalPlacement[placementArray.GetArrayLength()];
        var placementIds = new HashSet<string>(placements.Length, StringComparer.Ordinal);
        foreach (var element in placementArray.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = placementIds.Count;
            if (!placementIds.Add(id))
            {
                throw Invalid($"physical placement '{id}' is declared twice");
            }

            var reference = Text(element, "definition");
            if (!definitionIds.TryGetValue(reference, out var definition))
            {
                throw Invalid($"physical placement '{id}' refers to unknown physical definition '{reference}'");
            }

            var yaw = element.GetProperty("yaw").GetDouble();
            if (!(yaw >= 0 && yaw < 360))
            {
                throw Invalid($"physical placement '{id}': yaw must be in [0, 360)");
            }

            placements[index] = new TerrainPhysicalPlacement(
                id, definition, new WorldPosition(Integer(element, "x"), Integer(element, "y"), Integer(element, "z")), new Yaw((float)yaw));
        }

        return (definitions, placements);
    }
}
