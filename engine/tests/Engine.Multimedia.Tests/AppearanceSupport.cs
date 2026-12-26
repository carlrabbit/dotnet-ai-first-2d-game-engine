using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Multimedia.Appearance;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;

namespace Engine.Multimedia.Tests;

/// <summary>The committed M055 packages, loaded once: packages are immutable.</summary>
internal static class Packages
{
    private static readonly Dictionary<string, SpritePackage> Loaded = new(StringComparer.Ordinal);

    public static SpritePackage Get(string name)
    {
        lock (Loaded)
        {
            return Loaded.TryGetValue(name, out var package) ? package : Loaded[name] = Fixtures.Load(name);
        }
    }

    /// <summary>A private copy of a committed package with an edited manifest.</summary>
    public static SpritePackage Edited(string name, Action<JsonObject> edit)
    {
        var source = Path.Combine(Fixtures.Root, "packages", name);
        var directory = Directory.CreateTempSubdirectory("m055-edited-").FullName;
        try
        {
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(directory, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            var path = Path.Combine(directory, "manifest.json");
            var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            edit(manifest);
            File.WriteAllText(path, manifest.ToJsonString());
            return SpritePackage.Load(directory);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static void SetSets(JsonObject manifest, params string[] sets) =>
        manifest["instances"]![0]!["compatibilitySets"] = new JsonArray([.. sets.Select(s => (JsonNode)s)]);
}

internal static class Wardrobe
{
    public const string Swing = "swing";

    public static AppearanceComponent One(string component, string variant, SpritePackage package, string motion = Swing) =>
        new(component, [new AppearanceVariant(variant, [new AppearanceClip(motion, package)])]);

    public static AppearanceVariant Variant(string name, SpritePackage package, string motion = Swing) =>
        new(name, [new AppearanceClip(motion, package)]);

    /// <summary>Body, two clothing variants and equipment, produced independently.</summary>
    public static AppearanceDefinition Adult() => AppearanceDefinition.Prepare("adult",
    [
        One("body", "plain", Packages.Get("layer_body")),
        new AppearanceComponent("clothing",
        [
            Variant("green", Packages.Get("layer_clothing")),
            Variant("dyed", Packages.Get("layer_clothing_dyed")),
        ]) { NoneWeight = 0.5f },
        new AppearanceComponent("equipment", [Variant("pack", Packages.Get("layer_equipment"))]) { NoneWeight = 1 },
    ]);

    public static AppearanceDefinition Single(string name) =>
        AppearanceDefinition.Prepare(name, [One("object", "only", Packages.Get(name), "clip")]);

    public static AppearanceInstance Spawn(AppearanceDefinition definition, string id, double now = 0, params int[] variants) =>
        new(id, definition, variants.Length > 0 ? variants : new int[definition.ComponentCount], 0, now);
}

/// <summary>A real device with one atlas over the given packages.</summary>
internal sealed class Stage : IDisposable
{
    private readonly GraphicsDevice _device;

    public Stage(Camera camera, int width, int height, params SpritePackage[] packages)
    {
        _device = GraphicsDevice.Create(Gpu.Backend);
        Renderer = new SpriteRenderer(_device, packages);
        Target = Renderer.CreateTarget(width, height);
        Preparer = new FramePreparer(Renderer.Atlas);
        Camera = camera;
    }

    public Camera Camera { get; set; }

    public SpriteRenderer Renderer { get; }

    public RenderTarget Target { get; }

    public FramePreparer Preparer { get; }

    public int LiveResources => _device.LiveResources;

    public FrameStats LastStats { get; private set; }

    public RgbaImage Draw(double now, params AppearanceInstance[] characters) => Draw(now, null, characters);

    public RgbaImage Draw(double now, PaletteSet? palettes, params AppearanceInstance[] characters)
    {
        Preparer.Begin(Camera, Target.Width, Target.Height, palettes);
        foreach (var character in characters)
        {
            character.AddTo(Preparer, now);
        }

        Preparer.Complete();
        LastStats = Renderer.Render(Target, Preparer);
        return Renderer.ReadPixels(Target);
    }

    public void Dispose()
    {
        Target.Dispose();
        Renderer.Dispose();
        _device.Dispose();
    }
}
