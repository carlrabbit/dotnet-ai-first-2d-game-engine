using Engine.Multimedia.Rendering;
using Engine.Viewer;

namespace Engine.Benchmarks;

/// <summary>
/// Rain over an opaque scene, including the caller's own work: drops move, their number varies from
/// frame to frame, splashes start and expire.
/// </summary>
public sealed class EffectWorkload
{
    private readonly int _drops;
    private int _step;

    public EffectWorkload(int drops, string opaque)
    {
        _drops = drops;
        Scene = Workload.Create(opaque);
        Rain = new RainEffects(drops, Scene.Camera.AzimuthDegrees, Scene.Camera.ElevationDegrees, Scene.Camera.PixelsPerUnit);
    }

    public Workload Scene { get; }

    public RainEffects Rain { get; }

    public void Frame(FramePreparer frame, int width, int height)
    {
        var now = ++_step / 60.0;
        var count = _drops - (_step % 5 * _drops / 20);
        Rain.Update(count, now, 1 / 60f);
        frame.Begin(Scene.Camera, width, height);
        for (var i = 0; i < Scene.Instances.Count; i++)
        {
            frame.Add(Scene.Instances[i]);
        }

        Rain.Submit(frame, count, now);
        frame.Complete();
    }
}
