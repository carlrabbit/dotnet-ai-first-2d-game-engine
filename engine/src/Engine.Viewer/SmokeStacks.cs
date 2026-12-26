using System.Numerics;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;

namespace Engine.Viewer;

/// <summary>
/// Game-side use of a baked effect: the game places it, keeps its own clock and restarts the
/// one-shot. The pixels and timing are the producer's; nothing is simulated here.
/// </summary>
public sealed class SmokeStacks(BakedEffectPackage package, Camera camera)
{
    /// <summary>Behind the sprite, in front of it, and a later one with the tilted orientation.</summary>
    private readonly (Vector3 Position, double Delay, int Orientation)[] _stacks =
    [
        (Ground(camera, 0.2f, -0.5f), 3.0, 0),
        (Ground(camera, -0.3f, 0.5f), 1.2, 0),
        (Ground(camera, 1.2f, 0), 2.1, 1),
    ];

    public IReadOnlyList<EffectVisual> Visuals => [package.Visual];

    public void Submit(FramePreparer frame, double now)
    {
        var visual = package.Visual;
        for (var i = 0; i < _stacks.Length; i++)
        {
            var (position, delay, orientation) = _stacks[i];
            var age = (now + delay) % visual.Timeline.DurationSeconds;
            frame.AddEffect(new EffectInstance(i, visual, position)
            {
                Frame = visual.Timeline.FrameAt(age),
                Orientation = orientation,
            });
        }
    }

    /// <summary>A ground point by screen-right and toward-camera distances in meters.</summary>
    private static Vector3 Ground(Camera camera, float right, float toward)
    {
        var basis = camera.Basis;
        var forward = Vector3.Normalize(basis.TowardCamera with { Y = 0 });
        return (basis.Right * right) + (forward * toward);
    }
}
