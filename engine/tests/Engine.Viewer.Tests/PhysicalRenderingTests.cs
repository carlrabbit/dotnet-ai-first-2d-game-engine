using System.Numerics;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Simulation;

namespace Engine.Viewer.Tests;

/// <summary>
/// Native registration: what the existing renderer draws for one body must be where its physical occupancy is.
/// The oracle casts each pixel's view ray against the body's occupied cells, extruded over their elevation,
/// with its own transform. ENGINE_GPU_BACKEND selects direct3d12 or vulkan.
/// </summary>
[NotInParallel("native")]
public sealed class PhysicalRenderingTests
{
    private const int Size = 192;

    private static string? Backend => Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND");

    [Test]
    [Arguments("barricade", "standing", 0f)]
    [Arguments("barricade", "standing", 37f)]
    [Arguments("barricade", "standing", 90f)]
    [Arguments("barricade", "standing", 123f)]
    [Arguments("barricade", "standing", 281.5f)]
    [Arguments("gate", "closed", 45f)]
    [Arguments("gate", "open", 0f)]
    [Arguments("gate", "open", 200f)]
    public async Task OverheadFreeYawRendersOnThePhysicalFootprint(string definition, string state, float yaw)
    {
        var scene = PhysicalScene.Load(PhysicalScene.FindFixtures(), "top");

        var (matched, mirrored, covered) = Compare(scene, definition, state, yaw, elevation: 90);

        await Assert.That(covered).IsGreaterThan(300);
        await Assert.That(matched).IsEqualTo(0);

        // The oracle discriminates: the opposite yaw sense does not explain the image.
        if (yaw % 180 != 0)
        {
            await Assert.That(mirrored).IsGreaterThan(200);
        }
    }

    [Test]
    [Arguments(0f)]
    [Arguments(45f)]
    [Arguments(90f)]
    [Arguments(225f)]
    [Arguments(315f)]
    public async Task ObliqueAuthoredDirectionsAgreeWithThePhysicalPrisms(float yaw)
    {
        var scene = PhysicalScene.Load(PhysicalScene.FindFixtures(), "iso");

        var (matched, mirrored, covered) = Compare(scene, "barricade", "standing", yaw, elevation: 35);

        await Assert.That(covered).IsGreaterThan(300);
        await Assert.That(matched).IsEqualTo(0);
        if (yaw % 180 != 0)
        {
            await Assert.That(mirrored).IsGreaterThan(200);
        }
    }

    [Test]
    public async Task TheYardRendersEveryBodyWhereItWasPlaced()
    {
        foreach (var name in (string[])["yard-overhead", "yard-oblique"])
        {
            var demo = PhysicalScene.Demo(name, PhysicalScene.FindFixtures());
            var image = Render(demo.Instances(0), demo.Camera, 640, 480);
            var instances = demo.Instances(0);
            await Assert.That(instances.Count).IsEqualTo(6);
            foreach (var instance in instances)
            {
                // Each origin lies on or beside its own geometry.
                var screen = demo.Camera.WorldToScreen(instance.Position, 640, 480);
                var near = 0;
                for (var y = (int)screen.Y - 60; y < screen.Y + 60; y++)
                {
                    for (var x = (int)screen.X - 60; x < screen.X + 60; x++)
                    {
                        near += x is >= 0 and < 640 && y is >= 0 and < 480 && image[x, y].A != 0 ? 1 : 0;
                    }
                }

                await Assert.That(near).IsGreaterThan(200);
            }

            Save($"{name}", image);
        }
    }

    /// <summary>A change of the authoritative state changes what is drawn, with no other copy to update.</summary>
    [Test]
    public async Task OpeningTheGateChangesTheRenderedGeometry()
    {
        var scene = PhysicalScene.Load(PhysicalScene.FindFixtures(), "top");
        var body = new SpatialBody(default, new Yaw(0), scene.Catalog.Id("gate"), scene.Catalog.State("gate", "closed"));
        await Assert.That(scene.TryPlace(in body, out var gate)).IsTrue();
        var camera = new Camera(0, 90, 40);
        var closed = Render(scene.Instances(camera), camera, Size, Size);

        var open = Operation.Define<SpatialBody, WriteStatus>(
            "open", AccessSet.Of(Access.Write(scene.Bodies)), (context, value) => context.Write(scene.Bodies).Set(gate, value));
        await Assert.That(scene.World.Execute(open, body with { State = scene.Catalog.State("gate", "open") })).IsEqualTo(WriteStatus.Committed);
        var opened = Render(scene.Instances(camera), camera, Size, Size);

        await Assert.That(closed.Pixels.AsSpan().SequenceEqual(opened.Pixels)).IsFalse();
        Save("gate-closed-open", closed, opened);
    }

