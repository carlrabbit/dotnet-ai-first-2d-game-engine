using System.Text.Json;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Effects;

/// <summary>One produced camera view of a baked effect.</summary>
public sealed record BakedEffectView(string Name, float AzimuthDegrees);

/// <summary>
/// The physical context a bake was evaluated in: provenance and registration information only.
/// Nothing evaluates it. A game that composes the effect with that subject matches its pose, time,
/// orientation and placement itself.
/// </summary>
public sealed record BakedEffectContext(
    string Kind,
    string Id,
    string? AnimationId,
    string? PoseId,
    double? DurationSeconds,
    bool? Bounded);

/// <summary>
/// The producer's offline <c>baked_particle_effect</c> package, schema 1, loaded into an
/// <see cref="EffectVisual"/>. Frames are straight-alpha sRGB crops registered to the projected
/// effect origin; there is no particle data and no evaluator.
/// <para>
/// Playback time zero is the producer's <c>fromSeconds</c>, and frame boundaries are the running
/// sum of the produced frame durations. A looping bake keeps its frames. A one-shot holds its last
/// frame for its duration: the visual's timeline gets one closing entry at
/// <see cref="PlaySeconds"/> with the same image, so <c>Visual.FrameCount</c> is
/// <see cref="SourceFrameCount"/> + 1 and the effect has played when its age reaches
/// <c>Visual.Timeline.DurationSeconds</c>.
/// </para>
/// </summary>
public sealed class BakedEffectPackage
{
    public const string Kind = "baked_particle_effect";

    public const int SchemaVersion = 1;

    private const string ManifestFile = "manifest.json";

    /// <summary>Allowance for the producer's rounded frame delays against its sample times.</summary>
    private const double TimeTolerance = 1e-3;

    private BakedEffectPackage(string name, Header header, EffectVisual visual, long sourceBytes)
    {
        Name = name;
        Target = header.Target;
        DefinitionId = header.DefinitionId;
        Seed = header.Seed;
        OccurrenceId = header.OccurrenceId;
        Context = header.Context;
        Views = header.Views;
        Orientations = header.Orientations;
        FromSeconds = header.Times.From;
        ToSeconds = header.Times.To;
        FramesPerSecond = header.Times.Fps;
        PlaySeconds = header.Times.Play;
        SourceFrameCount = header.Times.Durations.Length;
        Visual = visual;
        SourceBytes = sourceBytes;
    }

    public string Name { get; }

    /// <summary>Producer variant id of the baked effect.</summary>
    public string Target { get; }

    public string DefinitionId { get; }

    public long Seed { get; }

    public string OccurrenceId { get; }

    public BakedEffectContext? Context { get; }

    /// <summary>Indexed like the visual's views (<c>EffectInstance.Direction</c>).</summary>
    public IReadOnlyList<BakedEffectView> Views { get; }

    /// <summary>Indexed like <c>EffectInstance.Orientation</c>.</summary>
    public IReadOnlyList<PackageOrientation> Orientations { get; }

    /// <summary>Producer scene time shown at playback time zero.</summary>
    public double FromSeconds { get; }

    public double ToSeconds { get; }

    public double FramesPerSecond { get; }

    public double PlaySeconds { get; }

    public int SourceFrameCount { get; }

    public EffectVisual Visual { get; }

    /// <summary>Manifest plus referenced image bytes on disk.</summary>
    public long SourceBytes { get; }

    public static BakedEffectPackage Load(string directory)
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

    private static BakedEffectPackage Read(string name, string root, JsonElement manifest, long sourceBytes)
    {
        var version = manifest.GetProperty("schemaVersion").GetInt32();
        if (version != SchemaVersion)
        {
            throw new MultimediaException("asset.schema.unsupported", $"baked effect schema {version}; only {SchemaVersion} is supported");
        }

        var kind = Text(manifest, "kind");
        if (kind != Kind)
        {
            throw new MultimediaException("asset.kind.unsupported", $"'{kind}' is not a {Kind} package");
        }

        ReadConventions(manifest.GetProperty("conventions"));

        var profile = manifest.GetProperty("profile");
        var projection = Text(profile, "projection");
        if (projection != "orthographic")
        {
            throw new MultimediaException("asset.profile.projection", $"unsupported projection '{projection}'");
        }

        var pixelsPerUnit = profile.GetProperty("pixelsPerUnit").GetSingle();
        var elevation = profile.GetProperty("elevation").GetSingle();
        var views = profile.GetProperty("views").EnumerateArray()
            .Select(v => new BakedEffectView(Text(v, "name"), v.GetProperty("azimuth").GetSingle()))
            .ToList();
        var orientations = profile.GetProperty("orientations").EnumerateArray()
            .Select(o => new PackageOrientation(Text(o, "name"), Vector(o.GetProperty("rotation"))))
            .ToList();
        if (!float.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0 || !float.IsFinite(elevation) || MathF.Abs(elevation) > 90
            || views.Count == 0 || views.Any(v => !float.IsFinite(v.AzimuthDegrees))
            || views.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != views.Count
            || orientations.Count == 0
            || orientations.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count() != orientations.Count)
        {
            throw new MultimediaException("asset.profile.values", "profile scale, elevation, views or orientations are invalid");
        }

        var times = ReadTimes(manifest);
        var images = ReadSequences(root, manifest.GetProperty("sequences"), views.Count, orientations.Count, times, ref sourceBytes);
        var visual = EffectVisual.Create(
            name,
            pixelsPerUnit,
            elevation,
            [.. views.Select(v => v.AzimuthDegrees)],
            Timeline(times),
            images,
            orientations.Count);

        var header = new Header(
            Text(manifest, "target"),
            Text(manifest, "definitionId"),
            manifest.GetProperty("seed").GetInt64(),
            Text(manifest, "occurrenceId"),
            ReadContext(manifest.GetProperty("context")),
            views.AsReadOnly(),
            orientations.AsReadOnly(),
            times);
        return new BakedEffectPackage(name, header, visual, sourceBytes);
    }

