using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Effects;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

/// <summary>Synthetic effect fixtures: every byte is chosen here; none comes from a producer.</summary>
internal static class SyntheticEffects
{
    public static SpriteTimeline Static() => SpriteTimeline.Create([0], [null], [], null, loop: false);

    public static SpriteTimeline Looping(int frames, double hold) => SpriteTimeline.Create(
        [.. Enumerable.Range(0, frames).Select(i => i * hold)],
        [.. Enumerable.Repeat<double?>(hold, frames)],
        [],
        frames * hold,
        loop: true);

    public static RgbaImage Raster(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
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

    /// <summary>A static single-view top-down square centered on the origin.</summary>
    public static EffectVisual Square(int size, byte r, byte g, byte b, byte a) =>
        Still(new EffectImage(-size / 2, -size / 2, Raster(size, size, (_, _) => (r, g, b, a))));

    public static EffectVisual Still(EffectImage image) =>
        EffectVisual.Create("synthetic", 8, 90, [0], Static(), [image]);
}

/// <summary>
/// The published blending contract computed independently in double precision: nearest texel under
/// each pixel center, effects farthest first with ties by ascending id, only where strictly nearer
/// than the opaque sample, source-over of premultiplied linear light, straight sRGB out.
/// </summary>
internal static class Reference
{
    public static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    public static double Encode(double v) => v <= 0.0031308 ? v * 12.92 : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;

    /// <param name="opaque">Straight-alpha result of the opaque content and clear color.</param>
    /// <param name="opaqueDepth">World depth of the opaque sample at each pixel; -infinity for none.</param>
    public static RgbaImage Compose(RgbaImage opaque, double[] opaqueDepth, Camera camera, IReadOnlyList<EffectInstance> effects)
    {
        var (width, height) = (opaque.Width, opaque.Height);
        var layer = new double[width * height * 4];
        var order = effects.OrderBy(e => camera.DepthOf(e.Position)).ThenBy(e => e.Id);
        foreach (var effect in order)
        {
            var visual = effect.Visual;
            var view = effect.Direction
                ?? visual.ViewAzimuths.ToList().FindIndex(a => Math.Abs(a - camera.AzimuthDegrees) < 1e-3);
            var image = visual.Image(view, effect.Orientation, effect.Frame);
            if (image.Pixels is not { } pixels)
            {
                continue;
            }

            var origin = camera.WorldToScreen(effect.Position, width, height);
            var depth = (double)camera.DepthOf(effect.Position);
            var scale = (double)camera.Zoom * effect.Scale;
            var radians = effect.YawDegrees * Math.PI / 180;
            var (sin, cos) = (Math.Sin(radians), Math.Cos(radians));
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var (dx, dy) = (x + 0.5 - origin.X, y + 0.5 - origin.Y);
                    var u = (int)Math.Floor((((cos * dx) - (sin * dy)) / scale) - image.OffsetX + 1e-9);
                    var v = (int)Math.Floor((((sin * dx) + (cos * dy)) / scale) - image.OffsetY + 1e-9);
                    var pixel = (y * width) + x;
                    if (u < 0 || v < 0 || u >= pixels.Width || v >= pixels.Height || depth <= opaqueDepth[pixel])
                    {
                        continue;
                    }

                    var (r, g, b, a) = pixels[u, v];
                    var alpha = a / 255.0 * effect.Opacity;
                    var at = pixel * 4;
                    layer[at] = (Linear(r / 255.0) * alpha) + (layer[at] * (1 - alpha));
                    layer[at + 1] = (Linear(g / 255.0) * alpha) + (layer[at + 1] * (1 - alpha));
                    layer[at + 2] = (Linear(b / 255.0) * alpha) + (layer[at + 2] * (1 - alpha));
                    layer[at + 3] = alpha + (layer[at + 3] * (1 - alpha));
                }
            }
        }

        var result = (byte[])opaque.Pixels.Clone();
        for (var at = 0; at < result.Length; at += 4)
        {
            if (layer[at + 3] == 0)
            {
                continue;
            }

            var rest = (1 - layer[at + 3]) * opaque.Pixels[at + 3] / 255.0;
            var alpha = layer[at + 3] + rest;
            for (var c = 0; c < 3; c++)
            {
                var linear = (layer[at + c] + (Linear(opaque.Pixels[at + c] / 255.0) * rest)) / alpha;
                result[at + c] = (byte)Math.Round(255 * Encode(linear));
            }

            result[at + 3] = (byte)Math.Round(255 * alpha);
        }

