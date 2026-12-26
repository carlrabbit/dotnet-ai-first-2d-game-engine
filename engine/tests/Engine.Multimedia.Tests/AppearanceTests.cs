using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Multimedia.Appearance;
using Engine.Multimedia.Assets;
using Engine.Multimedia.Rendering;
using static Engine.Multimedia.Tests.Wardrobe;

namespace Engine.Multimedia.Tests;

public sealed class MetadataTests
{
    [Test]
    public async Task ProducedMetadataIsImported()
    {
        var equipment = Packages.Get("layer_equipment");
        await Assert.That(equipment.IsComposition).IsFalse();
        await Assert.That(equipment.Instances[0].CompatibilitySets)
            .IsEquivalentTo(new[] { "humanoid.adult.large", "humanoid.adult.standard" });
        await Assert.That(equipment.Instances[0].Clip!.AnimationId).EndsWith("modular.ts#swing");
        await Assert.That(equipment.Profile.Ambient).IsEqualTo(0.7f);

        // Package-wide frame times are not the per-instance clip offsets.
        var march = Packages.Get("layer_march");
        await Assert.That(march.IsComposition).IsTrue();
        await Assert.That(march.Instances.Single(i => i.Id == "pack_b").Clip!.StartSeconds).IsEqualTo(0.25);
        await Assert.That(march.Instances.Single(i => i.Id == "cargo").Clip).IsNull();
        await Assert.That(march.Timeline.FrameTimes[0]).IsEqualTo(0d);

        var cabinet = Packages.Get("cupboard_cabinet");
        var sync = cabinet.Instances[0].Sync.Single();
        await Assert.That((sync.SetId, sync.Role, sync.StartSeconds)).IsEqualTo(("cupboard.pull.v1", "object", 0.75));
        await Assert.That(sync.RotationDegrees).IsEqualTo(new Vector3(0, 180, 0));
        await Assert.That(cabinet.Orientations.Count).IsEqualTo(2);
        await Assert.That(Packages.Get("cupboard_together").Timeline.Events.Select(e => e.Name)).IsEquivalentTo(new[] { "grip", "release" });

        // One declaration, two package-local ids.
        await Assert.That(Packages.Get("tint_plain").Materials.Count).IsEqualTo(2);
        await Assert.That(Packages.Get("tint_plain").Materials[1]).EndsWith("tinted.ts#fabric");
        await Assert.That(Packages.Get("tint_swatch").Materials.Single()).IsEqualTo(Packages.Get("tint_plain").Materials[1]);
        await Assert.That(Packages.Get("tint_painted").Materials).IsEmpty();
        await Assert.That(Packages.Get("tint_painted").Sprites.All(s => s.Recolor is null)).IsTrue();
    }

    [Test]
    [Arguments("asset.recolor.dictionary", "no-dictionary")]
    [Arguments("asset.recolor.dictionary", "bad-id")]
    [Arguments("asset.recolor.id", "short-dictionary")]
    [Arguments("asset.path.unconfined", "escape")]
    [Arguments("asset.reference.missing", "missing")]
    [Arguments("asset.instance.invalid", "duplicate-set")]
    [Arguments("asset.instance.invalid", "negative-start")]
    [Arguments("asset.reference.instance", "layer-instance")]
    [Arguments("asset.manifest.invalid", "old-variant")]
    public async Task InvalidMetadataIsRejected(string code, string fault)
    {
        var error = Assert.Throws<MultimediaException>(() => Packages.Edited("tint_plain", m =>
        {
            var recolored = m["sprites"]!.AsArray().First(s => s!["recolorPath"] is not null)!;
            switch (fault)
            {
                case "no-dictionary": m["recolor"] = null; break;
                case "bad-id": m["recolor"]!["materials"]![0]!["id"] = 7; break;
                case "short-dictionary": m["recolor"]!["materials"]!.AsArray().RemoveAt(1); break;
                case "escape": recolored["recolorPath"] = "../x.png"; break;
                case "missing": recolored["recolorPath"] = "recolor/none.png"; break;
                case "duplicate-set": Packages.SetSets(m, "a", "a"); break;
                case "negative-start": m["instances"]![0]!["clip"]!["startSeconds"] = -1; break;
                case "layer-instance": m["layers"]![0]!["instanceId"] = "nobody"; break;
                default: m["instances"]![0]!.AsObject().Remove("sync"); break;
            }
        }));

        await Assert.That(error.Code).IsEqualTo(code);
    }

