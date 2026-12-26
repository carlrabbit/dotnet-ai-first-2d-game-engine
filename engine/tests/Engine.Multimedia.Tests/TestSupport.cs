using System.Numerics;
using System.Text.Json;
using Engine.Multimedia;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

internal static class Fixtures
{
    public static string Root { get; } = Find();

    public static SpritePackage Load(string name) => SpritePackage.Load(Path.Combine(Root, "packages", name));

    private static string Find()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "fixtures");
            if (Directory.Exists(Path.Combine(candidate, "packages")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("test fixtures not found");
    }
}

internal sealed record TestPixel(byte R, byte G, byte B, int Q, int Material = 0);

internal sealed record TestLayer(string Id, int Priority, int OffsetX, int OffsetY, int Width, int Height, Func<int, int, TestPixel?> Pixel);

/// <summary>Writes a small analytic schema-3 package whose every byte is chosen by the test.</summary>
internal sealed class SyntheticPackage : IDisposable
{
    public SyntheticPackage(
        IReadOnlyList<TestLayer> layers,
        float depthMin = -4,
        float depthMax = 4,
        float elevation = 90,
        float azimuth = 0,
        float pixelsPerUnit = 8,
        string[]? materials = null)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("m054-package-").FullName;
        System.IO.Directory.CreateDirectory(Path.Combine(Directory, "color"));
        System.IO.Directory.CreateDirectory(Path.Combine(Directory, "depth"));
        var sprites = new List<object>();
        for (var i = 0; i < layers.Count; i++)
        {
            var layer = layers[i];
            var color = new byte[layer.Width * layer.Height * 4];
            var depth = new byte[color.Length];
            var recolor = new byte[color.Length];
            for (var y = 0; y < layer.Height; y++)
            {
                for (var x = 0; x < layer.Width; x++)
                {
                    if (layer.Pixel(x, y) is not { } pixel)
                    {
                        continue;
                    }

                    var at = ((y * layer.Width) + x) * 4;
                    (color[at], color[at + 1], color[at + 2], color[at + 3]) = (pixel.R, pixel.G, pixel.B, (byte)255);
                    (depth[at], depth[at + 1], depth[at + 3]) = ((byte)(pixel.Q / 256), (byte)(pixel.Q % 256), (byte)255);
                    (recolor[at + 2], recolor[at + 3]) = ((byte)pixel.Material, (byte)255);
                }
            }

            File.WriteAllBytes(Path.Combine(Directory, $"color/{i}.png"), PngCodec.Encode(new RgbaImage(layer.Width, layer.Height, color)));
            File.WriteAllBytes(Path.Combine(Directory, $"depth/{i}.png"), PngCodec.Encode(new RgbaImage(layer.Width, layer.Height, depth)));
            if (materials is not null)
            {
                System.IO.Directory.CreateDirectory(Path.Combine(Directory, "recolor"));
                File.WriteAllBytes(Path.Combine(Directory, $"recolor/{i}.png"), PngCodec.Encode(new RgbaImage(layer.Width, layer.Height, recolor)));
            }

            sprites.Add(new
            {
                layerId = layer.Id,
                frameIndex = 0,
                orientationIndex = 0,
                directionIndex = 0,
                colorPath = $"color/{i}.png",
                depthPath = $"depth/{i}.png",
                recolorPath = materials is null ? null : $"recolor/{i}.png",
                width = layer.Width,
                height = layer.Height,
                offset = new[] { layer.OffsetX, layer.OffsetY },
            });
        }

        var manifest = new
        {
            schemaVersion = 3,
            profile = new
            {
                projection = "orthographic",
                pixelsPerUnit,
                elevationDegrees = elevation,
                depthMin,
                depthMax,
                channels = new[] { "color", "depth" },
                ambient = 1,
                lightingSpace = "world",
                lights = Array.Empty<object>(),
            },
            target = new { kind = "asset" },
            durationSeconds = (double?)null,
            loop = false,
            events = Array.Empty<object>(),
            instances = new[] { new { id = "synthetic", compatibilitySets = Array.Empty<string>(), clip = (object?)null, sync = Array.Empty<object>() } },
            recolor = materials is null ? null : new { encoding = "rgb24", background = 0, materials = materials.Select((m, i) => new { id = i + 1, materialId = m }) },
            directions = new[] { new { index = 0, name = "v", azimuthDegrees = azimuth } },
            orientations = new[] { new { index = 0, name = "identity", rotationDegrees = new[] { 0, 0, 0 } } },
            frames = new[] { new { index = 0, timeSeconds = 0, durationSeconds = (double?)null } },
            layers = layers.Select(l => new { id = l.Id, instanceId = "synthetic", priority = l.Priority }),
            sprites,
        };
        File.WriteAllText(Path.Combine(Directory, "manifest.json"), JsonSerializer.Serialize(manifest));
    }

    public string Directory { get; }

    public SpritePackage Load() => SpritePackage.Load(Directory);

    public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);

    public static SpritePackage Build(params TestLayer[] layers)
    {
        using var package = new SyntheticPackage(layers);
        return package.Load();
    }

    public static SpritePackage Build(float depthMin, float depthMax, float elevation, params TestLayer[] layers)
    {
        using var package = new SyntheticPackage(layers, depthMin, depthMax, elevation);
        return package.Load();
    }

    /// <summary>The quantized value nearest to a depth, by the producer's published formula.</summary>
    public static int Q(float depth, float min = -4, float max = 4) =>
        (int)MathF.Floor(((depth - min) / (max - min) * 65535) + 0.5f);
}

