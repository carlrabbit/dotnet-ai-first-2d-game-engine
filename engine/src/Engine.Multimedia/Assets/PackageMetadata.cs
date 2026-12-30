using System.Numerics;

namespace Engine.Multimedia.Assets;

/// <summary>A produced whole-target rotation, selectable per sprite.</summary>
public sealed record PackageOrientation(string Name, Vector3 RotationDegrees);

public sealed record PackageLight(Vector3 Direction, float Intensity);

/// <summary>The source-qualified clip an instance plays and its start on the package timeline.</summary>
public sealed record PackageClip(string AnimationId, double StartSeconds);

/// <summary>
/// Authored membership of a shared interaction: at shared time T the clip's local time is
/// T - <see cref="StartSeconds"/>. <see cref="Position"/> and <see cref="RotationDegrees"/> place a
/// standalone asset origin in the shared frame; composed packages are already placed.
/// </summary>
public sealed record PackageSync(
    string SetId,
    string Role,
    double StartSeconds,
    double DurationSeconds,
    bool Loop,
    Vector3 Position,
    Vector3 RotationDegrees);

public sealed record PackageInstance(
    string Id,
    IReadOnlyList<string> CompatibilitySets,
    PackageClip? Clip,
    IReadOnlyList<PackageSync> Sync);
