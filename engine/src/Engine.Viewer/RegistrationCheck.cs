using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;

namespace Engine.Viewer;

/// <summary>One view of a manifest: viewport, zoom and the camera target in metres.</summary>
public readonly record struct RegistrationView(int Width, int Height, float Zoom, Vector3 Target);

/// <summary>
/// How a native frame differs from the reference composition. <see cref="Holes"/> and <see cref="Excess"/>
/// are coverage differences, <see cref="Color"/> pixels covered by both with another color, and
/// <see cref="Depth"/> the subset of those that show a candidate more than 10 cm behind the reference winner.
/// </summary>
public readonly record struct RegistrationResult(
    RegistrationView View, int Covered, int Holes, int Excess, int Color, int Depth, bool OnBoundary);

/// <summary>
/// The reference for produced registration: every package origin is projected in double precision with the
/// profile's basis, rounded to a whole production pixel, and composed by physical depth; the camera then
/// samples that composition at pixel centres. It is independent of the renderer's single precision path.
/// </summary>
public sealed class RegistrationReference
{
    /// <summary>Half width, in production pixels, within which a sample counts as lying on a texel boundary.</summary>
    private const double Boundary = 1e-3;

    private const double DepthTolerance = 0.1;

    private readonly List<Entry> _entries = [];
    private readonly double[] _right;
    private readonly double[] _up;
    private readonly double[] _toward;
    private readonly double _pixelsPerUnit;

    public RegistrationReference(TerrainScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var azimuth = scene.View.AzimuthDegrees * Math.PI / 180;
        var elevation = scene.View.ElevationDegrees * Math.PI / 180;
        _pixelsPerUnit = scene.View.PixelsPerUnit;
        _toward = [Math.Sin(azimuth) * Math.Cos(elevation), Math.Sin(elevation), Math.Cos(azimuth) * Math.Cos(elevation)];
        _right = [Math.Cos(azimuth), 0, -Math.Sin(azimuth)];
        _up =
        [
            (_toward[1] * _right[2]) - (_toward[2] * _right[1]),
            (_toward[2] * _right[0]) - (_toward[0] * _right[2]),
            (_toward[0] * _right[1]) - (_toward[1] * _right[0]),
        ];

        var byDirectory = new Dictionary<int, SpritePackage>();
        foreach (var placement in scene.Content.Placements)
        {
            if (!byDirectory.TryGetValue(placement.Definition, out var package))
            {
                var directory = scene.Content.PackageDirectory(placement.Definition, scene.Profile);
                package = SpritePackage.Load(directory);
                byDirectory.Add(placement.Definition, package);
            }

            var sprite = ViewFacing.Sprite(placement.Id, package, TerrainScene.Metres(placement.Position), placement.Yaw, scene.View);
            var direction = sprite.Direction ?? 0;
            var (x, y, z) = (placement.Position.X / 100.0, placement.Position.Y / 100.0, placement.Position.Z / 100.0);
            var px = Dot(_right, x, y, z) * _pixelsPerUnit;
            var py = -Dot(_up, x, y, z) * _pixelsPerUnit;
            OffLattice += Math.Abs(px - Math.Round(px)) > Boundary || Math.Abs(py - Math.Round(py)) > Boundary ? 1 : 0;
            var first = package.IndexOf(0, 0, direction, 0);
            for (var layer = 0; layer < package.Layers.Count; layer++)
            {
                var image = package.Sprites[first + layer];
                if (image.Color is not null)
                {
                    _entries.Add(new Entry(
                        image,
                        package.Profile,
                        (int)Math.Floor(px + 0.5) + image.OffsetX,
                        (int)Math.Floor(py + 0.5) + image.OffsetY,
                        Dot(_toward, x, y, z),
                        package.Layers[layer].Priority,
                        package.Layers[layer].Id,
                        placement.Id));
                }
            }
        }

        // Equal depths keep the first drawn, in the renderer's published tie order.
        _entries.Sort(static (a, b) => a.Priority != b.Priority ? b.Priority.CompareTo(a.Priority)
            : string.CompareOrdinal(a.Layer, b.Layer) is var layer && layer != 0 ? layer : string.CompareOrdinal(a.Id, b.Id));
    }

    /// <summary>Placements whose origin does not fall on a whole production pixel; they are rounded here.</summary>
    public int OffLattice { get; }

    /// <summary>
    /// Compares a frame cleared to transparent. Where samples lie on a texel boundary either neighbour is a
    /// correct choice, but one choice for the whole frame: the best of the four consistent ones is reported.
    /// </summary>
    public RegistrationResult Compare(RgbaImage frame, RegistrationView view)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var targetX = Dot(_right, view.Target.X, view.Target.Y, view.Target.Z) * _pixelsPerUnit;
        var targetY = -Dot(_up, view.Target.X, view.Target.Y, view.Target.Z) * _pixelsPerUnit;
        var onBoundary = Near(0.5, view.Width, view.Zoom, targetX) || Near(0.5, view.Height, view.Zoom, targetY);
        RegistrationResult? best = null;
        foreach (var (bx, by) in onBoundary ? [(-1, -1), (-1, 1), (1, -1), (1, 1)] : new (int, int)[] { (0, 0) })
        {
            var result = Compare(frame, view, targetX + (bx * Boundary), targetY + (by * Boundary), onBoundary);
            if (best is not { } held || Total(result) < Total(held))
            {
                best = result;
            }
        }