    [Test]
    [Arguments("asset.recolor.coverage", 3, 0, true)]
    [Arguments("asset.recolor.uncovered", 2, 1, false)]
    [Arguments("asset.recolor.id", 2, 9, true)]
    public async Task InvalidMaterialRastersAreRejected(string code, int component, int value, bool covered)
    {
        var error = Assert.Throws<MultimediaException>(() =>
        {
            using var synthetic = new SyntheticPackage(
                [new TestLayer("one", 0, 0, 0, 2, 1, (x, _) => x == 0 ? new TestPixel(9, 9, 9, 5, 1) : null)],
                materials: ["m"]);
            var path = Path.Combine(synthetic.Directory, "recolor", "0.png");
            var image = PngCodec.Decode(File.ReadAllBytes(path));
            image.Pixels[((covered ? 0 : 1) * 4) + component] = (byte)value;
            File.WriteAllBytes(path, PngCodec.Encode(image));
            synthetic.Load();
        });

        await Assert.That(error.Code).IsEqualTo(code);
    }
}

public sealed class SelectionTests
{
    private static string Code(Action action) => Assert.Throws<MultimediaException>(action).Code;

    [Test]
    public async Task ACompatibleGroupNeedsOneCommonSetNotPairwiseOverlap()
    {
        AppearanceComponent Part(string name, string package, params string[] sets) =>
            One(name, "v", Packages.Edited(package, m => Packages.SetSets(m, sets)));
        var definition = AppearanceDefinition.Prepare("triangle",
        [
            Part("body", "layer_body", "a", "b"),
            Part("clothing", "layer_clothing", "b", "c"),
            Part("equipment", "layer_equipment", "a", "c"),
        ]);

        await Assert.That(Code(() => Spawn(definition, "x"))).IsEqualTo("appearance.compatibility.set");
        await Assert.That(Spawn(definition, "y", 0, 0, 0, -1).Variant(2)).IsEqualTo(-1);
        var error = Assert.Throws<MultimediaException>(() => Spawn(definition, "z", 0, 0, 0, -1).SetVariant(2, 0));
        await Assert.That(error.Message).Contains("equipment/v");
    }

    [Test]
    public async Task AnotherClipProfileOrMissingMotionIsRejectedAndChangesNothing()
    {
        var body = Packages.Get("layer_body");
        var other = Packages.Edited("layer_clothing", m => m["profile"]!["ambient"] = 0.5);
        var definition = AppearanceDefinition.Prepare("mixed",
        [
            One("body", "plain", body),
            new AppearanceComponent("clothing",
            [
                Variant("green", Packages.Get("layer_clothing")),
                Variant("other-light", other),
                Variant("still", Packages.Get("layer_body_still")),
                new AppearanceVariant("idle-only", [new AppearanceClip("idle", Packages.Get("layer_clothing"))]),
            ]),
        ]);
        var character = Spawn(definition, "c");

        await Assert.That(Code(() => character.SetVariant(1, 1))).IsEqualTo("appearance.compatibility.conventions");
        await Assert.That(Assert.Throws<MultimediaException>(() => character.SetVariant(1, 1)).Message).Contains("lighting");
        await Assert.That(Code(() => character.SetVariant(1, 2))).IsEqualTo("appearance.compatibility.motion");
        await Assert.That(Code(() => character.SetVariant(1, 3))).IsEqualTo("appearance.motion.missing");
        await Assert.That(Code(() => character.Play(definition.MotionIndex("idle"), 1))).IsEqualTo("appearance.motion.missing");
        await Assert.That(Code(() => character.SetVariant(1, 9))).IsEqualTo("appearance.unknown");
        await Assert.That(Code(() => character.SetVariants([-1, -1]))).IsEqualTo("appearance.selection.empty");
        await Assert.That(Code(() => definition.VariantIndex(1, "red"))).IsEqualTo("appearance.unknown");
        await Assert.That((character.Variant(0), character.Variant(1), character.Motion)).IsEqualTo((0, 0, 0));

        // A registered clothing set from a child-sized static figure shares no set either.
        await Assert.That(Code(() => Spawn(AppearanceDefinition.Prepare("kid",
        [
            One("body", "plain", body),
            One("clothing", "kid", Packages.Edited("layer_clothing", m => Packages.SetSets(m, "humanoid.child.standard"))),
        ]), "k"))).IsEqualTo("appearance.compatibility.set");
    }