    private static (int Mismatched, int Mirrored, int Covered) Compare(PhysicalScene scene, string definition, string state, float yaw, float elevation)
    {
        // Far from the world origin, so that the host's camera-relative conversion is exercised.
        var position = new WorldPosition(50_000_000, 0, -70_000_000);
        var body = new SpatialBody(position, new Yaw(yaw), scene.Catalog.Id(definition), scene.Catalog.State(definition, state));
        if (!scene.TryPlace(in body, out _))
        {
            throw new InvalidOperationException("the body could not be placed");
        }

        var camera = new Camera(0, elevation, 40) { Target = new Vector3(0, elevation == 90 ? 0 : 0.5f, 0) };
        var image = Render(scene.Instances(camera, position), camera, Size, Size);
        Save($"{definition}-{state}-{elevation}-{yaw}", image);
        var geometry = scene.Catalog.Definitions[body.Definition.Value - 1].States[body.State].Geometry[0];
        return (Mismatches(image, camera, geometry, yaw), Mismatches(image, camera, geometry, -yaw), Enumerable.Range(0, Size * Size).Count(i => image.Pixels[(i * 4) + 3] != 0));
    }

    /// <summary>Pixels away from predicted silhouette edges (3x3 agreement) whose coverage differs.</summary>
    private static int Mismatches(RgbaImage image, Camera camera, RoleGeometry geometry, float yaw)
    {
        var mask = geometry.Mask!;
        var (sin, cos) = Math.SinCos(yaw * Math.PI / 180);
        var toward = camera.Basis.TowardCamera;
        var predicted = new bool[Size, Size];
        for (var py = 0; py < Size; py++)
        {
            for (var px = 0; px < Size; px++)
            {
                var point = camera.ScreenToViewPlane(new Vector2(px + 0.5f, py + 0.5f), Size, Size);

                // Into the body's frame: the inverse of x' = x cos + z sin, z' = z cos - x sin.
                var (ox, oy, oz) = ((point.X * cos) - (point.Z * sin), (double)point.Y, (point.X * sin) + (point.Z * cos));
                var (dx, dy, dz) = ((toward.X * cos) - (toward.Z * sin), (double)toward.Y, (toward.X * sin) + (toward.Z * cos));
                for (var row = 0; row < mask.Height && !predicted[px, py]; row++)
                {
                    for (var column = 0; column < mask.Width && !predicted[px, py]; column++)
                    {
                        if (!mask.IsSet(column, row))
                        {
                            continue;
                        }

                        var x = (mask.OffsetX + column) * mask.CellSizeMeters;
                        var z = (mask.OffsetZ + row) * mask.CellSizeMeters;
                        double near = double.NegativeInfinity, far = double.PositiveInfinity;
                        predicted[px, py] =
                            Slab(ox, dx, x, x + mask.CellSizeMeters, ref near, ref far) &&
                            Slab(oy, dy, geometry.Elevation.Min, geometry.Elevation.Max, ref near, ref far) &&
                            Slab(oz, dz, z, z + mask.CellSizeMeters, ref near, ref far);
                    }
                }
            }
        }

        var mismatched = 0;
        for (var py = 1; py < Size - 1; py++)
        {
            for (var px = 1; px < Size - 1; px++)
            {
                var uniform = true;
                for (var y = py - 1; y <= py + 1; y++)
                {
                    for (var x = px - 1; x <= px + 1; x++)
                    {
                        uniform &= predicted[x, y] == predicted[px, py];
                    }
                }

                mismatched += uniform && predicted[px, py] != (image[px, py].A != 0) ? 1 : 0;
            }
        }

        return mismatched;

        static bool Slab(double origin, double direction, double min, double max, ref double near, ref double far)
        {
            if (Math.Abs(direction) < 1e-9)
            {
                return origin >= min && origin <= max;
            }

            var a = (min - origin) / direction;
            var b = (max - origin) / direction;
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
            return near <= far;
        }
    }

    private static RgbaImage Render(IReadOnlyList<SpriteInstance> instances, Camera camera, int width, int height)
    {
        using var device = GraphicsDevice.Create(Backend);
        using var renderer = new SpriteRenderer(device, [.. instances.Select(i => i.Package).Distinct()]);
        using var target = renderer.CreateTarget(width, height);
        renderer.Render(target, instances, camera);
        return renderer.ReadPixels(target);
    }

    /// <summary>Evidence images go to ignored outputs.</summary>
    private static void Save(string name, params RgbaImage[] frames)
    {
        var at = new DirectoryInfo(PhysicalScene.FindFixtures());
        while (at is not null && !File.Exists(Path.Combine(at.FullName, "Engine.slnx")))
        {
            at = at.Parent;
        }

        var directory = Path.Combine(at!.Parent!.FullName, "artifacts", "greenfield", "m059", "frames", Backend ?? "default");
        var width = frames.Sum(f => f.Width);
        var pixels = new byte[width * frames[0].Height * 4];
        var offset = 0;
        foreach (var frame in frames)
        {
            for (var y = 0; y < frame.Height; y++)
            {
                Buffer.BlockCopy(frame.Pixels, y * frame.Width * 4, pixels, ((y * width) + offset) * 4, frame.Width * 4);
            }

            offset += frame.Width;
        }

        FrameCapture.Save(new RgbaImage(width, frames[0].Height, pixels), Path.Combine(directory, name + ".png"));
    }
}
