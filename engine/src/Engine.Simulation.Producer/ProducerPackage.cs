using System.Buffers.Binary;
using System.Text.Json;
using StbImageSharp;

namespace Engine.Simulation.Producer;

/// <summary>
/// The game's choice for one role: the producer map that gives its geometry (null declares the role
/// explicitly empty) and, optionally, the elevation interval in metres instead of the sample's bounds.
/// </summary>
public readonly record struct RoleSelection(string Role, string? Map, MeterRange? Elevation = null);

/// <summary>Which produced sample becomes which authored state.</summary>
public sealed record SampleSelection(string State, uint Categories, IReadOnlyList<RoleSelection> Roles)
{
    public int TimeIndex { get; init; }

    public int OrientationIndex { get; init; }

    /// <summary>Must equal the selected orientation's produced rotation about +Y; zero for a neutral sample.</summary>
    public float BakedYawDegrees { get; init; }
}

/// <summary>
/// The physical part of a producer schema 3 package: evaluated sample bounds and metric ground maps, in the
/// produced scene-origin frame, decoded headlessly. A selected sample, asset or composition, is one rigid
/// definition; its baked root placement and orientation are already in that frame and are not applied again.
/// </summary>
public sealed class ProducerPackage
{
    public const int SchemaVersion = 3;

    /// <summary>The producer rounds quaternion components to 1e-9, which moves the squared norm by at most 2e-9.</summary>
    private const double NormTolerance = 1e-8;

    private readonly Dictionary<(int Time, int Orientation), Sample> _samples = [];
    private readonly Dictionary<string, Dictionary<(int Time, int Orientation), GroundMask>> _maps = new(StringComparer.Ordinal);
    private readonly Dictionary<int, (double X, double Y, double Z, double W)> _orientations = [];
    private readonly string _name;

    private ProducerPackage(string name) => _name = name;

    public IReadOnlyCollection<string> MapNames => _maps.Keys;

