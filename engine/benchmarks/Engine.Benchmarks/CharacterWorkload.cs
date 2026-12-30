using System.Numerics;
using Engine.Multimedia.Appearance;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using Engine.Viewer;

namespace Engine.Benchmarks;

/// <summary>
/// Composed characters over the committed packages, with independent phases. "layered" is three
/// independently produced components; "tinted" is one recolorable three-partition figure with a
/// palette per group; "interaction" is actor and cabinet pairs on shared timelines.
/// </summary>
public sealed class CharacterWorkload
{
    private const string Pull = "cupboard.pull.v1";
    private readonly MaterialHandle[] _materials = [];
    private readonly SharedTimeline[] _timelines = [.. Enumerable.Range(0, 31).Select(i => new SharedTimeline(-i * 0.07))];

    private CharacterWorkload(string kind, Camera camera, SpritePackage[] packages, AppearanceInstance[] characters)
    {
        Kind = kind;
        Camera = camera;
        Packages = packages;
        Characters = characters;
        Atlas = AtlasLayout.Pack(packages);
        Frame = new FramePreparer(Atlas);
        Palettes = new PaletteSet(Atlas.Materials, 17);
        for (var i = 0; i < 16; i++)
        {
            Palettes.Add();
        }

        _materials = [.. Atlas.Materials.Identities.Select(Atlas.Materials.Resolve)];
        for (var i = 0; i < characters.Length; i++)
        {
            if (kind == "tinted")
            {
                characters[i].Palette = 1 + (i % 16);
            }
        }

        ChangePalettes(0);
        Join(0);
    }

    public string Kind { get; }

    public Camera Camera { get; }

    public SpritePackage[] Packages { get; }

    public AppearanceInstance[] Characters { get; }

    public AtlasLayout Atlas { get; }

    public FramePreparer Frame { get; }

    public PaletteSet Palettes { get; }

    public static CharacterWorkload Create(string kind, int count)
    {
        var root = DemoScenes.FindPackages();
        SpritePackage Load(string name) => SpritePackage.Load(Path.Combine(root, name));
        static AppearanceComponent One(string name, params (string Variant, SpritePackage Package)[] variants) =>
            new(name, [.. variants.Select(v => new AppearanceVariant(v.Variant, [new AppearanceClip("clip", v.Package)]))]);

        var side = (int)Math.Ceiling(Math.Sqrt(count));
        AppearanceInstance Spawn(AppearanceDefinition definition, int i, float spacing)
        {
            var character = new AppearanceInstance($"c{i:D5}", definition, new int[definition.ComponentCount], 0, -(i % 97) * 0.0411)
            {
                Position = new Vector3(((i % side) - (side / 2f)) * spacing, 0, (((float)i / side) - (side / 2f)) * spacing),
            };
            return character;
        }

        if (kind == "layered")
        {
            var definition = AppearanceDefinition.Prepare("adult",
            [
                One("body", ("plain", Load("layer_body"))),
                One("clothing", ("green", Load("layer_clothing")), ("dyed", Load("layer_clothing_dyed"))),
                One("equipment", ("pack", Load("layer_equipment"))),
            ]);
            var spacing = 12f / side;
            return new CharacterWorkload(
                kind,
                new Camera(35, 25, 80) { Zoom = 0.75f },
                [.. definition.Packages],
                [.. Enumerable.Range(0, count).Select(i => Spawn(definition, i, spacing))]);
        }

        if (kind == "tinted")
        {
            var definition = AppearanceDefinition.Prepare("tinted", [One("figure", ("plain", Load("tint_plain")))]);
            var spacing = 12f / side;
            return new CharacterWorkload(
                kind,
                new Camera(0, 20, 80) { Zoom = 0.75f },
                [.. definition.Packages],
                [.. Enumerable.Range(0, count).Select(i => Spawn(definition, i, spacing))]);
        }

        var actor = AppearanceDefinition.Prepare("actor", [One("figure", ("worker", Load("cupboard_actor")))]);
        var cabinet = AppearanceDefinition.Prepare("cabinet", [One("object", ("cabinet", Load("cupboard_cabinet")))]);
        return new CharacterWorkload(
            kind,
            new Camera(90, 0, 50),
            [.. actor.Packages, .. cabinet.Packages],
            [.. Enumerable.Range(0, count).Select(i => Spawn(i % 2 == 0 ? actor : cabinet, i, 0.1f))]);
    }

    /// <summary>Clock sampling and event queries only.</summary>
    public int Sample(double now)
    {
        var sum = 0;
        foreach (var character in Characters)
        {
            sum += character.FrameAt(now);
            foreach (var _ in character.EventsSince(now))
            {
                sum++;
            }
        }

        return sum;
    }

    /// <summary>Resolution, submission, compatibility checks, transforms and sorting.</summary>
    public int Prepare(double now)
    {
        Frame.Begin(Camera, 1280, 720, Palettes);
        foreach (var character in Characters)
        {
            character.AddTo(Frame, now);
        }

        Frame.Complete();
        return Frame.QuadCount;
    }

    /// <summary>Replaces clothing and toggles visibility on a tenth of the characters.</summary>
    public void ChangeVariants(int step)
    {
        for (var i = step % 10; i < Characters.Length; i += 10)
        {
            var character = Characters[i];
            if (character.Definition.ComponentCount > 1)
            {
                character.SetVariant(1, (step + i) & 1);
                character.SetVisible(2, ((step + i) & 2) == 0);
            }
        }
    }

    public void ChangePalettes(int step)
    {
        for (var palette = 1; palette < Palettes.Count; palette++)
        {
            foreach (var material in _materials)
            {
                Palettes.Set(palette, material, (byte)(step + (palette * 13)), (byte)(palette * 29), (byte)(material.Index * 71));
            }
        }
    }

    public void Join(double now)
    {
        if (Kind != "interaction")
        {
            return;
        }

        for (var i = 0; i < Characters.Length; i++)
        {
            var character = Characters[i];
            var anchor = new Vector3(0, 0, i / 2 * 0.1f);
            character.TryJoin(0, Pull, i % 2 == 0 ? "actor" : "object", anchor, _timelines[i / 2 % _timelines.Length], now);
        }
    }
}
