using System.Text.Json;

namespace Engine.Multimedia.Assets;

public sealed record PackageProfile(float PixelsPerUnit, float ElevationDegrees, float DepthMin, float DepthMax)
{
    /// <summary>d = min + q / 65535 * (max - min). Larger d is nearer the camera.</summary>
    public float DecodeDepth(int q) => DepthMin + (q / 65535f * (DepthMax - DepthMin));
}

public sealed record PackageLayer(string Id, int Priority);

public sealed record PackageDirection(string Name, float AzimuthDegrees);

/// <summary>A cropped registered color/depth pair. <see cref="Color"/> is null for an empty entry.</summary>
public sealed record SpriteImage(int OffsetX, int OffsetY, RgbaImage? Color, RgbaImage? Depth)
{
    public bool IsEmpty => Color is null;

    public int DepthSample(int x, int y)
    {
        var depth = Depth ?? throw new InvalidOperationException("empty sprite");
        var (r, g, _, _) = depth[x, y];
        return (r * 256) + g;
    }
}

/// <summary>A validated, fully decoded schema-3 sprite package of the pinned producer.</summary>
public sealed class SpritePackage
{
    public const int SchemaVersion = 3;
    private const string ManifestFile = "manifest.json";
    private readonly SpriteImage[] _sprites;

    private SpritePackage(
        string name,
        PackageProfile profile,
        IReadOnlyList<PackageDirection> directions,
        IReadOnlyList<PackageLayer> layers,
        int frameCount,
        int orientationCount,
        SpriteImage[] sprites,
        long sourceBytes)
    {
        Name = name;
        Profile = profile;
        Directions = directions;
        Layers = layers;
        FrameCount = frameCount;
        OrientationCount = orientationCount;
        _sprites = sprites;
        SourceBytes = sourceBytes;
    }

    public string Name { get; }

    public PackageProfile Profile { get; }

    public IReadOnlyList<PackageDirection> Directions { get; }

    public IReadOnlyList<PackageLayer> Layers { get; }

    public int FrameCount { get; }

    public int OrientationCount { get; }

    /// <summary>Manifest plus referenced image bytes on disk.</summary>
    public long SourceBytes { get; }

    public long DecodedBytes => _sprites.Sum(s => (long)(s.Color?.Pixels.Length ?? 0) + (s.Depth?.Pixels.Length ?? 0));

    /// <summary>Entries in frame, orientation, direction, layer order.</summary>
    public IReadOnlyList<SpriteImage> Sprites => _sprites;

    public int IndexOf(int frame, int orientation, int direction, int layer)
    {
        Require(frame, FrameCount, "frame");
        Require(orientation, OrientationCount, "orientation");
        Require(direction, Directions.Count, "direction");
        Require(layer, Layers.Count, "layer");
        return (((((frame * OrientationCount) + orientation) * Directions.Count) + direction) * Layers.Count) + layer;
    }

    public SpriteImage Sprite(int frame, int orientation, int direction, int layer) =>
        _sprites[IndexOf(frame, orientation, direction, layer)];

    public int LayerIndex(string id)
    {
        for (var i = 0; i < Layers.Count; i++)
        {
            if (Layers[i].Id == id)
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
            profileElement.GetProperty("depthMax").GetSingle());
        if (!float.IsFinite(profile.PixelsPerUnit) || profile.PixelsPerUnit <= 0
            || !float.IsFinite(profile.ElevationDegrees) || MathF.Abs(profile.ElevationDegrees) > 90
            || !float.IsFinite(profile.DepthMin) || !float.IsFinite(profile.DepthMax) || profile.DepthMax <= profile.DepthMin)
        {
            throw new MultimediaException("asset.profile.values", "profile scale, elevation or depth range is invalid");
        }

        var directions = Indexed(manifest.GetProperty("directions"), "direction", e => new PackageDirection(
            e.GetProperty("name").GetString() ?? string.Empty, e.GetProperty("azimuthDegrees").GetSingle()));
        if (directions.Any(d => !float.IsFinite(d.AzimuthDegrees)))
        {
            throw new MultimediaException("asset.profile.values", "direction azimuth must be finite");
        }

        var orientationCount = Indexed(manifest.GetProperty("orientations"), "orientation", _ => 0).Count;
        var frameCount = Indexed(manifest.GetProperty("frames"), "frame", _ => 0).Count;
        var layers = manifest.GetProperty("layers").EnumerateArray()
            .Select(e => new PackageLayer(e.GetProperty("id").GetString() ?? string.Empty, e.GetProperty("priority").GetInt32()))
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

            sprites[at] = ReadSprite(root, entry, ref sourceBytes);
        }

        return new SpritePackage(name, profile, directions, layers, frameCount, orientationCount, sprites!, sourceBytes);
    }

    private static SpriteImage ReadSprite(string root, JsonElement entry, ref long sourceBytes)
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
            if (colorPath is not null || depthPath is not null || width != 0 || height != 0)
            {
                throw new MultimediaException("asset.sprite.empty", "an empty entry needs two null paths and zero dimensions");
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

        return new SpriteImage(x, y, color, depth);
    }

    private static RgbaImage ReadImage(string root, string relative, int width, int height, ref long sourceBytes)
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
