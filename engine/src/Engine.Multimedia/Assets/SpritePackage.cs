using System.Text.Json;

namespace Engine.Multimedia.Assets;

public sealed record PackageProfile(float PixelsPerUnit, float ElevationDegrees, float DepthMin, float DepthMax)
{
    public float Ambient { get; init; }

    public string LightingSpace { get; init; } = "world";

    public IReadOnlyList<PackageLight> Lights { get; init; } = [];

    /// <summary>d = min + q / 65535 * (max - min). Larger d is nearer the camera.</summary>
    public float DecodeDepth(int q) => DepthMin + (q / 65535f * (DepthMax - DepthMin));
}

public sealed record PackageLayer(string Id, int Priority);

public sealed record PackageDirection(string Name, float AzimuthDegrees);

/// <summary>A cropped registered color/depth pair. <see cref="Color"/> is null for an empty entry.</summary>
public sealed record SpriteImage(int OffsetX, int OffsetY, RgbaImage? Color, RgbaImage? Depth)
{
    public bool IsEmpty => Color is null;

    /// <summary>Package-local material ids (RGB24, zero untinted); null without recolorable material.</summary>
    public RgbaImage? Recolor { get; init; }

    public int RecolorSample(int x, int y)
    {
        if (Recolor is null)
        {
            return 0;
        }

        var (r, g, b, _) = Recolor[x, y];
        return (r << 16) | (g << 8) | b;
    }

    public int DepthSample(int x, int y)
    {
        var depth = Depth ?? throw new InvalidOperationException("empty sprite");
        var (r, g, _, _) = depth[x, y];
        return (r * 256) + g;
    }
}

/// <summary>
/// A validated, fully decoded schema-3 sprite package of the pinned producer, including its frame
/// schedule, compatibility, interaction and recolor metadata.
/// </summary>
public sealed class SpritePackage
{
    public const int SchemaVersion = 3;
    private const string ManifestFile = "manifest.json";
    private readonly SpriteImage[] _sprites;
    private readonly PackageLayer[] _layers;
    private readonly PackageDirection[] _directions;
    private readonly int _orientationCount;

    private SpritePackage(
        string name,
        PackageProfile profile,
        IReadOnlyList<PackageDirection> directions,
        IReadOnlyList<PackageLayer> layers,
        Metadata metadata,
        SpriteImage[] sprites,
        long sourceBytes)
    {
        Name = name;
        Profile = profile;
        _directions = [.. directions];
        _layers = [.. layers];
        _orientationCount = metadata.Orientations.Count;
        Directions = Array.AsReadOnly(_directions);
        Layers = Array.AsReadOnly(_layers);
        Sprites = Array.AsReadOnly(sprites);
        IsComposition = metadata.IsComposition;
        Timeline = metadata.Timeline;
        Orientations = metadata.Orientations;
        Instances = metadata.Instances;
        Materials = metadata.Materials;
        _sprites = sprites;
        SourceBytes = sourceBytes;
    }

    public string Name { get; }

    public PackageProfile Profile { get; }

    public IReadOnlyList<PackageDirection> Directions { get; }

    public IReadOnlyList<PackageLayer> Layers { get; }

    public int FrameCount => Timeline.FrameCount;

    public int OrientationCount => _orientationCount;

    /// <summary>
    /// True for a produced composition: its instances are already placed and its frame times are
    /// package-wide, so they are never sampled or placed per participant.
    /// </summary>
    public bool IsComposition { get; }

    public SpriteTimeline Timeline { get; }

    public IReadOnlyList<PackageOrientation> Orientations { get; }

    public IReadOnlyList<PackageInstance> Instances { get; }

    /// <summary>Recolorable material identities; local id is index + 1.</summary>
    public IReadOnlyList<string> Materials { get; }

    /// <summary>Manifest plus referenced image bytes on disk.</summary>
    public long SourceBytes { get; }

    public long DecodedBytes => _sprites.Sum(s => (long)(s.Color?.Pixels.Length ?? 0) + (s.Depth?.Pixels.Length ?? 0) + (s.Recolor?.Pixels.Length ?? 0));

    /// <summary>Entries in frame, orientation, direction, layer order.</summary>
    public IReadOnlyList<SpriteImage> Sprites { get; }

    /// <summary>The same entries without the read-only wrapper, for per-quad preparation.</summary>
    internal SpriteImage[] Images => _sprites;

    internal PackageLayer[] LayerArray => _layers;

    internal PackageDirection[] DirectionArray => _directions;

