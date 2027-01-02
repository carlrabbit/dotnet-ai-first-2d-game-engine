using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace Engine.Simulation;

public sealed partial class TerrainContent
{
    private const string RequiredContext = "ground";

    /// <summary>
    /// Reads and validates a UTF-8 manifest rooted at its directory. Package paths are checked for
    /// confinement; the packages themselves are loaded and validated by the host that draws them.
    /// Unknown properties are ignored, repeated ones are refused. Any failure throws
    /// <c>terrain.invalid</c> and yields nothing.
    /// </summary>
    public static TerrainContent Load(string manifestPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(manifestPath);
        var path = Path.GetFullPath(manifestPath);
        try
        {
            var manifest = File.ReadAllBytes(path);
            using var stream = new MemoryStream(manifest, writable: false);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var content = Read(document.RootElement, Path.GetDirectoryName(path)!);
            content.ManifestSha256 = Convert.ToHexString(SHA256.HashData(manifest));
            return content;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw Invalid($"'{path}': {exception.Message}");
        }
    }

    private static TerrainContent Read(JsonElement manifest, string root)
    {
        if (!manifest.GetProperty("schemaVersion").TryGetInt32(out var version) || version is < SchemaVersion or > PhysicalSchemaVersion)
        {
            throw Invalid($"only schemaVersion {SchemaVersion} to {PhysicalSchemaVersion} are supported");
        }

        var definitionArray = Items(manifest, "definitions");
        var placementArray = Items(manifest, "placements");
        var contextArray = Items(manifest, "contexts");
        var materialArray = Items(manifest, "materials");
        var restrictionArray = Items(manifest, "restrictions");
        var connectionArray = Items(manifest, "connections");

        var definitions = new TerrainDefinition[definitionArray.GetArrayLength()];
        var definitionIds = new Dictionary<string, int>(definitions.Length, StringComparer.Ordinal);
        foreach (var element in definitionArray.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = definitionIds.Count;
            if (!definitionIds.TryAdd(id, index))
            {
                throw Invalid($"definition '{id}' is declared twice");
            }

            var packages = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var package in element.GetProperty("packages").EnumerateObject())
            {
                if (package.Name.Length == 0)
                {
                    throw Invalid($"definition '{id}' has an unnamed profile");
                }

                packages.Add(package.Name, Confined(root, package.Value.GetString(), id));
            }

            definitions[index] = new TerrainDefinition(id, new ReadOnlyDictionary<string, string>(packages));
        }

        var identity = Interlocked.Increment(ref _lastIdentity);
        var contexts = new string[contextArray.GetArrayLength()];
        var contextIds = new Dictionary<string, TerrainContextId>(StringComparer.Ordinal);
        foreach (var element in contextArray.EnumerateArray())
        {
            var name = element.GetString();
            if (string.IsNullOrEmpty(name))
            {
                throw Invalid("a context needs a non-empty name");
            }

            contexts[contextIds.Count] = name;
            if (!contextIds.TryAdd(name, new TerrainContextId(identity, contextIds.Count + 1)))
            {
                throw Invalid($"context '{name}' is declared twice");
            }
        }

        if (!contextIds.ContainsKey(RequiredContext))
        {
            throw Invalid($"the context '{RequiredContext}' is required");
        }

        var placements = new TerrainPlacement[placementArray.GetArrayLength()];
        var placementIds = new HashSet<string>(placements.Length, StringComparer.Ordinal);
        foreach (var element in placementArray.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = placementIds.Count;
            if (!placementIds.Add(id))
            {
                throw Invalid($"placement '{id}' is declared twice");
            }

            var reference = Text(element, "definition");
            if (!definitionIds.TryGetValue(reference, out var definition))
            {
                throw Invalid($"placement '{id}' refers to unknown definition '{reference}'");
            }

            var yaw = element.GetProperty("yaw").GetDouble();
            if (!(yaw >= 0 && yaw < 360))
            {
                throw Invalid($"placement '{id}': yaw must be in [0, 360)");
            }

            placements[index] = new TerrainPlacement(
                id, definition, new WorldPosition(Integer(element, "x"), Integer(element, "y"), Integer(element, "z")), new Yaw((float)yaw));
        }

        TerrainContextId ContextOf(JsonElement element)
        {
            var name = Text(element, "context");
            return contextIds.TryGetValue(name, out var id) ? id : throw Invalid($"unknown context '{name}'");
        }