    /// <summary>Every convention that changes how the pixels, offsets or times are read.</summary>
    private static void ReadConventions(JsonElement conventions)
    {
        (string Name, string Value)[] required =
        [
            ("projection", "orthographic"), ("distance", "m"), ("time", "s"), ("angles", "degrees"),
            ("color", "sRGB"), ("blend", "linear-source-over"), ("alpha", "straight"),
        ];
        foreach (var (name, value) in required)
        {
            var actual = Text(conventions, name);
            if (actual != value)
            {
                throw new MultimediaException("asset.convention.unsupported", $"convention {name} is '{actual}', expected '{value}'");
            }
        }

        // These three are descriptions; schema 1 fixes what they mean.
        _ = Text(conventions, "offset");
        _ = Text(conventions, "content");
        _ = Text(conventions, "playback");
    }

    private static Times ReadTimes(JsonElement manifest)
    {
        static MultimediaException Bad(string why) => new("asset.timeline", why);
        var animation = manifest.GetProperty("animation");
        var from = animation.GetProperty("fromSeconds").GetDouble();
        var to = animation.GetProperty("toSeconds").GetDouble();
        var fps = animation.GetProperty("fps").GetDouble();
        var play = animation.GetProperty("playSeconds").GetDouble();
        var playback = Text(animation, "playback");
        if (playback is not ("once" or "loop"))
        {
            throw Bad($"unknown playback '{playback}'");
        }

        var loop = playback == "loop";
        if (!double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to < from || (loop && to == from)
            || !double.IsFinite(fps) || fps <= 0 || !double.IsFinite(play) || play <= 0)
        {
            throw Bad("the animation interval, rate or play length is invalid");
        }

        var frames = manifest.GetProperty("frames");
        var durations = new double[frames.GetArrayLength()];
        if (durations.Length == 0)
        {
            throw Bad("a baked effect needs at least one frame");
        }

        var sum = 0.0;
        var previous = double.NegativeInfinity;
        var at = 0;
        foreach (var frame in frames.EnumerateArray())
        {
            if (frame.GetProperty("index").GetInt32() != at)
            {
                throw new MultimediaException("asset.reference.index", "frame indexes must be 0, 1, 2, ...");
            }

            var time = frame.GetProperty("timeSeconds").GetDouble();
            var duration = frame.GetProperty("durationSeconds").GetDouble();
            if (!double.IsFinite(time) || !double.IsFinite(duration) || duration <= 0)
            {
                throw Bad($"frame {at} needs a finite time and a positive duration");
            }

            // A frame starts, after the rounded delays before it, at its own sample time.
            if (time <= previous || time < from || time > to || (at == 0 && time != from) || Math.Abs(sum - (time - from)) > TimeTolerance)
            {
                throw Bad($"frame {at} at {time} s does not follow its predecessors from {from} s");
            }

            previous = time;
            durations[at++] = duration;
            sum += duration;
        }

        if (Math.Abs(sum - play) > 1e-9 * durations.Length)
        {
            throw Bad($"playSeconds {play} is not the sum of the frame durations {sum}");
        }

        // A loop omits the endpoint and its last frame runs up to it; a one-shot samples it last.
        if (loop ? previous >= to || Math.Abs(sum - (to - from)) > TimeTolerance : previous != to)
        {
            throw Bad(loop ? "a loop must end at toSeconds without sampling it" : "a one-shot must sample toSeconds last");
        }

        return new Times(from, to, fps, play, loop, durations);
    }

    private static SpriteTimeline Timeline(Times times)
    {
        var count = times.Durations.Length;
        var starts = new List<double>(count + 1);
        var holds = new List<double?>(count + 1);
        var sum = 0.0;
        foreach (var duration in times.Durations)
        {
            starts.Add(sum);
            holds.Add(duration);
            sum += duration;
        }

        if (!times.Loop)
        {
            // The timeline ends a one-shot on a terminal entry; the produced last frame keeps its hold.
            starts.Add(sum);
            holds.Add(0);
        }

        return SpriteTimeline.Create(starts, holds, [], sum, times.Loop);
    }

