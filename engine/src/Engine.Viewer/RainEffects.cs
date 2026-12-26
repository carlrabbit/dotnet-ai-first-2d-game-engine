using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;

namespace Engine.Viewer;

/// <summary>
/// Game-side rain: ordinary arrays the caller moves and submits. The engine has no emitter; this is
/// the kind of code a game writes. Both visuals are synthetic, generated here: a falling streak
/// and a flip-book splash of the shape an offline bake would deliver. Update and Submit allocate
/// nothing.
/// </summary>
public sealed class RainEffects
{
    private const int SplashFrames = 8;
    private const double SplashHold = 0.05;
    private const float Top = 6;

    private readonly Vector3[] _drops;
    private readonly float[] _speeds;
    private readonly (Vector3 Position, double Born)[] _splashes;
    private int _nextSplash;

    public RainEffects(int capacity, float azimuthDegrees, float elevationDegrees, float pixelsPerUnit, int seed = 57)
    {
        Streak = EffectVisual.Create(
            "synthetic-rain-streak",
            pixelsPerUnit,
            elevationDegrees,
            [azimuthDegrees],
            SpriteTimeline.Create([0], [null], [], null, loop: false),
            [new EffectImage(-1, -10, Raster(2, 10, (_, y) => (190, 215, 255, (byte)(20 + (y * 18)))))]);
        Splash = EffectVisual.Create(
            "synthetic-baked-splash",
            pixelsPerUnit,
            elevationDegrees,
            [azimuthDegrees],
            SpriteTimeline.Create(
                [.. Enumerable.Range(0, SplashFrames + 1).Select(i => i * SplashHold)],
                [.. Enumerable.Range(0, SplashFrames + 1).Select(i => (double?)(i < SplashFrames ? SplashHold : 0))],
                [],
                SplashFrames * SplashHold,
                loop: false),
            [.. Enumerable.Range(0, SplashFrames + 1).Select(SplashImage)]);

        var random = new Random(seed);
        _drops = new Vector3[capacity];
        _speeds = new float[capacity];
        _splashes = new (Vector3, double)[Math.Max(1, capacity / 8)];
        for (var i = 0; i < capacity; i++)
        {
            _drops[i] = new Vector3((float)random.NextDouble() * 9, (float)random.NextDouble() * Top, (float)random.NextDouble() * 9);
            _speeds[i] = 5 + ((float)random.NextDouble() * 3);
        }

        Array.Fill(_splashes, (default, double.NegativeInfinity));
    }

    public EffectVisual Streak { get; }

    public EffectVisual Splash { get; }

    public IReadOnlyList<EffectVisual> Visuals => [Streak, Splash];

    /// <summary>Moves the first <paramref name="count"/> drops; one that lands leaves a splash and restarts.</summary>
    public void Update(int count, double now, float seconds)
    {
        for (var i = 0; i < count; i++)
        {
            var drop = _drops[i];
            drop.Y -= _speeds[i] * seconds;
            if (drop.Y <= 0)
            {
                _splashes[_nextSplash] = (drop with { Y = 0.05f }, now);
                _nextSplash = (_nextSplash + 1) % _splashes.Length;
                drop.Y += Top;
            }

            _drops[i] = drop;
        }
    }

    /// <summary>Submits <paramref name="count"/> drops and every splash still playing.</summary>
    public void Submit(FramePreparer frame, int count, double now)
    {
        for (var i = 0; i < count; i++)
        {
            frame.AddEffect(new EffectInstance(i, Streak, _drops[i]) { Opacity = 0.8f });
        }

        for (var i = 0; i < _splashes.Length; i++)
        {
            var age = now - _splashes[i].Born;
            if (age >= 0 && age < Splash.Timeline.DurationSeconds)
            {
                frame.AddEffect(new EffectInstance(_drops.Length + i, Splash, _splashes[i].Position) { Frame = Splash.Timeline.FrameAt(age) });
            }
        }
    }

    /// <summary>An expanding, fading ring.</summary>
    private static EffectImage SplashImage(int frame)
    {
        var radius = 1f + frame;
        var fade = 1f - (frame / (float)SplashFrames);
        return new EffectImage(-10, -6, Raster(20, 12, (x, y) =>
        {
            var (dx, dy) = (x - 9.5f, (y - 5.5f) * 1.8f);
            var edge = MathF.Max(0, 1 - (MathF.Abs(MathF.Sqrt((dx * dx) + (dy * dy)) - radius) / 1.5f));
            return (225, 240, 255, (byte)(220 * edge * fade));
        }));
    }

    private static RgbaImage Raster(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var bytes = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = ((y * width) + x) * 4;
                (bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]) = pixel(x, y);
            }
        }

        return new RgbaImage(width, height, bytes);
    }
}