        RegionRect Rect(JsonElement element, int value)
        {
            var rect = new RegionRect(
                Integer(element, "minX"), Integer(element, "minZ"), Integer(element, "maxX"), Integer(element, "maxZ"), value);
            return rect.MinX < rect.MaxX && rect.MinZ < rect.MaxZ
                ? rect
                : throw Invalid("a region needs min < max on both axes");
        }

        var materialIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var materialRects = contexts.Select(_ => new List<RegionRect>()).ToArray();
        foreach (var element in materialArray.EnumerateArray())
        {
            var material = Text(element, "material");
            if (!materialIds.TryGetValue(material, out var value))
            {
                value = materialIds.Count;
                materialIds.Add(material, value);
            }

            materialRects[ContextOf(element).Value - 1].Add(Rect(element, value));
        }

        var restrictionRects = contexts.Select(_ => new List<RegionRect>()).ToArray();
        foreach (var element in restrictionArray.EnumerateArray())
        {
            restrictionRects[ContextOf(element).Value - 1].Add(Rect(element, 0));
        }

        var materialIndexes = new RectIndex[contexts.Length];
        for (var c = 0; c < contexts.Length; c++)
        {
            var index = materialIndexes[c] = new RectIndex([.. materialRects[c]]);
            foreach (var rect in materialRects[c])
            {
                if (index.OverlapsOtherValue(in rect))
                {
                    throw Invalid($"context '{contexts[c]}': regions of different materials overlap");
                }
            }
        }

        var connections = new TerrainConnection[connectionArray.GetArrayLength()];
        var connectionIds = new HashSet<string>(connections.Length, StringComparer.Ordinal);
        TerrainEndpoint Endpoint(JsonElement element) => new(
            ContextOf(element), new WorldPosition(Integer(element, "x"), Integer(element, "y"), Integer(element, "z")));
        foreach (var element in connectionArray.EnumerateArray())
        {
            var id = Text(element, "id");
            var index = connectionIds.Count;
            if (!connectionIds.Add(id))
            {
                throw Invalid($"connection '{id}' is declared twice");
            }

            connections[index] = new TerrainConnection(
                id, Endpoint(element.GetProperty("from")), Endpoint(element.GetProperty("to")), element.GetProperty("bidirectional").GetBoolean());
        }

        // Version 1 declares no positive domains, and nothing is inferred from its other facts.
        var domains = version >= NavigationSchemaVersion ? ReadDomains(manifest, ContextOf) : [];

        var (physicalDefinitions, physicalPlacements) = version >= PhysicalSchemaVersion ? ReadPhysical(manifest, root) : ([], []);

        var materials = new string[materialIds.Count];
        foreach (var (name, value) in materialIds)
        {
            materials[value] = name;
        }

        return new TerrainContent(
            identity,
            definitions,
            placements,
            contexts,
            contextIds,
            materials,
            materialIndexes,
            [.. restrictionRects.Select(r => new RectIndex([.. r]))],
            connections,
            version,
            domains,
            [.. materialRects.Select(r => r.Select(Public).ToArray())],
            [.. restrictionRects.Select(r => r.Select(Public).ToArray())])
        {
            PhysicalDefinitions = Array.AsReadOnly(physicalDefinitions),
            PhysicalPlacements = Array.AsReadOnly(physicalPlacements),
        };
    }

    private static TerrainRect Public(RegionRect r) => new(r.MinX, r.MinZ, r.MaxX, r.MaxZ, r.Value);

    private static JsonElement Items(JsonElement element, string property) =>
        element.GetProperty(property) is { ValueKind: JsonValueKind.Array } array
            ? array
            : throw Invalid($"'{property}' must be an array");

    private static string Text(JsonElement element, string property) =>
        element.GetProperty(property).GetString() is { Length: > 0 } value
            ? value
            : throw Invalid($"'{property}' must be a non-empty string");

    private static int Integer(JsonElement element, string property) =>
        element.GetProperty(property).TryGetInt32(out var value)
            ? value
            : throw Invalid($"'{property}' must be a 32-bit integer of centimetres");

    /// <summary>A manifest-relative forward-slash path that cannot leave the manifest directory.</summary>
    private static string Confined(string root, string? relative, string definition)
    {
        if (string.IsNullOrEmpty(relative) || Path.IsPathRooted(relative) || relative.Contains('\\')
            || relative.Contains(':') || relative.Contains('\0') || relative.Split('/').Any(p => p is "" or "." or ".."))
        {
            throw Invalid($"definition '{definition}': unsafe package path '{relative}'");
        }

        return Path.GetFullPath(Path.Combine(root, relative));
    }
}
