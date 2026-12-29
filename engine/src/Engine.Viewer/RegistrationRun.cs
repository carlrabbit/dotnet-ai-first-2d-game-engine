using System.Numerics;
using Engine.Multimedia.Rendering;

namespace Engine.Viewer;

/// <summary>Totals of one registration run and its per-view results.</summary>
public sealed record RegistrationReport(
    string Backend,
    int Placements,
    int OffLattice,
    int Views,
    long Covered,
    long Holes,
    long Excess,
    long Color,
    long Unexplained,
    long Ineligible,
    int CullingDifferences,
    IReadOnlyList<object> Results);

/// <summary>
/// Renders a manifest over a fixed set of pans, viewports and zooms and compares each frame with the
/// reference composition, and each culled frame with the unculled one.
/// </summary>
public static class RegistrationRun
{
    public static IEnumerable<RegistrationView> Views(Vector3 centre)
    {
        (int, int)[] viewports = [(640, 480), (641, 481), (640, 481), (1281, 721)];
        float[] zooms = [1, 2, 3, 1.3f, 0.7f];
        Vector3[] pans =
        [
            Vector3.Zero, new(0.5f, 0, 0), new(-3.5f, 0.5f, 2), new(0.013f, 0, -0.027f), new(1.2345f, 0, 0.6789f), new(-7.77f, 0, -5.31f),
        ];
        foreach (var (width, height) in viewports)
        {
            foreach (var zoom in zooms)
            {
                foreach (var pan in pans)
                {
                    yield return new RegistrationView(width, height, zoom, centre + pan);
                }
            }
        }
    }

    public static RegistrationReport Run(string manifestPath, string profile, string? backend, string? output)
    {
        var scene = TerrainScene.Load(manifestPath, profile);
        var reference = new RegistrationReference(scene);
        var low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var placement in scene.Content.Placements)
        {
            var at = TerrainScene.Metres(placement.Position);
            (low, high) = (Vector3.Min(low, at), Vector3.Max(high, at));
        }

        // A whole metre, so that the first pans keep the target on the authored lattice.
        var centre = scene.Content.Placements.Count == 0
            ? Vector3.Zero
            : new Vector3(MathF.Round((low.X + high.X) / 2), 0, MathF.Round((low.Z + high.Z) / 2));
        using var device = GraphicsDevice.Create(backend);
        using var renderer = new SpriteRenderer(device, scene.Packages);
        var frame = new FramePreparer(renderer.Atlas);
        var targets = new Dictionary<(int, int), RenderTarget>();
        var results = new List<RegistrationResult>();
        var culling = 0;
        var saved = false;
        try
        {
            foreach (var view in Views(centre))
            {
                if (!targets.TryGetValue((view.Width, view.Height), out var target))
                {
                    targets.Add((view.Width, view.Height), target = renderer.CreateTarget(view.Width, view.Height));
                }

                var camera = scene.View with { Target = view.Target, Zoom = view.Zoom };
                frame.Begin(camera, view.Width, view.Height);
                scene.Field.AddAllTo(frame);
                frame.Complete();
                renderer.Render(target, frame, Vector4.Zero);
                var unculled = renderer.ReadPixels(target);

                frame.Begin(camera, view.Width, view.Height);
                scene.Field.AddTo(frame);
                frame.Complete();
                renderer.Render(target, frame, Vector4.Zero);
                var image = renderer.ReadPixels(target);
                culling += unculled.Pixels.AsSpan().SequenceEqual(image.Pixels) ? 0 : 1;

                var result = reference.Compare(image, view);
                results.Add(result);
                if (output is not null && (!saved || (result.Holes > 0 && results.Count(r => r.Holes > 0) <= 3)))
                {
                    FrameCapture.Save(image, Path.Combine(output, $"view_{results.Count - 1:D3}.png"));
                    saved = true;
                }
            }
        }
        finally
        {
            foreach (var target in targets.Values)
            {
                target.Dispose();
            }
        }

        return new RegistrationReport(
            device.Diagnostics.ToString() ?? string.Empty,
            scene.Content.Placements.Count,
            reference.OffLattice,
            results.Count,
            results.Sum(r => (long)r.Covered),
            results.Sum(r => (long)r.Holes),
            results.Sum(r => (long)r.Excess),
            results.Sum(r => (long)r.Color),
            results.Sum(r => (long)r.Unexplained),
            results.Sum(r => (long)r.Ineligible),
            culling,
            [.. results.Select((r, i) => (object)new
            {
                index = i,
                r.View.Width,
                r.View.Height,
                r.View.Zoom,
                target = new[] { r.View.Target.X, r.View.Target.Y, r.View.Target.Z },
                r.OnBoundary,
                r.Covered,
                r.Holes,
                r.Excess,
                r.Color,
                r.Unexplained,
                r.Ineligible,
            })]);
    }
}
