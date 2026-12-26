using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Effects;

/// <summary>
/// One cropped frame of an effect: straight-alpha sRGB RGBA8 pixels, and the offset of the crop's
/// top-left from the effect origin in sprite pixels (x right, y down). Null pixels draw nothing.
/// </summary>
public readonly record struct EffectImage(int OffsetX, int OffsetY, RgbaImage? Pixels)
{
    public static EffectImage Empty => default;
}

/// <summary>
/// A prepared, immutable transparent visual: registered crops over produced views, orientations and
/// frames, one schedule and the pixel scale and elevation they were produced at. It copies its
/// input. It carries no depth: an effect is flat at the depth of its position. It is not a sprite
/// package and does not relax the importer's binary coverage.
/// </summary>
public sealed class EffectVisual
{
    /// <summary>Largest crop edge and offset magnitude, keeping pixel registration exact.</summary>
    public const int MaxExtent = 16384;

    private readonly float[] _azimuths;
    private readonly EffectImage[] _images;

    private EffectVisual(string name, float pixelsPerUnit, float elevationDegrees, float[] azimuths, int orientations, SpriteTimeline timeline, EffectImage[] images)
    {
        Name = name;
        PixelsPerUnit = pixelsPerUnit;
        ElevationDegrees = elevationDegrees;
        _azimuths = azimuths;
        ViewAzimuths = Array.AsReadOnly(azimuths);
        OrientationCount = orientations;
        Timeline = timeline;
        _images = images;
    }

    public string Name { get; }

    public float PixelsPerUnit { get; }

    public float ElevationDegrees { get; }

    public IReadOnlyList<float> ViewAzimuths { get; }

    public int OrientationCount { get; }

    /// <summary>Frame times and durations; sample it with a game-owned clock or age.</summary>
    public SpriteTimeline Timeline { get; }

    public int FrameCount => Timeline.FrameCount;

    /// <summary>
    /// One registered crop of the visual's own copy. Like package rasters, its pixel array must not
    /// be modified.
    /// </summary>
    public EffectImage Image(int view, int orientation, int frame) =>
        (uint)view < (uint)_azimuths.Length && (uint)orientation < (uint)OrientationCount && (uint)frame < (uint)FrameCount
            ? _images[IndexOf(view, orientation, frame)]
            : throw new MultimediaException("asset.selection.range", $"'{Name}' has no such frame, orientation or view");

    internal int ImageCount => _images.Length;

    internal float[] Azimuths => _azimuths;

    internal EffectImage Image(int index) => _images[index];

    internal int IndexOf(int view, int orientation, int frame) =>
        ((((view * OrientationCount) + orientation) * FrameCount) + frame);

    /// <param name="images">View-major, then orientation, then frame.</param>
    public static EffectVisual Create(
        string name,
        float pixelsPerUnit,
        float elevationDegrees,
        IReadOnlyList<float> viewAzimuths,
        SpriteTimeline timeline,
        IReadOnlyList<EffectImage> images,
        int orientationCount = 1)
    {
        ArgumentNullException.ThrowIfNull(viewAzimuths);
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(images);
        static MultimediaException Bad(string why) => new("effect.invalid", why);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw Bad("an effect visual needs a name");
        }

        if (!float.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0)
        {
            throw Bad($"'{name}': pixelsPerUnit must be positive");
        }

        if (!float.IsFinite(elevationDegrees) || MathF.Abs(elevationDegrees) > 90)
        {
            throw Bad($"'{name}': elevation must be finite and at most 90 degrees");
        }

        var azimuths = viewAzimuths.ToArray();
        if (azimuths.Length == 0 || azimuths.Any(a => !float.IsFinite(a)))
        {
            throw Bad($"'{name}': at least one finite view azimuth is required");
        }

        for (var i = 0; i < azimuths.Length; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (MathF.Abs(MathF.IEEERemainder(azimuths[i] - azimuths[j], 360)) <= 1e-3f)
                {
                    throw Bad($"'{name}': two views have the same azimuth");
                }
            }
        }

        if (orientationCount <= 0)
        {
            throw Bad($"'{name}': orientationCount must be positive");
        }

        var expected = (long)azimuths.Length * orientationCount * timeline.FrameCount;
        if (images.Count != expected)
        {
            throw Bad($"'{name}': {images.Count} images given, views x orientations x frames is {expected}");
        }

        var copies = new EffectImage[images.Count];
        for (var i = 0; i < copies.Length; i++)
        {
            var image = images[i];
            if (Math.Abs((long)image.OffsetX) > MaxExtent || Math.Abs((long)image.OffsetY) > MaxExtent)
            {
                throw Bad($"'{name}': image {i} is offset more than {MaxExtent} px");
            }

            if (image.Pixels is not { } pixels)
            {
                copies[i] = EffectImage.Empty;
                continue;
            }

            if (pixels.Width is <= 0 or > MaxExtent || pixels.Height is <= 0 or > MaxExtent
                || pixels.Pixels is null || pixels.Pixels.LongLength != (long)pixels.Width * pixels.Height * 4)
            {
                throw Bad($"'{name}': image {i} is not a {pixels.Width}x{pixels.Height} RGBA8 raster");
            }

            // A raster without any coverage takes no atlas space.
            var visible = false;
            for (var at = 3; at < pixels.Pixels.Length && !visible; at += 4)
            {
                visible = pixels.Pixels[at] != 0;
            }

            copies[i] = visible
                ? image with { Pixels = new RgbaImage(pixels.Width, pixels.Height, [.. pixels.Pixels]) }
                : EffectImage.Empty;
        }

        return new EffectVisual(name, pixelsPerUnit, elevationDegrees, azimuths, orientationCount, timeline, copies);
    }
}