    /// <summary>The images in the visual's order: view, orientation, timeline frame.</summary>
    private static EffectImage[] ReadSequences(
        string root,
        JsonElement sequences,
        int views,
        int orientations,
        Times times,
        ref long sourceBytes)
    {
        var frames = times.Durations.Length;
        var entries = times.Loop ? frames : frames + 1;
        var expected = (long)views * orientations;
        if (sequences.GetArrayLength() != expected)
        {
            throw new MultimediaException("asset.tuple.closure", $"expected {expected} sequences, found {sequences.GetArrayLength()}");
        }

        var images = new EffectImage[checked((int)expected * entries)];
        var seen = new bool[(int)expected];
        foreach (var sequence in sequences.EnumerateArray())
        {
            var orientation = Index(sequence, "orientationIndex", orientations);
            var view = Index(sequence, "directionIndex", views);
            var slot = (view * orientations) + orientation;
            if (seen[slot])
            {
                throw new MultimediaException("asset.tuple.duplicate", $"two sequences for orientation {orientation}, view {view}");
            }

            seen[slot] = true;
            var width = sequence.GetProperty("width").GetInt32();
            var height = sequence.GetProperty("height").GetInt32();
            if (width is <= 0 or > EffectVisual.MaxExtent || height is <= 0 or > EffectVisual.MaxExtent)
            {
                throw new MultimediaException("asset.sprite.dimensions", $"sequence canvas {width}x{height} is invalid");
            }

            var offset = sequence.GetProperty("offset");
            if (offset.GetArrayLength() != 2)
            {
                throw new MultimediaException("asset.sprite.offset", "offset needs two integers");
            }

            var x = offset[0].GetInt32();
            var y = offset[1].GetInt32();
            var paths = sequence.GetProperty("framePaths");
            if (paths.GetArrayLength() != frames)
            {
                throw new MultimediaException("asset.tuple.closure", $"a sequence has {paths.GetArrayLength()} images for {frames} frames");
            }

            var at = slot * entries;
            foreach (var path in paths.EnumerateArray())
            {
                var relative = path.GetString()
                    ?? throw new MultimediaException("asset.reference.missing", "a frame path is null");
                images[at++] = new EffectImage(x, y, SpritePackage.ReadImage(root, relative, width, height, ref sourceBytes));
            }

            if (!times.Loop)
            {
                images[at] = images[at - 1];
            }
        }

        return images;
    }

    private static BakedEffectContext? ReadContext(JsonElement context)
    {
        if (context.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var kind = Text(context, "kind");
        if (kind is not ("asset" or "composition"))
        {
            throw new MultimediaException("asset.manifest.invalid", $"unknown context kind '{kind}'");
        }

        var timeline = context.GetProperty("timeline");
        var timed = timeline.ValueKind != JsonValueKind.Null;
        var duration = timed ? timeline.GetProperty("durationSeconds").GetDouble() : (double?)null;
        if (duration is { } seconds && (!double.IsFinite(seconds) || seconds < 0))
        {
            throw new MultimediaException("asset.manifest.invalid", "the context duration must be finite and not negative");
        }

        return new BakedEffectContext(
            kind,
            Text(context, "id"),
            context.GetProperty("animation").GetString(),
            context.GetProperty("pose").GetString(),
            duration,
            timed ? timeline.GetProperty("bounded").GetBoolean() : null);
    }

    private static int Index(JsonElement entry, string property, int count)
    {
        var value = entry.GetProperty(property).GetInt32();
        return (uint)value < (uint)count
            ? value
            : throw new MultimediaException("asset.reference.index", $"{property} {value} is outside 0..{count - 1}");
    }

    private static string Text(JsonElement element, string property) =>
        element.GetProperty(property).GetString() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new MultimediaException("asset.manifest.invalid", $"{property} must be a non-blank string");

    private static System.Numerics.Vector3 Vector(JsonElement array)
    {
        var value = array.GetArrayLength() == 3
            ? new System.Numerics.Vector3(array[0].GetSingle(), array[1].GetSingle(), array[2].GetSingle())
            : throw new MultimediaException("asset.profile.values", "a rotation needs three numbers");
        return float.IsFinite(value.LengthSquared())
            ? value
            : throw new MultimediaException("asset.profile.values", "a rotation must be finite");
    }

    private readonly record struct Times(double From, double To, double Fps, double Play, bool Loop, double[] Durations);

    private sealed record Header(
        string Target,
        string DefinitionId,
        long Seed,
        string OccurrenceId,
        BakedEffectContext? Context,
        IReadOnlyList<BakedEffectView> Views,
        IReadOnlyList<PackageOrientation> Orientations,
        Times Times);
}
