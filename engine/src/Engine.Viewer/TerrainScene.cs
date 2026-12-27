using System.Numerics;
using Engine.Multimedia;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;

namespace Engine.Viewer;

/// <summary>
/// Resolved terrain content made drawable for one view profile: its packages, one resident copy each,
/// and the static sprite field over its placements. Placements are content, not entities.
/// </summary>
public sealed class TerrainScene
{
    private TerrainScene(TerrainContent content, IReadOnlyList<SpritePackage> packages, StaticSpriteField field, Camera view)
    {
        Content = content;
        Packages = packages;
        Field = field;
        View = view;
    }

    public TerrainContent Content { get; }

    /// <summary>The distinct packages of the definitions, for the renderer's atlas.</summary>
    public IReadOnlyList<SpritePackage> Packages { get; }

    public StaticSpriteField Field { get; }

    /// <summary>The camera the field was indexed for, at the world origin; pan and zoom copies of it.</summary>
    public Camera View { get; }

    /// <summary>The camera elevation of a profile: <c>top</c> is exact overhead, <c>iso</c> is 35 degrees.</summary>
    public static float ElevationOf(string profile) => profile switch
    {
        "top" => 90,
        "iso" => 35,
        _ => throw new ArgumentException($"unknown profile '{profile}' (top, iso)", nameof(profile)),
    };

    /// <summary>
    /// Loads the manifest and the requested profile of every definition. Throws without yielding a scene
    /// when the content, a package or its compatibility with the profile's camera is invalid. Positions
    /// become metres relative to <paramref name="origin"/>.
    /// </summary>
    public static TerrainScene Load(string manifestPath, string profile, float azimuth = 0, WorldPosition origin = default)
    {
        var elevation = ElevationOf(profile);
        var content = TerrainContent.Load(manifestPath);
        var shared = new Dictionary<string, SpritePackage>(StringComparer.OrdinalIgnoreCase);
        var visuals = new SpritePackage[content.Definitions.Count];
        Camera? view = null;
        for (var i = 0; i < visuals.Length; i++)
        {
            var directory = content.PackageDirectory(i, profile);
            if (!shared.TryGetValue(directory, out var package))
            {
                package = SpritePackage.Load(directory);
                shared.Add(directory, package);
            }

            view ??= new Camera(azimuth, elevation, package.Profile.PixelsPerUnit);
            var id = content.Definitions[i].Id;
            if (package.Profile.ElevationDegrees != elevation)
            {
                throw new MultimediaException("scene.incompatible.elevation", $"definition '{id}': the '{profile}' package is not at {elevation} degrees");
            }

            if (package.Profile.PixelsPerUnit != view.PixelsPerUnit)
            {
                throw new MultimediaException("scene.incompatible.scale", $"definition '{id}': packages of one scene need one pixel scale");
            }

            if (elevation != 90 && package.Directions.Count == 0)
            {
                throw new MultimediaException("scene.incompatible.view", $"definition '{id}' has no produced view");
            }

            visuals[i] = package;
        }

        view ??= new Camera(azimuth, elevation, 40);
        var sprites = new SpriteInstance[content.Placements.Count];
        for (var i = 0; i < sprites.Length; i++)
        {
            var placement = content.Placements[i];
            sprites[i] = ViewFacing.Sprite(placement.Id, visuals[placement.Definition], Metres(placement.Position, origin), placement.Yaw, view);
        }

        return new TerrainScene(content, [.. shared.Values], new StaticSpriteField(view, sprites), view);
    }

    public static Vector3 Metres(WorldPosition position, WorldPosition origin = default) => new(
        (float)(((long)position.X - origin.X) / 100.0),
        (float)(((long)position.Y - origin.Y) / 100.0),
        (float)(((long)position.Z - origin.Z) / 100.0));
}

/// <summary>How a free physical yaw is shown by produced visuals.</summary>
public static class ViewFacing
{
    /// <summary>
    /// An exact overhead camera rotates the sprite by the yaw; otherwise the authored direction nearest to
    /// it is shown.
    /// </summary>
    public static SpriteInstance Sprite(string id, SpritePackage package, Vector3 position, Yaw yaw, Camera camera)
    {
        var sprite = new SpriteInstance(id, package, position);
        return camera.ElevationDegrees == 90
            ? sprite with { YawDegrees = yaw.Degrees }
            : sprite with { Direction = Nearest(package, camera.AzimuthDegrees - yaw.Degrees) };
    }

    /// <summary>Seeing an object turned by yaw equals seeing it unturned from azimuth camera - yaw.</summary>
    private static int Nearest(SpritePackage package, float azimuth)
    {
        var best = 0;
        for (var i = 1; i < package.Directions.Count; i++)
        {
            if (Distance(package.Directions[i].AzimuthDegrees, azimuth) < Distance(package.Directions[best].AzimuthDegrees, azimuth))
            {
                best = i;
            }
        }

        return best;

        static float Distance(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, 360));
    }
}