        return best!.Value;

        static int Total(RegistrationResult r) => r.Holes + r.Excess + r.Color;

        static bool Near(double half, int size, float zoom, double target)
        {
            for (var i = 0; i < size; i++)
            {
                var s = ((i + half - (size * 0.5)) / zoom) + target;
                if (Math.Abs(s - Math.Round(s)) < Boundary)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private RegistrationResult Compare(RgbaImage frame, RegistrationView view, double targetX, double targetY, bool onBoundary)
    {
        var (width, height, zoom) = (view.Width, view.Height, (double)view.Zoom);
        var depth = new double[width * height];
        var winner = new int[width * height];
        Array.Fill(depth, double.NegativeInfinity);
        Array.Fill(winner, -1);
        var color = new uint[width * height];
        for (var e = 0; e < _entries.Count; e++)
        {
            var entry = _entries[e];
            var image = entry.Image.Color!;
            var (x0, x1) = Span(entry.Left, image.Width, targetX, width, zoom);
            var (y0, y1) = Span(entry.Top, image.Height, targetY, height, zoom);
            for (var y = y0; y < y1; y++)
            {
                var v = (int)Math.Floor(((y + 0.5 - (height * 0.5)) / zoom) + targetY - entry.Top);
                if ((uint)v >= (uint)image.Height)
                {
                    continue;
                }

                for (var x = x0; x < x1; x++)
                {
                    var u = (int)Math.Floor(((x + 0.5 - (width * 0.5)) / zoom) + targetX - entry.Left);
                    if ((uint)u >= (uint)image.Width || image.Pixels[(((v * image.Width) + u) * 4) + 3] == 0)
                    {
                        continue;
                    }

                    var at = (y * width) + x;
                    var d = entry.Depth + entry.Profile.DecodeDepth(entry.Image.DepthSample(u, v));
                    if (d > depth[at])
                    {
                        depth[at] = d;
                        winner[at] = e;
                        color[at] = Rgb(image.Pixels, ((v * image.Width) + u) * 4);
                    }
                }
            }
        }

        int covered = 0, holes = 0, excess = 0, other = 0, behind = 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = (y * width) + x;
                var drawn = frame.Pixels[(at * 4) + 3] != 0;
                var expected = winner[at] >= 0;
                covered += expected ? 1 : 0;
                holes += expected && !drawn ? 1 : 0;
                excess += !expected && drawn ? 1 : 0;
                if (expected && drawn && Rgb(frame.Pixels, at * 4) != color[at])
                {
                    other++;
                    behind += ShowsBehind(x, y, Rgb(frame.Pixels, at * 4), depth[at]) ? 1 : 0;
                }
            }
        }

        return new RegistrationResult(view, covered, holes, excess, other, behind, onBoundary);

        // Whether the drawn color belongs only to candidates well behind the winner.
        bool ShowsBehind(int x, int y, uint drawn, double nearest)
        {
            var found = false;
            foreach (var entry in _entries)
            {
                var image = entry.Image.Color!;
                var u = (int)Math.Floor(((x + 0.5 - (width * 0.5)) / zoom) + targetX - entry.Left);
                var v = (int)Math.Floor(((y + 0.5 - (height * 0.5)) / zoom) + targetY - entry.Top);
                if ((uint)u < (uint)image.Width && (uint)v < (uint)image.Height && image.Pixels[(((v * image.Width) + u) * 4) + 3] != 0
                    && Rgb(image.Pixels, ((v * image.Width) + u) * 4) == drawn)
                {
                    if (nearest - (entry.Depth + entry.Profile.DecodeDepth(entry.Image.DepthSample(u, v))) <= DepthTolerance)
                    {
                        return false;
                    }

                    found = true;
                }
            }

            return found;
        }
    }

    private static (int From, int To) Span(int origin, int size, double target, int viewport, double zoom)
    {
        var from = (int)Math.Floor(((origin - target) * zoom) + (viewport * 0.5)) - 1;
        var to = (int)Math.Ceiling(((origin + size - target) * zoom) + (viewport * 0.5)) + 1;
        return (Math.Clamp(from, 0, viewport), Math.Clamp(to, 0, viewport));
    }

    private static uint Rgb(byte[] pixels, int at) => (uint)((pixels[at] << 16) | (pixels[at + 1] << 8) | pixels[at + 2]);

    private static double Dot(double[] axis, double x, double y, double z) => (axis[0] * x) + (axis[1] * y) + (axis[2] * z);

    private sealed record Entry(SpriteImage Image, PackageProfile Profile, int Left, int Top, double Depth, int Priority, string Layer, string Id);
}
