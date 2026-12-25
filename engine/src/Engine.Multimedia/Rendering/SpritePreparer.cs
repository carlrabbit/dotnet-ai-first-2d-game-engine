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
}

/// <summary>GPU layout of one quad; mirrors the Sprite struct in sprite.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
public record struct GpuSprite(Vector4 Placement, Vector4 Basis, Vector4 Atlas, Vector4 Depth);

public readonly record struct PreparedSprite(string InstanceId, string LayerId, int Priority, GpuSprite Gpu);

/// <summary>The camera-relative depth interval mapped to the GPU's [0, 1]; larger is nearer.</summary>
public readonly record struct DepthInterval(float Far, float Near);

/// <summary>Pure CPU preparation: compatibility checks, transforms, depth mapping and draw order.</summary>
public static class SpritePreparer
{
    private const float AngleTolerance = 1e-3f;

    public static IReadOnlyList<PreparedSprite> Prepare(
        IReadOnlyList<SpriteInstance> instances,
        Camera camera,
        AtlasLayout atlas,
        int viewportWidth,
        int viewportHeight,
        out DepthInterval interval)
    {
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(atlas);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var far = float.PositiveInfinity;
        var near = float.NegativeInfinity;
        foreach (var instance in instances)
        {
            if (!ids.Add(instance.Id))
            {
                throw new MultimediaException("scene.instance.duplicate", $"instance id '{instance.Id}' is used twice");
            }

            Validate(instance, camera);
            var origin = camera.DepthOf(instance.Position);
            far = MathF.Min(far, origin + (instance.Scale * instance.Package.Profile.DepthMin));
            near = MathF.Max(near, origin + (instance.Scale * instance.Package.Profile.DepthMax));
        }

        // One unit of margin keeps the farthest sample strictly above the cleared depth.
        interval = instances.Count == 0 ? new DepthInterval(-1, 1) : new DepthInterval(far - 1, near + 1);
        var span = interval.Near - interval.Far;

        var prepared = new List<PreparedSprite>();
        foreach (var instance in instances)
        {
            var package = instance.Package;
            var direction = instance.Direction ?? MatchingDirection(instance, camera);
            var screen = camera.WorldToScreen(instance.Position, viewportWidth, viewportHeight);
            var (sin, cos) = Trig.Degrees(instance.YawDegrees);
            var scale = camera.Zoom * instance.Scale;

            // Positive yaw about +Y is counter-clockwise on a top-down screen (y points down).
            var basis = new Vector4(cos * scale, -sin * scale, sin * scale, cos * scale);
            var depthBase = (camera.DepthOf(instance.Position) + (instance.Scale * package.Profile.DepthMin) - interval.Far) / span;
            var depthStep = instance.Scale * (package.Profile.DepthMax - package.Profile.DepthMin) / 65535f / span;

            var selected = instance.Layers?.Select(package.LayerIndex).ToHashSet();
            for (var layer = 0; layer < package.Layers.Count; layer++)
            {
                if (selected is not null && !selected.Contains(layer))
                {
                    continue;
                }

                var index = package.IndexOf(instance.Frame, instance.Orientation, direction, layer);
                var sprite = package.Sprites[index];
                if (sprite.Color is null)
                {
                    continue;
                }

                var slot = atlas.Slot(package, index);
                prepared.Add(new PreparedSprite(
                    instance.Id,
                    package.Layers[layer].Id,
                    package.Layers[layer].Priority,
                    new GpuSprite(
                        new Vector4(screen.X, screen.Y, sprite.OffsetX, sprite.OffsetY),
                        basis,
                        new Vector4(sprite.Color.Width, sprite.Color.Height, slot.X, slot.Y),
                        new Vector4(slot.Page, depthBase, depthStep, 0))));
            }
        }

        // The depth test keeps the first sample drawn when depths are equal, so draw order is the
        // tie rank: higher layer priority, then ascending qualified layer id, then instance id.
        prepared.Sort(static (a, b) =>
        {
            var order = b.Priority.CompareTo(a.Priority);
            if (order == 0)
            {
                order = string.CompareOrdinal(a.LayerId, b.LayerId);
            }

            return order != 0 ? order : string.CompareOrdinal(a.InstanceId, b.InstanceId);
        });
        return prepared;
    }

    private static void Validate(SpriteInstance instance, Camera camera)
    {
        var profile = instance.Package.Profile;
        if (!float.IsFinite(instance.Scale) || instance.Scale <= 0)
        {
            throw new MultimediaException("scene.scale", $"'{instance.Id}': scale must be positive and uniform");
        }

        if (!float.IsFinite(instance.YawDegrees) || !float.IsFinite(instance.Position.LengthSquared()))
        {
            throw new MultimediaException("scene.transform", $"'{instance.Id}': transform must be finite");
        }

        if (MathF.Abs(profile.PixelsPerUnit - camera.PixelsPerUnit) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.scale", $"'{instance.Id}' was produced at {profile.PixelsPerUnit} px/unit, the camera uses {camera.PixelsPerUnit}");
        }

        if (MathF.Abs(profile.ElevationDegrees - camera.ElevationDegrees) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.elevation", $"'{instance.Id}' was produced at elevation {profile.ElevationDegrees}, the camera uses {camera.ElevationDegrees}");
        }

        if (instance.YawDegrees % 360 != 0 && MathF.Abs(camera.ElevationDegrees - 90) > AngleTolerance)
        {
            throw new MultimediaException("scene.incompatible.yaw", $"'{instance.Id}': yaw needs an exact top-down view; oblique facing selects a produced view");
        }

        if (instance.Direction is { } direction && (direction < 0 || direction >= instance.Package.Directions.Count))
        {
            throw new MultimediaException("asset.selection.range", $"'{instance.Id}': direction {direction} does not exist");
        }
    }

    private static int MatchingDirection(SpriteInstance instance, Camera camera)
    {
        var directions = instance.Package.Directions;
        for (var i = 0; i < directions.Count; i++)
        {
            var difference = MathF.IEEERemainder(directions[i].AzimuthDegrees - camera.AzimuthDegrees, 360);
            if (MathF.Abs(difference) <= AngleTolerance)
            {
                return i;
            }
        }

        throw new MultimediaException("scene.incompatible.view", $"'{instance.Id}' has no produced view for camera azimuth {camera.AzimuthDegrees}");
    }
}
