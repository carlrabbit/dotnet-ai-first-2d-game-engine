using System.Numerics;

namespace Engine.Multimedia.Effects;

/// <summary>
/// One effect submitted for one frame, by value. The game owns spawning, movement, expiry and the
/// clock; nothing is retained between frames. <see cref="Id"/> is unique within a frame and orders
/// effects of equal depth: the larger id is blended over the smaller.
/// </summary>
public readonly record struct EffectInstance(long Id, EffectVisual Visual, Vector3 Position)
{
    /// <summary>Usually <c>Visual.Timeline.FrameAt(age)</c>.</summary>
    public int Frame { get; init; }

    public int Orientation { get; init; }

    /// <summary>The produced view. Null selects the view made for the camera azimuth.</summary>
    public int? Direction { get; init; }

    /// <summary>Screen rotation about the origin, permitted only for exact top-down views.</summary>
    public float YawDegrees { get; init; }

    public float Scale { get; init; } = 1f;

    /// <summary>Multiplies the image alpha; finite, in [0, 1].</summary>
    public float Opacity { get; init; } = 1f;
}
