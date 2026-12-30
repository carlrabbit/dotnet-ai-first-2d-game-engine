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
    private TerrainScene(TerrainContent content, string profile, IReadOnlyList<SpritePackage> packages, StaticSpriteField field, Camera view)
    {
        Profile = profile;
        Content = content;
        Packages = packages;
        Field = field;
        View = view;
    }

    public TerrainContent Content { get; }

    /// <summary>The loaded view profile name.</summary>
    public string Profile { get; }

    /// <summary>The distinct packages of the definitions, for the renderer's atlas.</summary>
    public IReadOnlyList<SpritePackage> Packages { get; }

    public StaticSpriteField Field { get; }

    /// <summary>The camera the field was indexed for, at the world origin; pan and zoom copies of it.</summary>
    public Camera View { get; }

    /// <summary>
    /// The elevation a named legacy profile guarantees: <c>top</c> is exact overhead, <c>iso</c> is 35 degrees.
    /// Other profiles have no fixed elevation; their packages state it.
    /// </summary>
    public static float ElevationOf(string profile) => RequiredElevation(profile)
        ?? throw new ArgumentException($"profile '{profile}' has no fixed elevation; it comes from its packages", nameof(profile));

    private static float? RequiredElevation(string profile) => profile switch
    {
        "top" => 90,
        "iso" => 35,
        _ => null,
    };

    /// <summary>
    /// Loads the manifest and the requested profile of every definition. Throws without yielding a scene
    /// when the content, a package or its compatibility with the others' camera is invalid. Positions
    /// become metres relative to <paramref name="origin"/>.
    /// </summary>
    /// <remarks>
    /// Elevation and pixel scale come from the packages, at full precision, and all of them must agree.
    /// <c>top</c> and <c>iso</c> additionally require 90 and 35 degrees and default to azimuth 0. For any
    /// other profile the azimuth defaults to the first package's first produced direction (0 overhead), and
    /// every package of an oblique view must have that direction. Content without definitions states no
    /// view: <c>top</c> and <c>iso</c> then use 40 pixels per metre, any other profile needs
    /// <paramref name="emptyView"/>.
    /// </remarks>
    public static TerrainScene Load(
        string manifestPath, string profile, float? azimuth = null, WorldPosition origin = default, Camera? emptyView = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(profile);
        var required = RequiredElevation(profile);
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

            var id = content.Definitions[i].Id;
            var elevation = package.Profile.ElevationDegrees;
            if (required is { } fixedElevation && elevation != fixedElevation)
            {
                throw new MultimediaException("scene.incompatible.elevation", $"definition '{id}': the '{profile}' package is not at {fixedElevation} degrees");
            }

            view ??= new Camera(
                azimuth ?? (required is not null || elevation == 90 || package.Directions.Count == 0 ? 0 : package.Directions[0].AzimuthDegrees),
                elevation,
                package.Profile.PixelsPerUnit);
            if (elevation != view.ElevationDegrees)
            {
                throw new MultimediaException("scene.incompatible.elevation", $"definition '{id}': packages of one scene need one elevation");
            }

            if (package.Profile.PixelsPerUnit != view.PixelsPerUnit)
            {
                throw new MultimediaException("scene.incompatible.scale", $"definition '{id}': packages of one scene need one pixel scale");
            }

            if (elevation != 90 && (package.Directions.Count == 0 || (required is null && !Faces(package, view.AzimuthDegrees))))
            {
                throw new MultimediaException("scene.incompatible.view", $"definition '{id}' has no produced view for azimuth {view.AzimuthDegrees}");
            }

            visuals[i] = package;
        }

        view ??= emptyView ?? (required is { } known
            ? new Camera(azimuth ?? 0, known, 40)
            : throw new MultimediaException("scene.view.required", $"content without definitions states no '{profile}' view; pass one"));
        var sprites = new SpriteInstance[content.Placements.Count];
        for (var i = 0; i < sprites.Length; i++)
        {
            var placement = content.Placements[i];
            sprites[i] = ViewFacing.Sprite(placement.Id, visuals[placement.Definition], Metres(placement.Position, origin), placement.Yaw, view);
        }

        return new TerrainScene(content, profile, [.. shared.Values], new StaticSpriteField(view, sprites), view);

        static bool Faces(SpritePackage package, float azimuth) =>
            package.Directions.Any(d => MathF.Abs(MathF.IEEERemainder(d.AzimuthDegrees - azimuth, 360)) <= 1e-3f);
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
