using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Multimedia.Effects;

namespace Engine.Multimedia.Rendering;

/// <summary>GPU layout of one effect quad; mirrors the Effect struct in effect.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct GpuEffect(Vector4 Placement, Vector4 Basis, Vector4 Atlas, Vector4 Params);

public sealed partial class FramePreparer
{
    private readonly HashSet<long> _effectIds = [];
    private EffectKey[] _effectKeys = new EffectKey[64];
    private GpuEffect[] _effectUnordered = new GpuEffect[64];
    private GpuEffect[] _effectQuads = new GpuEffect[64];
    private int _effectCount;

    public EffectAtlas? Effects { get; }

    /// <summary>Effects added since <c>Begin</c>, including ones that draw nothing.</summary>
    public int EffectCount => _effectIds.Count;

    public int EffectQuadCount => Completed()._effectCount;

    /// <summary>Visible effects, farthest first, ties by ascending id.</summary>
    public ReadOnlySpan<GpuEffect> EffectQuads => Completed()._effectQuads.AsSpan(0, _effectCount);

    /// <summary>Effect slots retained for reuse.</summary>
    public int EffectCapacity => _effectKeys.Length;

    /// <summary>The id of the effect drawn at <paramref name="index"/>.</summary>
    public long EffectId(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)Completed()._effectCount);
        return _effectKeys[index].Id;
    }

    /// <summary>
    /// Adds one effect. Effects never change the frame's depth interval, so opaque depth is mapped
    /// the same with and without them.
    /// </summary>
    public void AddEffect(in EffectInstance effect)
    {
        try
        {
            SubmitEffect(effect);
        }
        catch
        {
            Reject();
            throw;
        }
    }

    private void SubmitEffect(in EffectInstance effect)
    {
        ThrowIfRejected();
        if (_camera is null || _complete)
        {
            throw new MultimediaException("scene.frame.state", "Add needs Begin and must precede Complete");
        }

        var visual = effect.Visual ?? throw new ArgumentNullException(nameof(effect), "an effect needs a visual");
        if (!_effectIds.Add(effect.Id))
        {
            throw new MultimediaException("scene.instance.duplicate", $"effect id {effect.Id} is used twice");
        }

        var slots = Effects?.Slots(visual)
            ?? throw new MultimediaException("atlas.not-resident", $"effect '{visual.Name}': this frame has no effect atlas");
        var camera = _camera;
        if (!float.IsFinite(effect.Scale) || effect.Scale <= 0)
        {
            throw new MultimediaException("scene.scale", $"effect {effect.Id}: scale must be positive and uniform");
        }

        if (!float.IsFinite(effect.Opacity) || effect.Opacity is < 0 or > 1)
        {
            throw new MultimediaException("scene.opacity", $"effect {effect.Id}: opacity must be in [0, 1]");
        }

        if (!float.IsFinite(effect.YawDegrees) || !float.IsFinite(effect.Position.LengthSquared()))
        {
            throw new MultimediaException("scene.transform", $"effect {effect.Id}: transform must be finite");
        }

        if (MathF.Abs(visual.PixelsPerUnit - camera.PixelsPerUnit) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.scale", $"effect {effect.Id} was produced at {visual.PixelsPerUnit} px/unit, the camera uses {camera.PixelsPerUnit}");
        }

        if (MathF.Abs(visual.ElevationDegrees - camera.ElevationDegrees) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.elevation", $"effect {effect.Id} was produced at elevation {visual.ElevationDegrees}, the camera uses {camera.ElevationDegrees}");
        }

        if (effect.YawDegrees % 360 != 0 && MathF.Abs(camera.ElevationDegrees - 90) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.yaw", $"effect {effect.Id}: yaw needs an exact top-down view");
        }

        if ((uint)effect.Frame >= (uint)visual.FrameCount || (uint)effect.Orientation >= (uint)visual.OrientationCount
            || (effect.Direction is { } chosen && (uint)chosen >= (uint)visual.Azimuths.Length))
        {
            throw new MultimediaException("asset.selection.range", $"effect {effect.Id}: '{visual.Name}' has no such frame, orientation or view");
        }

        var view = effect.Direction ?? MatchingView(effect.Id, visual, camera);
        var screen = camera.WorldToScreen(effect.Position, _width, _height);
        var depth = camera.DepthOf(effect.Position);
        var (sin, cos) = Trig.Degrees(effect.YawDegrees);
        var scale = camera.Zoom * effect.Scale;
        var reach = scale * (2f * EffectVisual.MaxExtent);
        if (!float.IsFinite(screen.X) || !float.IsFinite(screen.Y) || !float.IsFinite(depth) || !float.IsFinite(reach))
        {
            throw new MultimediaException("scene.transform", $"effect {effect.Id}: the transform is not representable");
        }

        var index = visual.IndexOf(view, effect.Orientation, effect.Frame);
        var image = visual.Image(index);
        if (image.Pixels is not { } pixels || effect.Opacity == 0)
        {
            return;
        }

        if (_effectCount == _effectKeys.Length)
        {
            var capacity = checked(_effectKeys.Length * 2);
            Array.Resize(ref _effectKeys, capacity);
            Array.Resize(ref _effectUnordered, capacity);
            _effectQuads = new GpuEffect[capacity];
        }

        var slot = slots[index];
        _effectUnordered[_effectCount] = new GpuEffect(
            new Vector4(screen.X, screen.Y, image.OffsetX, image.OffsetY),
            new Vector4(cos * scale, -sin * scale, sin * scale, cos * scale),
            new Vector4(pixels.Width, pixels.Height, slot.X, slot.Y),
            new Vector4(slot.Page, depth, effect.Opacity, 0));
        _effectKeys[_effectCount] = new EffectKey(depth, effect.Id, _effectCount);
        _effectCount++;
    }

    private void BeginEffects()
    {
        _effectIds.Clear();
        _effectCount = 0;
    }

    private void CompleteEffects()
    {
        _effectKeys.AsSpan(0, _effectCount).Sort();
        var span = Interval.Near - Interval.Far;
        for (var i = 0; i < _effectCount; i++)
        {
            var quad = _effectUnordered[_effectKeys[i].Source];

            // Every opaque sample lies inside the interval with a margin, so clamping an effect that
            // is outside it changes no depth comparison. The lower bound stays above the cleared depth.
            var z = Math.Clamp((quad.Params.Y - Interval.Far) / span, 0.5f / span, 1f);
            _effectQuads[i] = quad with { Params = new Vector4(quad.Params.X, z, quad.Params.Z, 0) };
        }
    }

    private static int MatchingView(long id, EffectVisual visual, Camera camera)
    {
        var azimuths = visual.Azimuths;
        for (var i = 0; i < azimuths.Length; i++)
        {
            if (MathF.Abs(MathF.IEEERemainder(azimuths[i] - camera.AzimuthDegrees, 360)) <= AngleTolerance)
            {
                return i;
            }
        }

        throw new MultimediaException("scene.incompatible.view", $"effect {id} has no produced view for camera azimuth {camera.AzimuthDegrees}");
    }

    private readonly struct EffectKey(float depth, long id, int source) : IComparable<EffectKey>
    {
        private readonly float _depth = depth;

        public long Id { get; } = id;

        public int Source { get; } = source;

        public int CompareTo(EffectKey other)
        {
            var order = _depth.CompareTo(other._depth);
            return order != 0 ? order : Id.CompareTo(other.Id);
        }
    }
}