        return new RgbaImage(width, height, result);
    }

    /// <summary>
    /// Fails unless every channel is within <paramref name="levels"/>. Below a quarter alpha the
    /// straight color is unstable, so premultiplied linear contribution is compared instead.
    /// </summary>
    public static async Task Matches(RgbaImage expected, RgbaImage actual, int levels)
    {
        var (worstColor, worstAlpha, worstFaint) = (0, 0, 0.0);
        for (var at = 0; at < expected.Pixels.Length; at += 4)
        {
            var (e, a) = (expected.Pixels[at + 3], actual.Pixels[at + 3]);
            worstAlpha = Math.Max(worstAlpha, Math.Abs(e - a));
            for (var c = 0; c < 3; c++)
            {
                if (e >= 64)
                {
                    worstColor = Math.Max(worstColor, Math.Abs(expected.Pixels[at + c] - actual.Pixels[at + c]));
                }
                else
                {
                    var difference = (Linear(expected.Pixels[at + c] / 255.0) * e / 255) - (Linear(actual.Pixels[at + c] / 255.0) * a / 255);
                    worstFaint = Math.Max(worstFaint, Math.Abs(difference));
                }
            }
        }

        await Assert.That(worstAlpha).IsLessThanOrEqualTo(levels);
        await Assert.That(worstColor).IsLessThanOrEqualTo(levels);
        await Assert.That(worstFaint).IsLessThanOrEqualTo(2.0 / 255);
    }
}

/// <summary>A real device with one renderer over opaque packages and effect visuals.</summary>
internal sealed class EffectStage : IDisposable
{
    public EffectStage(int width, int height, IReadOnlyList<SpritePackage> packages, params EffectVisual[] effects)
    {
        Device = GraphicsDevice.Create(Gpu.Backend);
        Renderer = new SpriteRenderer(Device, packages, new RendererOptions { Effects = effects });
        Target = Renderer.CreateTarget(width, height);
        Frame = new FramePreparer(Renderer.Atlas, Renderer.Effects);
        Camera = Oracle.TopDown();
    }

    public Camera Camera { get; set; }

    public GraphicsDevice Device { get; }

    public SpriteRenderer Renderer { get; }

    public RenderTarget Target { get; }

    public FramePreparer Frame { get; }

    public FrameStats Stats { get; private set; }

    public RgbaImage Draw(IReadOnlyList<SpriteInstance> opaque, IReadOnlyList<EffectInstance> effects, Vector4 clear = default)
    {
        Frame.Begin(Camera, Target.Width, Target.Height);
        foreach (var instance in opaque)
        {
            Frame.Add(instance);
        }

        foreach (var effect in effects)
        {
            Frame.AddEffect(effect);
        }

        Frame.Complete();
        Stats = Renderer.Render(Target, Frame, clear);
        return Renderer.ReadPixels(Target);
    }

    /// <summary>World depth of the opaque sample per pixel, from each package's stored code.</summary>
    public double[] Depths(IReadOnlyList<SpriteInstance> opaque)
    {
        var depths = new double[Target.Width * Target.Height];
        Array.Fill(depths, double.NegativeInfinity);
        foreach (var instance in opaque)
        {
            var origin = Camera.WorldToScreen(instance.Position, Target.Width, Target.Height);
            for (var layer = 0; layer < instance.Package.Layers.Count; layer++)
            {
                var sprite = instance.Package.Sprite(instance.Frame, instance.Orientation, instance.Direction ?? 0, layer);
                for (var y = 0; y < Target.Height; y++)
                {
                    for (var x = 0; x < Target.Width; x++)
                    {
                        var u = (int)Math.Floor(((x + 0.5 - origin.X) / Camera.Zoom) - sprite.OffsetX);
                        var v = (int)Math.Floor(((y + 0.5 - origin.Y) / Camera.Zoom) - sprite.OffsetY);
                        if (!sprite.IsEmpty && u >= 0 && v >= 0 && u < sprite.Color!.Width && v < sprite.Color.Height && sprite.Color[u, v].A != 0)
                        {
                            var depth = Camera.DepthOf(instance.Position) + (double)instance.Package.Profile.DecodeDepth(sprite.DepthSample(u, v));
                            depths[(y * Target.Width) + x] = Math.Max(depths[(y * Target.Width) + x], depth);
                        }
                    }
                }
            }
        }

        return depths;
    }

    public RgbaImage Expected(IReadOnlyList<SpriteInstance> opaque, IReadOnlyList<EffectInstance> effects, Vector4 clear = default) =>
        Reference.Compose(Draw(opaque, [], clear), Depths(opaque), Camera, effects);

    public void Dispose()
    {
        Target.Dispose();
        Renderer.Dispose();
        Device.Dispose();
    }
}