/// <summary>Renders on a real GPU. ENGINE_GPU_BACKEND selects direct3d12 or vulkan.</summary>
internal static class Gpu
{
    public static string? Backend => Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND");

    public static RgbaImage Render(IReadOnlyList<SpriteInstance> instances, Camera camera, int width, int height)
    {
        using var device = GraphicsDevice.Create(Backend);
        using var renderer = new SpriteRenderer(device, [.. instances.Select(i => i.Package).Distinct()]);
        using var target = renderer.CreateTarget(width, height);
        renderer.Render(target, instances, camera);
        return renderer.ReadPixels(target);
    }
}

/// <summary>
/// An independent per-pixel oracle for unrotated, unscaled placement: nearest texel under each
/// target pixel center, greatest decoded depth wins, equal depth goes to priority, layer id,
/// instance id.
/// </summary>
internal static class Oracle
{
    public static RgbaImage Compose(
        IReadOnlyList<SpriteInstance> instances,
        Camera camera,
        int width,
        int height,
        Func<SpriteInstance, SpriteImage, int, int, (byte R, byte G, byte B)?>? recolor = null)
    {
        var candidates = instances.SelectMany(instance => Enumerable.Range(0, instance.Package.Layers.Count).Select(layer => (
                Instance: instance,
                Layer: instance.Package.Layers[layer],
                Sprite: instance.Package.Sprite(instance.Frame, instance.Orientation, instance.Direction ?? 0, layer),
                Origin: camera.WorldToScreen(instance.Position, width, height),
                Depth: camera.DepthOf(instance.Position))))
            .Where(c => !c.Sprite.IsEmpty)
            .OrderByDescending(c => c.Layer.Priority)
            .ThenBy(c => c.Layer.Id, StringComparer.Ordinal)
            .ThenBy(c => c.Instance.Id, StringComparer.Ordinal)
            .ToList();
        var pixels = new byte[width * height * 4];
        var best = new double[width * height];
        Array.Fill(best, double.NegativeInfinity);
        foreach (var c in candidates)
        {
            var profile = c.Instance.Package.Profile;
            var left = c.Origin.X + (c.Sprite.OffsetX * camera.Zoom);
            var top = c.Origin.Y + (c.Sprite.OffsetY * camera.Zoom);
            var image = c.Sprite.Color!;
            for (var y = Math.Max(0, (int)MathF.Floor(top)); y < Math.Min(height, top + (image.Height * camera.Zoom)); y++)
            {
                for (var x = Math.Max(0, (int)MathF.Floor(left)); x < Math.Min(width, left + (image.Width * camera.Zoom)); x++)
                {
                    var u = (int)Math.Floor((x + 0.5 - left) / camera.Zoom);
                    var v = (int)Math.Floor((y + 0.5 - top) / camera.Zoom);
                    if (u < 0 || v < 0 || u >= image.Width || v >= image.Height || image[u, v].A == 0)
                    {
                        continue;
                    }

                    var depth = c.Depth + (double)profile.DecodeDepth(c.Sprite.DepthSample(u, v));
                    if (depth > best[(y * width) + x])
                    {
                        best[(y * width) + x] = depth;
                        Buffer.BlockCopy(image.Pixels, ((v * image.Width) + u) * 4, pixels, ((y * width) + x) * 4, 4);
                        if (recolor?.Invoke(c.Instance, c.Sprite, u, v) is { } tinted)
                        {
                            var at = ((y * width) + x) * 4;
                            (pixels[at], pixels[at + 1], pixels[at + 2]) = tinted;
                        }
                    }
                }
            }
        }

        return new RgbaImage(width, height, pixels);
    }

    public static int Differences(RgbaImage expected, RgbaImage actual)
    {
        if (expected.Width != actual.Width || expected.Height != actual.Height)
        {
            throw new MultimediaException("test.size", "image sizes differ");
        }

        var count = 0;
        for (var i = 0; i < expected.Pixels.Length; i += 4)
        {
            if (!expected.Pixels.AsSpan(i, 4).SequenceEqual(actual.Pixels.AsSpan(i, 4)))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>Largest channel difference over all pixels.</summary>
    public static int Worst(RgbaImage expected, RgbaImage actual) =>
        expected.Pixels.Zip(actual.Pixels, (a, b) => Math.Abs(a - b)).Max();

    public static int Covered(RgbaImage image) => Enumerable.Range(0, image.Width * image.Height).Count(i => image.Pixels[(i * 4) + 3] != 0);

    /// <summary>Camera that maps world (0,0,0) to a whole target pixel.</summary>
    public static Camera TopDown(float zoom = 1, float pixelsPerUnit = 8, Vector3 target = default) =>
        new(0, 90, pixelsPerUnit) { Zoom = zoom, Target = target };
}