    public static ProducerPackage Load(string directory)
    {
        var root = Path.GetFullPath(directory);
        var package = new ProducerPackage(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)));
        var manifest = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifest))
        {
            throw package.Invalid($"no manifest.json in '{root}'");
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(manifest));
            package.Read(root, document.RootElement);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException or IOException)
        {
            throw package.Invalid(exception.Message);
        }

        return package;
    }

    /// <summary>One authored state from one sample, with the game's role assignment.</summary>
    public PhysicalState State(SampleSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (!float.IsFinite(selection.BakedYawDegrees))
        {
            throw Invalid("the declared baked yaw must be finite");
        }

        var key = (selection.TimeIndex, selection.OrientationIndex);
        if (!_samples.TryGetValue(key, out var sample))
        {
            throw Invalid($"no spatial sample for time {key.TimeIndex}, orientation {key.OrientationIndex}");
        }

        // The declared registration must be the sample's rotation, so it cannot be applied twice or forgotten.
        var (qx, qy, qz, qw) = _orientations[key.OrientationIndex];
        var (sin, cos) = Math.SinCos(selection.BakedYawDegrees * Math.PI / 360);
        var agreement = Math.Abs((qy * sin) + (qw * cos));
        if (Math.Abs(qx) > 1e-6 || Math.Abs(qz) > 1e-6 || agreement < 1 - 1e-9)
        {
            throw Invalid($"orientation {key.OrientationIndex} is not a rotation of {selection.BakedYawDegrees} degrees about +Y; declare its baked yaw");
        }

        var geometry = selection.Roles.Select(role =>
        {
            if (role.Map is null)
            {
                return RoleGeometry.Empty(role.Role);
            }

            if (!_maps.TryGetValue(role.Map, out var entries))
            {
                throw Invalid($"no ground map '{role.Map}' for role '{role.Role}'");
            }

            return entries.TryGetValue(key, out var mask)
                ? new RoleGeometry(role.Role, mask, role.Elevation ?? sample.Bounds.Y)
                : throw Invalid($"map '{role.Map}' has no entry for the selected sample");
        }).ToArray();
        return new PhysicalState(selection.State, selection.Categories, sample.Bounds, geometry) { BakedYawDegrees = selection.BakedYawDegrees };
    }

    private static MeterRange Range(double min, double max) =>
        double.IsFinite(min) && double.IsFinite(max) && min <= max ? new(min, max) : throw new FormatException("bounds must be finite with min <= max");

    private static double[] Numbers(JsonElement array, int count)
    {
        var values = array.EnumerateArray().Select(v => v.GetDouble()).ToArray();
        return values.Length == count && values.All(double.IsFinite) ? values : throw new FormatException($"expected {count} finite numbers");
    }

    private SimulationException Invalid(string message) => new("spatial.import", $"package '{_name}': {message}");

    private void Read(string root, JsonElement manifest)
    {
        if (manifest.GetProperty("schemaVersion").GetInt32() is var version && version != SchemaVersion)
        {
            throw Invalid($"schema {version}; only {SchemaVersion} is supported");
        }

        foreach (var orientation in manifest.GetProperty("orientations").EnumerateArray())
        {
            var q = Numbers(orientation.GetProperty("orientation"), 4);
            if (!(Math.Abs((q[0] * q[0]) + (q[1] * q[1]) + (q[2] * q[2]) + (q[3] * q[3]) - 1) <= NormTolerance))
            {
                throw Invalid("an orientation is not a unit quaternion");
            }

            if (!_orientations.TryAdd(orientation.GetProperty("index").GetInt32(), (q[0], q[1], q[2], q[3])))
            {
                throw Invalid("an orientation index is used twice");
            }
        }

        var spatial = manifest.GetProperty("spatial");
        if (spatial.GetProperty("units").GetString() != "meters")
        {
            throw Invalid("spatial units must be meters");
        }

        // Spatial times are a schedule of their own, unrelated to visual frames.
        var times = new HashSet<int>();
        foreach (var time in spatial.GetProperty("times").EnumerateArray())
        {
            if (!double.IsFinite(time.GetProperty("timeSeconds").GetDouble()) || !times.Add(time.GetProperty("index").GetInt32()))
            {
                throw Invalid("spatial times need distinct indices and finite seconds");
            }
        }

        var components = manifest.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("id").GetInt32()).ToHashSet();
        foreach (var sample in spatial.GetProperty("samples").EnumerateArray())
        {
            var key = Key(sample, times);
            foreach (var instance in sample.GetProperty("instances").EnumerateArray())
            {
                var transform = instance.GetProperty("root");
                Numbers(transform.GetProperty("position"), 3);
                Numbers(transform.GetProperty("orientation"), 4);
            }

            double[] low = [double.MaxValue, double.MaxValue, double.MaxValue];
            double[] high = [double.MinValue, double.MinValue, double.MinValue];
            foreach (var component in sample.GetProperty("components").EnumerateArray())
            {
                if (!components.Contains(component.GetProperty("componentId").GetInt32()))
                {
                    throw Invalid("a sample refers to an unknown component");
                }

                var bounds = component.GetProperty("bounds");
                if (bounds.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                var min = Numbers(bounds.GetProperty("min"), 3);
                var max = Numbers(bounds.GetProperty("max"), 3);
                for (var axis = 0; axis < 3; axis++)
                {
                    _ = Range(min[axis], max[axis]);
                    low[axis] = Math.Min(low[axis], min[axis]);
                    high[axis] = Math.Max(high[axis], max[axis]);
                }
            }

            if (low[0] > high[0])
            {
                throw Invalid($"sample time {key.Time}, orientation {key.Orientation} has no bounds");
            }

            var box = new LocalBox(Range(low[0], high[0]), Range(low[1], high[1]), Range(low[2], high[2]));
            if (!_samples.TryAdd(key, new Sample(box)))
            {
                throw Invalid("a spatial sample is listed twice");
            }
        }

        // spatial.maps holds only ground maps. The producer lists sprite-lattice maps under visual.maps,
        // which is not physical and is not read.
        foreach (var map in spatial.GetProperty("maps").EnumerateArray())
        {
            var name = map.GetProperty("name").GetString() ?? string.Empty;
            var cellSize = map.GetProperty("cellSizeMeters").GetDouble();
            var axes = map.GetProperty("axes");
            if (axes.GetProperty("column").GetString() != "+x" || axes.GetProperty("row").GetString() != "+z")
            {
                throw Invalid($"map '{name}': only columns toward +x and rows toward +z are supported");
            }

            if (map.GetProperty("componentIds").EnumerateArray().Any(id => !components.Contains(id.GetInt32())))
            {
                throw Invalid($"map '{name}' selects an unknown component");
            }

            var entries = new Dictionary<(int, int), GroundMask>();
            if (name.Length == 0 || !_maps.TryAdd(name, entries))
            {
                throw Invalid("ground map names must be distinct and non-empty");
            }

            foreach (var entry in map.GetProperty("entries").EnumerateArray())
            {
                var key = Key(entry, times);
                if (!entries.TryAdd(key, Mask(root, name, cellSize, entry)))
                {
                    throw Invalid($"map '{name}' lists a sample twice");
                }
            }
        }
    }

    private (int Time, int Orientation) Key(JsonElement element, HashSet<int> times)
    {
        var key = (element.GetProperty("timeIndex").GetInt32(), element.GetProperty("orientationIndex").GetInt32());
        return times.Contains(key.Item1) && _orientations.ContainsKey(key.Item2)
            ? key
            : throw Invalid($"reference to unknown time {key.Item1} or orientation {key.Item2}");
    }

    private GroundMask Mask(string root, string map, double cellSize, JsonElement entry)
    {
        var offset = entry.GetProperty("offset").EnumerateArray().Select(v => v.GetInt32()).ToArray();
        var width = entry.GetProperty("width").GetInt32();
        var height = entry.GetProperty("height").GetInt32();
        var cells = entry.GetProperty("cells").GetInt32();
        var path = entry.GetProperty("path");
        if (offset.Length != 2 || width < 0 || height < 0 || (width == 0) != (height == 0) || cells < 0 || (long)width * height > GroundMask.MaxCells)
        {
            throw Invalid($"map '{map}': offset, dimensions or cell count are out of range");
        }

        if (path.ValueKind == JsonValueKind.Null)
        {
            return cells == 0 && width == 0 && height == 0
                ? GroundMask.Create(cellSize, 0, 0, 0, 0, static (_, _) => false)
                : throw Invalid($"map '{map}': an entry without an image must be empty");
        }

        if (cells == 0)
        {
            throw Invalid($"map '{map}': an empty entry must not name an image");
        }

        var relative = path.GetString() ?? string.Empty;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Contains('\\') || relative.Split('/').Contains("..") ||
            !full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw Invalid($"map '{map}': unsafe path '{relative}'");
        }

        // The header is checked before decoding, so a wrong format is neither converted nor allocated for.
        var data = File.ReadAllBytes(full);
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(signature) || data[24] != 8 || data[25] != 6 ||
            BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)) != width || BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)) != height)
        {
            throw Invalid($"map '{map}': '{relative}' is not an 8-bit RGBA PNG of {width} x {height}");
        }

        byte[] pixels;
        try
        {
            pixels = ImageResult.FromMemory(data, ColorComponents.RedGreenBlueAlpha).Data;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Invalid($"map '{map}': '{relative}' cannot be decoded");
        }

        var set = 0;
        var mask = GroundMask.Create(cellSize, offset[0], offset[1], width, height, (x, z) =>
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan(((z * width) + x) * 4));
            if (value is not (0 or uint.MaxValue))
            {
                throw Invalid($"map '{map}': pixel ({x}, {z}) is neither opaque white nor zero");
            }

            set += value == 0 ? 0 : 1;
            return value != 0;
        });
        return set == cells ? mask : throw Invalid($"map '{map}': {set} cells are set, the manifest says {cells}");
    }

    private sealed record Sample(LocalBox Bounds);
}
