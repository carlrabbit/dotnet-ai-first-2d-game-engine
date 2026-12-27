using System.Numerics;
using Engine.Multimedia.Rendering;
using Engine.Navigation;
using Engine.Simulation;

namespace Engine.Viewer.Tests;

/// <summary>The fixture walker's journey as the simulation commits it. No GPU.</summary>
public sealed class NavigationJourneyTests
{
    internal static List<(WorldPosition Position, Yaw Facing, string Context)> Journey(NavigationDemo demo)
    {
        var poses = new List<(WorldPosition, Yaw, string)> { demo.Pose };
        for (var i = 0; i < 200 && demo.Status != MovementStatus.Arrived; i++)
        {
            demo.Advance(SimulationDuration.FromMilliseconds(200));
            poses.Add(demo.Pose);
        }

        return poses;
    }

    [Test]
    [Arguments("top")]
    [Arguments("iso")]
    public async Task TheWalkerGoesAroundTheRockAndClimbsOntoThePlateau(string profile)
    {
        var demo = NavigationDemo.Load(TerrainDemo.FindFixtures(), profile);
        var poses = Journey(demo);

        await Assert.That(demo.Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(poses[^1].Position).IsEqualTo(new WorldPosition(NavigationDemo.Goal.X, 100, NavigationDemo.Goal.Z));
        await Assert.That(string.Join(">", poses.Select(p => p.Context).Distinct())).IsEqualTo("ground>upper");

        // The rock's restriction is x -250..-150, z -150..-50, and the straight line to the stairs crosses it.
        var closest = double.MaxValue;
        for (var i = 1; i < poses.Count; i++)
        {
            var (a, b) = (poses[i - 1].Position, poses[i].Position);
            if (poses[i].Context != "ground" || poses[i - 1].Context != "ground")
            {
                continue;
            }

            for (var t = 0.0; t <= 1; t += 0.02)
            {
                double x = a.X + ((b.X - a.X) * t), z = a.Z + ((b.Z - a.Z) * t);
                double dx = Math.Max(0, Math.Max(-250 - x, x + 150)), dz = Math.Max(0, Math.Max(-150 - z, z + 50));
                closest = Math.Min(closest, Math.Sqrt((dx * dx) + (dz * dz)));
            }
        }

        // Sampled between poses a fifth of a second apart, which may cut a rounded corner by a little.
        await Assert.That(closest).IsBetween(NavigationDemo.Radius - 3, NavigationDemo.Radius + 15);

        // Never faster than 150 cm/s, apart from the one authored transition.
        var jumps = poses.Zip(poses.Skip(1)).Count(p => Math.Sqrt(
            Math.Pow(p.Second.Position.X - p.First.Position.X, 2) + Math.Pow(p.Second.Position.Z - p.First.Position.Z, 2)) > 31);
        await Assert.That(jumps).IsEqualTo(1);
    }
}

/// <summary>
/// The same journey on screen, judged by the terrain oracle. ENGINE_GPU_BACKEND selects direct3d12 or vulkan.
/// </summary>
[NotInParallel("native")]
public sealed class NavigationRenderingTests
{
    private const int Width = 640;
    private const int Height = 480;

    [Test]
    [Arguments("top")]
    [Arguments("iso")]
    public async Task CommittedPosesRegisterAndOccludeThroughTheWholeJourney(string profile)
    {
        var demo = NavigationDemo.Load(TerrainDemo.FindFixtures(), profile);
        var camera = demo.Scene.View with { Target = new Vector3(-0.5f, 0, -0.5f), Zoom = 1.3f };
        using var device = GraphicsDevice.Create(Environment.GetEnvironmentVariable("ENGINE_GPU_BACKEND"));
        using var renderer = new SpriteRenderer(device, demo.Packages);
        using var target = renderer.CreateTarget(Width, Height);
        var frame = new FramePreparer(renderer.Atlas);
        var terrain = demo.Scene.Content.Placements
            .Select(p => (demo.Scene.Content.Definitions[p.Definition].Id, p.Position, p.Yaw)).ToArray();

        var poses = NavigationJourneyTests.Journey(demo);
        var transition = poses.FindIndex(p => p.Context == "upper");
        foreach (var step in (int[])[0, poses.Count / 5, poses.Count * 2 / 5, transition - 1, transition, poses.Count - 1])
        {
            var pose = poses[step];
            frame.Begin(camera, Width, Height);
            demo.Scene.Field.AddTo(frame);
            frame.Add(demo.Sprite(pose, camera));
            frame.Complete();
            renderer.Render(target, frame);
            var image = renderer.ReadPixels(target);
            TerrainRenderingTests.Save("m064", $"{profile}-journey-{step:00}", [image]);

            var expected = TerrainRenderingTests.Trace([.. terrain, ("walker", pose.Position, pose.Facing)], camera);
            var (mismatched, compared, cloth) = TerrainRenderingTests.Compare(image, expected);
            await Assert.That(mismatched).IsEqualTo(0);
            await Assert.That(compared).IsGreaterThan(100_000);
            await Assert.That(cloth).IsGreaterThan(50);
        }
    }
}
