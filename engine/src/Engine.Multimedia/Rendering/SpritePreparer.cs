using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Multimedia.Assets;

namespace Engine.Multimedia.Rendering;

/// <summary>
/// One placed package selection. <see cref="Position"/> is the world position of the package
/// origin; layers baked into one package keep their own offsets, so partition origins and root
/// motion are never added a second time.
/// </summary>
public sealed record SpriteInstance(string Id, SpritePackage Package, Vector3 Position)
{
    public int Frame { get; init; }

    public int Orientation { get; init; }

    /// <summary>
    /// The produced view. Null selects the view made for the camera azimuth. An explicit index of
    /// another view of the same elevation shows the object facing a different way.
    /// </summary>
    public int? Direction { get; init; }

    /// <summary>Yaw about +Y, permitted only for exact top-down views (rotates registered channels).</summary>
    public float YawDegrees { get; init; }

    public float Scale { get; init; } = 1f;

    /// <summary>Qualified layer ids to draw; null draws all layers.</summary>
    public IReadOnlyCollection<string>? Layers { get; init; }

    /// <summary>Palette id of the frame's <see cref="PaletteSet"/>; zero draws materials as produced.</summary>
    public int Palette { get; init; }
}

/// <summary>GPU layout of one quad; mirrors the Sprite struct in sprite.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct GpuSprite(Vector4 Placement, Vector4 Basis, Vector4 Atlas, Vector4 Depth, Vector4 Recolor);

public readonly record struct PreparedSprite(string InstanceId, string LayerId, int Priority, GpuSprite Gpu);

/// <summary>The camera-relative depth interval mapped to the GPU's [0, 1]; larger is nearer.</summary>
public readonly record struct DepthInterval(float Far, float Near);

/// <summary>One-shot preparation of a list; recurring frames reuse a <see cref="FramePreparer"/>.</summary>
public static class SpritePreparer
{
    public static IReadOnlyList<PreparedSprite> Prepare(
        IReadOnlyList<SpriteInstance> instances,
        Camera camera,
        AtlasLayout atlas,
        int viewportWidth,
        int viewportHeight,
        out DepthInterval interval)
    {
        ArgumentNullException.ThrowIfNull(instances);
        var frame = new FramePreparer(atlas);
        frame.Begin(camera, viewportWidth, viewportHeight);
        for (var i = 0; i < instances.Count; i++)
        {
            frame.Add(instances[i]);
        }

        frame.Complete();
        interval = frame.Interval;
        var prepared = new PreparedSprite[frame.QuadCount];
        for (var i = 0; i < prepared.Length; i++)
        {
            prepared[i] = frame[i];
        }

        return prepared;
    }
}
