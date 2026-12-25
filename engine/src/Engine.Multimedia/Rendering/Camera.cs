using System.Numerics;

namespace Engine.Multimedia.Rendering;

/// <summary>Orthonormal view basis: C toward the camera, R screen right, U = C x R screen up.</summary>
public readonly record struct ViewBasis(Vector3 TowardCamera, Vector3 Right, Vector3 Up)
{
    /// <summary>Matches the producer: C = (sin a cos e, sin e, cos a cos e), R = (cos a, 0, -sin a).</summary>
    public static ViewBasis From(float azimuthDegrees, float elevationDegrees)
    {
        var (sinA, cosA) = Trig.Degrees(azimuthDegrees);
        var (sinE, cosE) = Trig.Degrees(elevationDegrees);
        var toward = new Vector3(sinA * cosE, sinE, cosA * cosE);
        var right = new Vector3(cosA, 0, -sinA);
        return new ViewBasis(toward, right, Vector3.Cross(toward, right));
    }
}

internal static class Trig
{
    /// <summary>Exact at multiples of 90 degrees so lattice registration has no residue.</summary>
    public static (float Sin, float Cos) Degrees(float degrees)
    {
        var reduced = ((degrees % 360f) + 360f) % 360f;
        return reduced switch
        {
            0f => (0f, 1f),
            90f => (1f, 0f),
            180f => (0f, -1f),
            270f => (-1f, 0f),
            _ => ((float)Math.Sin(reduced * Math.PI / 180), (float)Math.Cos(reduced * Math.PI / 180)),
        };
    }
}

/// <summary>
/// Orthographic camera. <see cref="Target"/> is the world point at the viewport center; screen
/// coordinates are pixels, x right and y down.
/// </summary>
public sealed record Camera
{
    public Camera(float azimuthDegrees, float elevationDegrees, float pixelsPerUnit)
    {
        if (!float.IsFinite(azimuthDegrees) || !float.IsFinite(elevationDegrees) || MathF.Abs(elevationDegrees) > 90)
        {
            throw new MultimediaException("camera.view", "azimuth and elevation must be finite; |elevation| <= 90");
        }

        if (!float.IsFinite(pixelsPerUnit) || pixelsPerUnit <= 0)
        {
            throw new MultimediaException("camera.scale", "pixelsPerUnit must be positive");
        }

        AzimuthDegrees = azimuthDegrees;
        ElevationDegrees = elevationDegrees;
        PixelsPerUnit = pixelsPerUnit;
        Basis = ViewBasis.From(azimuthDegrees, elevationDegrees);
    }

    private readonly float _zoom = 1f;

    public float AzimuthDegrees { get; }

    public float ElevationDegrees { get; }

    public float PixelsPerUnit { get; }

    public ViewBasis Basis { get; }

    public Vector3 Target { get; init; }

    public float Zoom
    {
        get => _zoom;
        init => _zoom = float.IsFinite(value) && value > 0
            ? value
            : throw new MultimediaException("camera.zoom", "zoom must be positive");
    }

    private float Scale => Zoom * PixelsPerUnit;

    public Vector2 WorldToScreen(Vector3 world, int viewportWidth, int viewportHeight)
    {
        var relative = world - Target;
        return new Vector2(
            (viewportWidth * 0.5f) + (Vector3.Dot(relative, Basis.Right) * Scale),
            (viewportHeight * 0.5f) - (Vector3.Dot(relative, Basis.Up) * Scale));
    }

    /// <summary>Depth of a world point relative to the camera target; larger is nearer.</summary>
    public float DepthOf(Vector3 world) => Vector3.Dot(world - Target, Basis.TowardCamera);

    /// <summary>The point under a pixel on the camera-facing plane through the target.</summary>
    public Vector3 ScreenToViewPlane(Vector2 screen, int viewportWidth, int viewportHeight)
    {
        var x = (screen.X - (viewportWidth * 0.5f)) / Scale;
        var y = ((viewportHeight * 0.5f) - screen.Y) / Scale;
        return Target + (Basis.Right * x) + (Basis.Up * y);
    }

    /// <summary>The point under a pixel on the horizontal plane at world height <paramref name="height"/>.</summary>
    public Vector3 ScreenToGround(Vector2 screen, int viewportWidth, int viewportHeight, float height = 0)
    {
        if (MathF.Abs(Basis.TowardCamera.Y) < 1e-6f)
        {
            throw new MultimediaException("camera.ground", "a horizontal view never intersects the ground plane");
        }

        var onPlane = ScreenToViewPlane(screen, viewportWidth, viewportHeight);
        return onPlane + (Basis.TowardCamera * ((height - onPlane.Y) / Basis.TowardCamera.Y));
    }
}