    public int IndexOf(int frame, int orientation, int direction, int layer)
    {
        Require(frame, FrameCount, "frame");
        Require(orientation, OrientationCount, "orientation");
        Require(direction, _directions.Length, "direction");
        Require(layer, _layers.Length, "layer");
        return (((((frame * _orientationCount) + orientation) * _directions.Length) + direction) * _layers.Length) + layer;
    }

    public SpriteImage Sprite(int frame, int orientation, int direction, int layer) =>
        _sprites[IndexOf(frame, orientation, direction, layer)];

    public int LayerIndex(string id)
    {
        for (var i = 0; i < _layers.Length; i++)
        {
            if (_layers[i].Id == id)
            {
                return i;
            }
        }

        throw new MultimediaException("asset.layer.unknown", $"package '{Name}' has no layer '{id}'");
    }

    public static SpritePackage Load(string directory)
    {
        var root = Path.GetFullPath(directory);
        var manifestPath = Path.Combine(root, ManifestFile);
        if (!File.Exists(manifestPath))
        {
            throw new MultimediaException("asset.manifest.missing", $"no {ManifestFile} in '{root}'");
        }

        var manifestBytes = File.ReadAllBytes(manifestPath);
        try
        {
            using var document = JsonDocument.Parse(manifestBytes);
            return Read(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)), root, document.RootElement, manifestBytes.Length);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new MultimediaException("asset.manifest.invalid", $"'{manifestPath}': {exception.Message}", exception);
        }
    }

    private static SpritePackage Read(string name, string root, JsonElement manifest, long sourceBytes)
    {
        var version = manifest.GetProperty("schemaVersion").GetInt32();
        if (version != SchemaVersion)
        {
            throw new MultimediaException("asset.schema.unsupported", $"schema {version}; only {SchemaVersion} is supported");
        }

        var profileElement = manifest.GetProperty("profile");
        var projection = profileElement.GetProperty("projection").GetString();
        if (projection != "orthographic")
        {
            throw new MultimediaException("asset.profile.projection", $"unsupported projection '{projection}'");
        }

        var channels = profileElement.GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToHashSet();
        if (!channels.Contains("color") || !channels.Contains("depth"))
        {
            throw new MultimediaException("asset.profile.channels", "both color and depth channels are required");
        }

        var profile = new PackageProfile(
            profileElement.GetProperty("pixelsPerUnit").GetSingle(),
            profileElement.GetProperty("elevationDegrees").GetSingle(),
            profileElement.GetProperty("depthMin").GetSingle(),
            profileElement.GetProperty("depthMax").GetSingle())
        {
            Ambient = profileElement.GetProperty("ambient").GetSingle(),
            LightingSpace = Text(profileElement, "lightingSpace", "asset.profile.values"),
            Lights = Array.AsReadOnly(profileElement.GetProperty("lights").EnumerateArray().Select(l => new PackageLight(
                Vector(l, "direction", "asset.profile.values"), l.GetProperty("intensity").GetSingle())).ToArray()),
        };
        if (!float.IsFinite(profile.PixelsPerUnit) || profile.PixelsPerUnit <= 0
            || !float.IsFinite(profile.ElevationDegrees) || MathF.Abs(profile.ElevationDegrees) > 90
            || !float.IsFinite(profile.DepthMin) || !float.IsFinite(profile.DepthMax) || profile.DepthMax <= profile.DepthMin
            || !float.IsFinite(profile.Ambient) || profile.Ambient < 0
            || profile.Lights.Any(l => !float.IsFinite(l.Intensity) || l.Intensity < 0))
        {
            throw new MultimediaException("asset.profile.values", "profile scale, elevation, depth range or lighting is invalid");
        }

        var directions = Indexed(manifest.GetProperty("directions"), "direction", e => new PackageDirection(
            e.GetProperty("name").GetString() ?? string.Empty, e.GetProperty("azimuthDegrees").GetSingle()));
        if (directions.Any(d => !float.IsFinite(d.AzimuthDegrees)))
        {
            throw new MultimediaException("asset.profile.values", "direction azimuth must be finite");
        }

        var orientations = Indexed(manifest.GetProperty("orientations"), "orientation", e => new PackageOrientation(
            e.GetProperty("name").GetString() ?? string.Empty, Vector(e, "rotationDegrees", "asset.profile.values")));
        var orientationCount = orientations.Count;
        var instances = ReadInstances(manifest.GetProperty("instances"));
        var target = manifest.GetProperty("target");
        var kind = Text(target, "kind", "asset.manifest.invalid");
        if (kind is not ("asset" or "composition"))
        {
            throw new MultimediaException("asset.manifest.invalid", $"unknown target kind '{kind}'");
        }

        var timeline = ReadTimeline(manifest, instances);
        var frameCount = timeline.FrameCount;
        var materials = ReadMaterials(manifest.GetProperty("recolor"));
        var instanceIds = instances.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var layers = manifest.GetProperty("layers").EnumerateArray()
            .Select(e => instanceIds.Contains(Text(e, "instanceId", "asset.layer.invalid"))
                ? new PackageLayer(e.GetProperty("id").GetString() ?? string.Empty, e.GetProperty("priority").GetInt32())
                : throw new MultimediaException("asset.reference.instance", "a layer references an unknown instance"))
            .ToList();
        if (layers.Count == 0 || layers.Any(l => l.Id.Length == 0) || layers.Select(l => l.Id).Distinct(StringComparer.Ordinal).Count() != layers.Count)
        {
            throw new MultimediaException("asset.layer.invalid", "layers need unique non-empty ids");
        }

        var layerIndex = layers.Select((l, i) => (l.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        var total = checked((long)frameCount * orientationCount * directions.Count * layers.Count);
        var entries = manifest.GetProperty("sprites");
        if (entries.GetArrayLength() != total)
        {
            throw new MultimediaException("asset.tuple.closure", $"expected {total} sprite entries, found {entries.GetArrayLength()}");
        }

        var sprites = new SpriteImage?[total];
        foreach (var entry in entries.EnumerateArray())
        {
            var layerId = entry.GetProperty("layerId").GetString() ?? string.Empty;
            if (!layerIndex.TryGetValue(layerId, out var layer))
            {
                throw new MultimediaException("asset.reference.layer", $"sprite references unknown layer '{layerId}'");
            }

            var frame = Index(entry, "frameIndex", frameCount);
            var orientation = Index(entry, "orientationIndex", orientationCount);
            var direction = Index(entry, "directionIndex", directions.Count);
            var at = (((((frame * orientationCount) + orientation) * directions.Count) + direction) * layers.Count) + layer;
            if (sprites[at] is not null)
            {
                throw new MultimediaException("asset.tuple.duplicate", $"duplicate entry for frame {frame}, orientation {orientation}, direction {direction}, layer '{layerId}'");
            }

            sprites[at] = ReadSprite(root, entry, materials.Count, ref sourceBytes);
        }

        var metadata = new Metadata(
            kind == "composition", timeline, orientations.AsReadOnly(), instances.AsReadOnly(), materials.AsReadOnly());
        return new SpritePackage(name, profile, directions, layers, metadata, sprites!, sourceBytes);
    }

    private static List<PackageInstance> ReadInstances(JsonElement array)
    {
        const string Code = "asset.instance.invalid";
        var result = new List<PackageInstance>();
        foreach (var element in array.EnumerateArray())
        {
            var id = Text(element, "id", Code);
            var sets = element.GetProperty("compatibilitySets").EnumerateArray().Select(s => s.GetString() ?? string.Empty).ToList();
            if (sets.Any(string.IsNullOrWhiteSpace) || sets.Distinct(StringComparer.Ordinal).Count() != sets.Count)
            {
                throw new MultimediaException(Code, $"instance '{id}' needs unique non-blank compatibility set ids");
            }

            PackageClip? clip = null;
            if (element.GetProperty("clip") is { ValueKind: not JsonValueKind.Null } clipElement)
            {
                clip = new PackageClip(Text(clipElement, "animationId", Code), Seconds(clipElement, "startSeconds", Code));
            }

            var sync = element.GetProperty("sync").EnumerateArray().Select(s => new PackageSync(
                Text(s, "setId", Code),
                Text(s, "role", Code),
                Seconds(s, "startSeconds", Code),
                Seconds(s, "durationSeconds", Code),
                s.GetProperty("loop").GetBoolean(),
                Vector(s, "position", Code),
                Vector(s, "rotationDegrees", Code))).ToList();
            result.Add(new PackageInstance(id, sets.AsReadOnly(), clip, sync.AsReadOnly()));
        }

        return result.Count > 0 && result.Select(i => i.Id).Distinct(StringComparer.Ordinal).Count() == result.Count
            ? result
            : throw new MultimediaException(Code, "a package needs instances with unique ids");
    }

    private static SpriteTimeline ReadTimeline(JsonElement manifest, List<PackageInstance> instances)
    {
        var times = new List<double>();
        var durations = new List<double?>();
        foreach (var (frame, index) in manifest.GetProperty("frames").EnumerateArray().Select((f, i) => (f, i)))
        {
            if (frame.GetProperty("index").GetInt32() != index)
            {
                throw new MultimediaException("asset.reference.index", "frame indexes must be 0, 1, 2, ...");
            }

            times.Add(frame.GetProperty("timeSeconds").GetDouble());
            durations.Add(Optional(frame.GetProperty("durationSeconds")));
        }

        var events = manifest.GetProperty("events").EnumerateArray().Select(e =>
        {
            var instance = Text(e, "instanceId", "asset.timeline");
            if (instances.All(i => i.Id != instance))
            {
                throw new MultimediaException("asset.reference.instance", $"an event references unknown instance '{instance}'");
            }

            return new TimelineEvent(e.GetProperty("timeSeconds").GetDouble(), Text(e, "name", "asset.timeline"), e.GetProperty("payload").GetString());
        }).ToList();
        return SpriteTimeline.Create(
            times, durations, events, Optional(manifest.GetProperty("durationSeconds")), manifest.GetProperty("loop").GetBoolean());

        static double? Optional(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : value.GetDouble();
    }

    private static List<string> ReadMaterials(JsonElement recolor)
    {
        if (recolor.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        const string Code = "asset.recolor.dictionary";
        if (Text(recolor, "encoding", Code) != "rgb24" || recolor.GetProperty("background").GetInt32() != 0)
        {
            throw new MultimediaException(Code, "only rgb24 material ids with background zero are supported");
        }

        var result = new List<string>();
        foreach (var element in recolor.GetProperty("materials").EnumerateArray())
        {
            if (element.GetProperty("id").GetInt32() != result.Count + 1)
            {
                throw new MultimediaException(Code, "material ids must be 1, 2, 3, ...");
            }

            result.Add(Text(element, "materialId", Code));
        }

        return result.Count is > 0 and <= 0xFFFF && result.Distinct(StringComparer.Ordinal).Count() == result.Count
            ? result
            : throw new MultimediaException(Code, "a dictionary needs 1..65535 distinct material identities");
    }

    private static string Text(JsonElement element, string property, string code) =>
        element.GetProperty(property).GetString() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new MultimediaException(code, $"{property} must be a non-blank string");

    private static double Seconds(JsonElement element, string property, string code)
    {
        var value = element.GetProperty(property).GetDouble();
        return double.IsFinite(value) && value >= 0
            ? value
            : throw new MultimediaException(code, $"{property} must be finite and not negative");
    }

    private static System.Numerics.Vector3 Vector(JsonElement element, string property, string code)
    {
        var array = element.GetProperty(property);
        var value = array.GetArrayLength() == 3
            ? new System.Numerics.Vector3(array[0].GetSingle(), array[1].GetSingle(), array[2].GetSingle())
            : throw new MultimediaException(code, $"{property} needs three numbers");
        return float.IsFinite(value.LengthSquared())
            ? value
            : throw new MultimediaException(code, $"{property} must be finite");
    }

    private static SpriteImage ReadSprite(string root, JsonElement entry, int materialCount, ref long sourceBytes)
    {
        var colorPath = entry.GetProperty("colorPath").GetString();
        var depthPath = entry.GetProperty("depthPath").GetString();
        var width = entry.GetProperty("width").GetInt32();
        var height = entry.GetProperty("height").GetInt32();
        var offset = entry.GetProperty("offset");
        if (offset.GetArrayLength() != 2)
        {
            throw new MultimediaException("asset.sprite.offset", "offset needs two integers");
        }

        var x = offset[0].GetInt32();
        var y = offset[1].GetInt32();
        if (colorPath is null || depthPath is null)
        {
            if (colorPath is not null || depthPath is not null || width != 0 || height != 0
                || entry.GetProperty("recolorPath").ValueKind != JsonValueKind.Null)
            {
                throw new MultimediaException("asset.sprite.empty", "an empty entry needs null paths and zero dimensions");
            }

            return new SpriteImage(x, y, null, null);
        }

        var color = ReadImage(root, colorPath, width, height, ref sourceBytes);
        var depth = ReadImage(root, depthPath, width, height, ref sourceBytes);
        for (var i = 0; i < color.Pixels.Length; i += 4)
        {
            var colorAlpha = color.Pixels[i + 3];
            var depthAlpha = depth.Pixels[i + 3];
            if (colorAlpha is not (0 or 255))
            {
                throw new MultimediaException("asset.coverage.partial", $"'{colorPath}' has non-binary alpha {colorAlpha}");
            }

            if (colorAlpha != depthAlpha)
            {
                throw new MultimediaException("asset.coverage.mismatch", $"'{colorPath}' and '{depthPath}' cover different pixels");
            }

            if (colorAlpha == 0 && (depth.Pixels[i] | depth.Pixels[i + 1]) != 0)
            {
                throw new MultimediaException("asset.depth.uncovered", $"'{depthPath}' stores depth in an uncovered pixel");
            }

            if (depth.Pixels[i + 2] != 0)
            {
                throw new MultimediaException("asset.depth.channel", $"'{depthPath}' is not packed depth (blue is not zero)");
            }
        }

        var recolorPath = entry.GetProperty("recolorPath").GetString();
        if (recolorPath is null)
        {
            return new SpriteImage(x, y, color, depth);
        }

        if (materialCount == 0)
        {
            throw new MultimediaException("asset.recolor.dictionary", $"'{recolorPath}' has no material dictionary");
        }

        var recolor = ReadImage(root, recolorPath, width, height, ref sourceBytes);
        for (var i = 0; i < recolor.Pixels.Length; i += 4)
        {
            var id = (recolor.Pixels[i] << 16) | (recolor.Pixels[i + 1] << 8) | recolor.Pixels[i + 2];
            if (recolor.Pixels[i + 3] != color.Pixels[i + 3])
            {
                throw new MultimediaException("asset.recolor.coverage", $"'{recolorPath}' does not share the color coverage");
            }

            if (color.Pixels[i + 3] == 0 && id != 0)
            {
                throw new MultimediaException("asset.recolor.uncovered", $"'{recolorPath}' stores a material in an uncovered pixel");
            }

            if (id > materialCount)
            {
                throw new MultimediaException("asset.recolor.id", $"'{recolorPath}' uses material id {id}, the dictionary has {materialCount}");
            }
        }

        return new SpriteImage(x, y, color, depth) { Recolor = recolor };
    }

    internal static RgbaImage ReadImage(string root, string relative, int width, int height, ref long sourceBytes)
    {
        // Manifest-relative forward-slash paths only; nothing may leave the package directory.
        if (Path.IsPathRooted(relative) || relative.Contains('\\', StringComparison.Ordinal)
            || relative.Contains(':', StringComparison.Ordinal) || relative.Split('/').Any(p => p is "" or "." or ".."))
        {
            throw new MultimediaException("asset.path.unconfined", $"'{relative}' is not a package-relative path");
        }

        var path = Path.Combine(root, relative);
        if (!File.Exists(path))
        {
            throw new MultimediaException("asset.reference.missing", $"missing image '{relative}'");
        }

        var bytes = File.ReadAllBytes(path);
        sourceBytes += bytes.Length;
        var image = PngCodec.Decode(bytes);
        if (image.Width != width || image.Height != height || width <= 0 || height <= 0)
        {
            throw new MultimediaException("asset.sprite.dimensions", $"'{relative}' is {image.Width}x{image.Height}, manifest says {width}x{height}");
        }

        return image;
    }

    private sealed record Metadata(
        bool IsComposition,
        SpriteTimeline Timeline,
        IReadOnlyList<PackageOrientation> Orientations,
        IReadOnlyList<PackageInstance> Instances,
        IReadOnlyList<string> Materials);

    private static int Index(JsonElement entry, string property, int count)
    {
        var value = entry.GetProperty(property).GetInt32();
        return value >= 0 && value < count
            ? value
            : throw new MultimediaException("asset.reference.index", $"{property} {value} is out of range 0..{count - 1}");
    }

    private static List<T> Indexed<T>(JsonElement array, string what, Func<JsonElement, T> select)
    {
        var result = new List<T>();
        foreach (var element in array.EnumerateArray())
        {
            if (element.GetProperty("index").GetInt32() != result.Count)
            {
                throw new MultimediaException("asset.reference.index", $"{what} indexes must be 0, 1, 2, ...");
            }

            result.Add(select(element));
        }

        return result.Count > 0
            ? result
            : throw new MultimediaException("asset.reference.index", $"the package has no {what}");
    }

    private static void Require(int value, int count, string what)
    {
        if (value < 0 || value >= count)
        {
            throw new MultimediaException("asset.selection.range", $"{what} {value} is out of range 0..{count - 1}");
        }
    }
}