    [Test]
    public async Task SeededSelectionIsDeterministicAndOnlyOffersCompatibleChoices()
    {
        var first = Adult();
        var again = Adult();
        var seen = new HashSet<string>();
        for (var seed = 0UL; seed < 200; seed++)
        {
            var chosen = first.SelectVariants(seed, Swing);
            await Assert.That(again.SelectVariants(seed, Swing)).IsEquivalentTo(chosen);
            seen.Add(string.Join(',', chosen));
        }

        // Every weighted combination of one body, two or no clothing and one or no equipment.
        await Assert.That(seen.Count).IsEqualTo(6);

        // The result is fixed data, not process-specific hashing.
        await Assert.That(string.Join(' ', Enumerable.Range(0, 8).Select(s => string.Join(',', first.SelectVariants((ulong)s)))))
            .IsEqualTo("0,0,0 0,0,-1 0,-1,-1 0,-1,-1 0,1,0 0,1,-1 0,1,-1 0,0,-1");

        var strict = AppearanceDefinition.Prepare("strict",
        [
            One("body", "plain", Packages.Get("layer_body")),
            new AppearanceComponent("clothing",
            [
                Variant("wrong", Packages.Edited("layer_clothing", m => Packages.SetSets(m, "nobody"))) with { Weight = 1000 },
                Variant("right", Packages.Get("layer_clothing")),
            ]),
        ]);
        for (var seed = 0UL; seed < 20; seed++)
        {
            await Assert.That(strict.SelectVariants(seed)[1]).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ReplacementAndVisibilityKeepThePhase()
    {
        var definition = Adult();
        var character = Spawn(definition, "c", now: 0, 0, 0, 0);
        await Assert.That(character.FrameAt(5.6)).IsEqualTo(2);

        character.SetVariant(1, 1);
        character.SetVisible(2, false);
        await Assert.That(character.FrameAt(5.6)).IsEqualTo(2);
        await Assert.That(character.IsVisible(2)).IsFalse();

        var atlas = AtlasLayout.Pack(definition.Packages);
        var frame = new FramePreparer(atlas);
        frame.Begin(new Camera(35, 25, 80), 256, 256);
        character.AddTo(frame, 5.6);
        frame.Complete();
        await Assert.That(Enumerable.Range(0, frame.QuadCount).Select(i => frame[i].LayerId))
            .IsEquivalentTo(new[] { "body/body", "clothing_dyed/clothing" });
        await Assert.That(frame.Instances).IsEqualTo(1);

        frame.Begin(new Camera(35, 25, 80), 256, 256);
        character.AddTo(frame, 0);
        await Assert.That(Code(() => character.AddTo(frame, 0))).IsEqualTo("scene.instance.duplicate");
    }
}

public sealed class SynchronizationTests
{
    private const string Pull = "cupboard.pull.v1";

    [Test]
    public async Task ParticipantsWithDifferentRatesFollowOneTimeline()
    {
        var actor = Spawn(Single("cupboard_actor"), "actor");
        var cabinet = Spawn(Single("cupboard_cabinet"), "cabinet");
        await Assert.That(actor.TryJoin(0, Pull, "actor", Vector3.Zero, sharedStart: 100, now: 100)).IsTrue();
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, sharedStart: 100, now: 100)).IsTrue();

        await Assert.That(actor.Position).IsEqualTo(new Vector3(-0.46f, 0, 0.16f));
        await Assert.That(cabinet.Position).IsEqualTo(new Vector3(0, 0, 0.72f));
        await Assert.That((actor.Orientation, cabinet.Orientation)).IsEqualTo((0, 1));

        // First frame before the offset, then its own sampling, then the terminal hold.
        await Assert.That(cabinet.FrameAt(100.2)).IsEqualTo(0);
        await Assert.That(cabinet.FrameAt(100.75 + 0.35)).IsEqualTo(3);
        await Assert.That(actor.FrameAt(100.75 + 0.35)).IsEqualTo(17);
        await Assert.That(cabinet.FrameAt(109)).IsEqualTo(cabinet.Timeline.FrameCount - 1);
        await Assert.That(actor.FrameAt(109)).IsEqualTo(actor.Timeline.FrameCount - 1);

        var rattle = Spawn(Single("cupboard_rattle"), "rattle");
        await Assert.That(rattle.TryJoin(0, Pull, "background", Vector3.Zero, 0, 0)).IsTrue();
        await Assert.That(rattle.FrameAt(0.1)).IsEqualTo(0);
        await Assert.That(rattle.FrameAt(1.55)).IsEqualTo(rattle.FrameAt(0.55));
    }

