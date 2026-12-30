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
    public async Task ThePreparedDefinitionOwnsItsData()
    {
        var clips = new List<AppearanceClip> { new(Swing, Packages.Get("layer_clothing")) };
        var variants = new List<AppearanceVariant> { new("green", clips) };
        var components = new List<AppearanceComponent>
        {
            One("body", "plain", Packages.Get("layer_body")),
            new("clothing", variants),
        };
        var definition = AppearanceDefinition.Prepare("owned", components);
        var before = definition.SelectVariants(7);

        clips.Clear();
        variants.Insert(0, Variant("intruder", Packages.Get("layer_equipment")));
        components.Clear();

        await Assert.That((definition.ComponentCount, definition.VariantCount(1), definition.VariantIndex(1, "green"))).IsEqualTo((2, 1, 0));
        await Assert.That(definition.SelectVariants(7)).IsEquivalentTo(before);
        await Assert.That(Spawn(definition, "c").Variant(1)).IsEqualTo(0);

        var package = Packages.Get("cupboard_cabinet");
        foreach (var exposed in new object[]
        {
            definition.Packages, definition.Motions, package.Timeline.Events, package.Timeline.FrameTimes,
            package.Timeline.FrameDurations, package.Instances, package.Instances[0].Sync, package.Instances[0].CompatibilitySets,
            package.Layers, package.Directions, package.Orientations, package.Sprites, package.Materials, package.Profile.Lights,
        })
        {
            await Assert.That(exposed is Array).IsFalse();
            await Assert.That(exposed is System.Collections.IList { IsReadOnly: false }).IsFalse();
        }
    }

    [Test]
    public async Task DistinctMetadataNeverComparesEqual()
    {
        static JsonObject Event(string name, string? payload) =>
            new() { ["instanceId"] = "body", ["timeSeconds"] = 0, ["name"] = name, ["payload"] = payload };

        async Task Differ(string field, Action<JsonObject> left, Action<JsonObject> right)
        {
            var definition = AppearanceDefinition.Prepare("pair",
            [
                One("body", "l", Packages.Edited("layer_body", left)),
                One("clothing", "r", Packages.Edited("layer_body", right)),
            ]);
            var error = Assert.Throws<MultimediaException>(() => Spawn(definition, "x"));
            await Assert.That(error.Message).Contains(field);
        }

        // Each pair reads the same once its parts are joined by spaces, slashes or semicolons.
        await Differ("events", m => m["events"] = new JsonArray(Event("a b", "")), m => m["events"] = new JsonArray(Event("a", "b ")));
        await Differ("events", m => m["events"] = new JsonArray(Event("a", null)), m => m["events"] = new JsonArray(Event("a", "")));
        await Differ("events", m => m["events"] = new JsonArray(Event("a ;0 b", null)), m => m["events"] = new JsonArray(Event("a", null), Event("b", null)));

        static void Member(JsonObject m, string set, string role) => m["instances"]![0]!["sync"] = new JsonArray(new JsonObject
        {
            ["setId"] = set, ["role"] = role, ["startSeconds"] = 0, ["durationSeconds"] = 1, ["loop"] = false,
            ["position"] = new JsonArray(0, 0, 0), ["rotationDegrees"] = new JsonArray(0, 0, 0),
        });
        await Differ("clip identity", m => Member(m, "x/y", "z"), m => Member(m, "x", "y/z"));
    }

    [Test]
    public async Task ComposedParticipantsKeepClipAndMembershipTogether()
    {
        SpritePackage Composed(double first, double second) => Packages.Edited("cupboard_together", m =>
        {
            foreach (var (instance, start) in m["instances"]!.AsArray().Zip([first, second]))
            {
                instance!["sync"] = new JsonArray(new JsonObject
                {
                    ["setId"] = "s", ["role"] = "r", ["startSeconds"] = start, ["durationSeconds"] = 1, ["loop"] = false,
                    ["position"] = new JsonArray(0, 0, 0), ["rotationDegrees"] = new JsonArray(0, 0, 0),
                });
            }
        });

        // The same clips and the same memberships, attached to each other the other way round.
        var definition = AppearanceDefinition.Prepare("swapped",
            [One("a", "a", Composed(0, 0.5), "clip"), One("b", "b", Composed(0.5, 0), "clip")]);

        await Assert.That(Assert.Throws<MultimediaException>(() => Spawn(definition, "x")).Code).IsEqualTo("appearance.compatibility.motion");
    }

    [Test]
    public async Task ARejectedSubmissionInvalidatesTheFrameUntilTheNextBegin()
    {
        var definition = Adult();
        var atlas = AtlasLayout.Pack(definition.Packages);
        var frame = new FramePreparer(atlas);
        var camera = new Camera(35, 25, 80);
        var good = Spawn(definition, "good", 0, 0, 0, 0);
        var bad = Spawn(definition, "bad", 0, 0, 0, 0);
        bad.Direction = 99;

        List<string> Draw()
        {
            frame.Begin(camera, 256, 256);
            good.AddTo(frame, 0);
            frame.Complete();
            return [.. Enumerable.Range(0, frame.QuadCount).Select(i => frame[i].LayerId)];
        }

        var expected = Draw();

        foreach (var (fail, code) in new (Action, string)[]
        {
            (() => bad.AddTo(frame, 0), "asset.selection.range"),
            (() => good.AddTo(frame, 0), "scene.instance.duplicate"),
            (() => good.AddTo(frame, double.NaN), "playback.position"),
            (() => frame.Add(new SpriteInstance("s", Packages.Get("layer_body"), Vector3.Zero) { Scale = 0 }), "scene.scale"),
        })
        {
            frame.Begin(camera, 256, 256);
            good.AddTo(frame, 0);
            await Assert.That(Code(fail)).IsEqualTo(code);
            await Assert.That(Code(() => Spawn(definition, "next").AddTo(frame, 0))).IsEqualTo("scene.frame.rejected");
            await Assert.That(Code(frame.Complete)).IsEqualTo("scene.frame.rejected");
            await Assert.That(Code(() => _ = frame.Quads.Length)).IsEqualTo("scene.frame.rejected");
            await Assert.That(Draw()).IsEquivalentTo(expected);
        }

        // A late submission to a completed frame invalidates it too.
        await Assert.That(Code(() => bad.AddTo(frame, 0))).IsEqualTo("scene.frame.state");
        await Assert.That(Code(() => _ = frame.QuadCount)).IsEqualTo("scene.frame.rejected");
        await Assert.That(Draw()).IsEquivalentTo(expected);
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
        await Assert.That(Code(frame.Complete)).IsEqualTo("scene.frame.rejected");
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
        var shared = new SharedTimeline(100);
        await Assert.That(actor.TryJoin(0, Pull, "actor", Vector3.Zero, shared, now: 100)).IsTrue();
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, shared, now: 100)).IsTrue();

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
        await Assert.That(rattle.TryJoin(0, Pull, "background", Vector3.Zero, new SharedTimeline(0), 0)).IsTrue();
        await Assert.That(rattle.FrameAt(0.1)).IsEqualTo(0);
        await Assert.That(rattle.FrameAt(1.55)).IsEqualTo(rattle.FrameAt(0.55));
    }

    [Test]
    public async Task SharedTimelineChangesKeepOffsetParticipantsTogether()
    {
        // The cabinet samples at 10 fps from 0.75 s, the actor at 16 fps from 0 s.
        var actor = Spawn(Single("cupboard_actor"), "actor");
        var cabinet = Spawn(Single("cupboard_cabinet"), "cabinet");
        var shared = new SharedTimeline(10, rate: 0.5);
        await Assert.That(actor.TryJoin(0, Pull, "actor", Vector3.Zero, shared, 10)).IsTrue();
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, shared, 10)).IsTrue();

        async Task Expect(double now, double time)
        {
            await Assert.That(shared.TimeAt(now)).IsEqualTo(time).Within(1e-9);
            await Assert.That(actor.PositionAt(now)).IsEqualTo(time).Within(1e-9);
            await Assert.That(cabinet.PositionAt(now)).IsEqualTo(time - 0.75).Within(1e-9);
        }

        await Expect(12, 1);
        shared.SetRate(12, 2);
        await Expect(12.5, 2);
        shared.Pause(12.5);
        await Assert.That((actor.IsPaused, cabinet.IsPaused)).IsEqualTo((true, true));
        await Expect(50, 2);
        shared.Resume(50);
        await Expect(50.25, 2.5);
        shared.Seek(50.25, 1.1);
        await Expect(50.25, 1.1);
        await Assert.That((actor.FrameAt(50.25), cabinet.FrameAt(50.25))).IsEqualTo((17, 3));
        await Assert.That(cabinet.Rate).IsEqualTo(2);

        // A participant that joins late takes the same shared time.
        var late = Spawn(Single("cupboard_cabinet"), "late");
        await Assert.That(late.TryJoin(0, Pull, "object", Vector3.Zero, shared, 50.25)).IsTrue();
        await Assert.That(late.PositionAt(50.5)).IsEqualTo(cabinet.PositionAt(50.5));
    }

    [Test]
    public async Task AParticipantCannotBeControlledOnItsOwnUntilItLeaves()
    {
        var cabinet = Spawn(Single("cupboard_cabinet"), "cabinet");
        var shared = new SharedTimeline(0);
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, shared, 0)).IsTrue();

        foreach (var control in new Action[]
        {
            () => cabinet.Pause(1), () => cabinet.Resume(1), () => cabinet.Seek(1, 0),
            () => cabinet.SetRate(1, 2), () => cabinet.SetProgress(0.5),
        })
        {
            await Assert.That(Assert.Throws<MultimediaException>(control).Code).IsEqualTo("sync.controlled");
        }

        await Assert.That(cabinet.PositionAt(1)).IsEqualTo(0.25);

        cabinet.Play(0, now: 1);
        await Assert.That(cabinet.IsSynchronized).IsFalse();
        cabinet.Pause(1.5);
        shared.Seek(2, 2);
        await Assert.That(cabinet.PositionAt(3)).IsEqualTo(0.5);
    }

    [Test]
    public async Task SharedSeeksDoNotReplayEvents()
    {
        var timed = Packages.Edited("cupboard_cabinet", m => m["events"] = new JsonArray(
            new JsonObject { ["instanceId"] = "cabinet", ["timeSeconds"] = 0, ["name"] = "start", ["payload"] = null },
            new JsonObject { ["instanceId"] = "cabinet", ["timeSeconds"] = 0.4, ["name"] = "middle", ["payload"] = null }));
        var cabinet = Spawn(AppearanceDefinition.Prepare("c", [One("c", "c", timed, "clip")]), "c");
        var shared = new SharedTimeline(0);
        await Assert.That(cabinet.TryJoin(0, Pull, "object", Vector3.Zero, shared, 0)).IsTrue();
        List<string> Events(double now)
        {
            var names = new List<string>();
            foreach (var e in cabinet.EventsSince(now))
            {
                names.Add(e.Name);
            }

            return names;
        }

        await Assert.That(Events(0.5)).IsEmpty();
        await Assert.That(Events(0.8)).IsEquivalentTo(new[] { "start" });

        // Past "middle" (shared 1.15) by seeking: it is skipped.
        shared.Seek(0.8, 1.3);
        await Assert.That(Events(0.9)).IsEmpty();

        // Back before the participant's start: its events come again as time passes them.
        shared.Seek(1, 0.5);
        await Assert.That(Events(1.3)).IsEquivalentTo(new[] { "start" });
        await Assert.That(Events(1.7)).IsEquivalentTo(new[] { "middle" });
    }

    [Test]
    public async Task AReplacementThatChangesTheMembershipIsRejected()
    {
        var later = Packages.Edited("cupboard_cabinet", m => m["instances"]![0]!["sync"]![0]!["startSeconds"] = 0.5);
        var definition = AppearanceDefinition.Prepare("doors",
        [
            new AppearanceComponent("door", [Variant("authored", Packages.Get("cupboard_cabinet"), "clip"), Variant("later", later, "clip")]),
        ]);
        var door = Spawn(definition, "d");
        await Assert.That(door.TryJoin(0, Pull, "object", Vector3.Zero, new SharedTimeline(0), 0)).IsTrue();

        await Assert.That(Assert.Throws<MultimediaException>(() => door.SetVariant(0, 1)).Code).IsEqualTo("sync.membership.changed");
        await Assert.That((door.Variant(0), door.PositionAt(1))).IsEqualTo((0, 0.25));
        door.Play(0, 1);
        door.SetVariant(0, 1);
        await Assert.That(door.Variant(0)).IsEqualTo(1);
    }

    [Test]
    public async Task AnUnrelatedSetOrRoleLeavesConcurrentPlaybackInPlace()
    {
        var wave = Spawn(Single("cupboard_wave"), "w");
        wave.Position = new Vector3(3, 0, 0);

        await Assert.That(wave.TryJoin(0, Pull, "actor", Vector3.Zero, new SharedTimeline(0), 0)).IsFalse();
        await Assert.That(wave.TryJoin(0, "greeting.wave.v1", "object", Vector3.Zero, new SharedTimeline(0), 0)).IsFalse();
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

        await Assert.That(scene.TryJoin(0, Pull, "cabinet", anchor, new SharedTimeline(0), 0)).IsTrue();
        await Assert.That(scene.Position).IsEqualTo(anchor);
        await Assert.That(scene.Orientation).IsEqualTo(0);
        await Assert.That(scene.PositionAt(1.25)).IsEqualTo(1.25);
    }

    [Test]
    public async Task ARotationTheProfileDidNotProduceIsRejected()
    {
        var turned = Packages.Edited("cupboard_cabinet", m => m["instances"]![0]!["sync"]![0]!["rotationDegrees"] = new JsonArray(0, 90, 0));
        var cabinet = Spawn(AppearanceDefinition.Prepare("c", [One("c", "c", turned, "clip")]), "c");

        var error = Assert.Throws<MultimediaException>(() => cabinet.TryJoin(0, Pull, "object", Vector3.Zero, new SharedTimeline(0), 0));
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
        var shared = new SharedTimeline(0);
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
            shared.SetRate(now, 1 + (i % 3));
            cabinet.TryJoin(0, "cupboard.pull.v1", "object", Vector3.Zero, shared, now);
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