    [Test]
    public async Task AnUnrelatedSetOrRoleLeavesConcurrentPlaybackInPlace()
    {
        var wave = Spawn(Single("cupboard_wave"), "w");
        wave.Position = new Vector3(3, 0, 0);

        await Assert.That(wave.TryJoin(0, Pull, "actor", Vector3.Zero, 0, 0)).IsFalse();
        await Assert.That(wave.TryJoin(0, "greeting.wave.v1", "object", Vector3.Zero, 0, 0)).IsFalse();
        await Assert.That(wave.Position).IsEqualTo(new Vector3(3, 0, 0));
        await Assert.That(wave.FrameAt(0.55)).IsEqualTo(5);
    }

    [Test]
    public async Task AnAlreadyComposedPackageIsNotPlacedAgain()
    {
        var composed = Packages.Edited("cupboard_together", m =>
        {
            foreach (var instance in m["instances"]!.AsArray())
            {
                var start = instance!["clip"]!["startSeconds"]!.GetValue<double>();
                instance["sync"] = new JsonArray(new JsonObject
                {
                    ["setId"] = Pull,
                    ["role"] = instance["id"]!.GetValue<string>(),
                    ["startSeconds"] = start,
                    ["durationSeconds"] = 1,
                    ["loop"] = false,
                    ["position"] = new JsonArray(5, 5, 5),
                    ["rotationDegrees"] = new JsonArray(0, 180, 0),
                });
            }
        });
        var scene = Spawn(AppearanceDefinition.Prepare("s", [One("s", "s", composed, "clip")]), "s");
        var anchor = new Vector3(1, 0, 2);

        await Assert.That(scene.TryJoin(0, Pull, "cabinet", anchor, 0, 0)).IsTrue();
        await Assert.That(scene.Position).IsEqualTo(anchor);
        await Assert.That(scene.Orientation).IsEqualTo(0);
        await Assert.That(scene.PositionAt(1.25)).IsEqualTo(1.25);
    }

    [Test]
    public async Task ARotationTheProfileDidNotProduceIsRejected()
    {
        var turned = Packages.Edited("cupboard_cabinet", m => m["instances"]![0]!["sync"]![0]!["rotationDegrees"] = new JsonArray(0, 90, 0));
        var cabinet = Spawn(AppearanceDefinition.Prepare("c", [One("c", "c", turned, "clip")]), "c");

        var error = Assert.Throws<MultimediaException>(() => cabinet.TryJoin(0, Pull, "object", Vector3.Zero, 0, 0));
        await Assert.That(error.Code).IsEqualTo("sync.orientation.unavailable");
    }
}

public sealed class AllocationTests
{
    [Test]
    [NotInParallel("native")]
    public async Task WarmedAppearanceResolutionAndPreparationAllocateNothing()
    {
        var definition = Adult();
        var tint = Single("tint_plain");
        var atlas = AtlasLayout.Pack([.. definition.Packages, .. tint.Packages]);
        var characters = Enumerable.Range(0, 100).Select(i =>
        {
            var c = Spawn(definition, $"c{i:D4}", -i * 0.037, 0, i % 2, 0);
            c.Position = new Vector3(i % 10, 0, i / 10);
            return c;
        }).ToArray();
        var palettes = new PaletteSet(atlas.Materials);
        var palette = palettes.Add();
        var fabric = atlas.Materials.Resolve(Packages.Get("tint_swatch").Materials[0]);
        var cabinet = Spawn(Single("cupboard_cabinet"), "cabinet");
        var frame = new FramePreparer(atlas);
        var camera = new Camera(35, 25, 80);
        var events = 0;

        void Step(int i)
        {
            var now = i * 0.016;
            var character = characters[i % characters.Length];
            character.SetVariant(1, i % 2);
            character.SetVariant(2, i % 3 == 0 ? -1 : 0);
            character.SetVisible(0, i % 5 != 0);
            character.SetRate(now, 1 + (i % 2));
            palettes.Set(palette, fabric, (byte)i, 20, 30);
            cabinet.TryJoin(0, "cupboard.pull.v1", "object", Vector3.Zero, 0, now);
            frame.Begin(camera, 640, 480, palettes);
            foreach (var c in characters)
            {
                c.AddTo(frame, now);
                foreach (var _ in c.EventsSince(now))
                {
                    events++;
                }
            }

            frame.Complete();
        }

        for (var i = 0; i < 200; i++)
        {
            Step(i);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 200; i < 500; i++)
        {
            Step(i);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(allocated).IsEqualTo(0);
        await Assert.That(frame.QuadCount).IsGreaterThan(200);
        await Assert.That(events).IsEqualTo(0);
    }
}
