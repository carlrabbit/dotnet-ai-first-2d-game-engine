using System.Text.Json.Nodes;
using Engine.Simulation.Producer;

namespace Engine.Simulation.Tests;

/// <summary>Exchange v3 static physical content, against the produced packages committed for the terrain scene.</summary>
public sealed class PhysicalExchangeTests
{
    private static readonly string Terrain = Find("terrain");
    private static readonly string[] Roles = ["vision", "movement"];

    private static WorldPosition P(int x, int z, int y = 50) => new(x, y, z);

    [Test]
    [Arguments("scene.json", 1)]
    [Arguments("navigation.json", 2)]
    public async Task EarlierVersionsLoadAsBeforeAndDeclareNoGeometry(string file, int version)
    {
        var content = TerrainContent.Load(Path.Combine(Terrain, file));

        await Assert.That((content.Version, content.PhysicalDefinitions.Count, content.PhysicalPlacements.Count)).IsEqualTo((version, 0, 0));
        await Assert.That(content.Placements.Count).IsGreaterThan(50);
        var field = TerrainPhysicalLoader.Load(content, Roles);
        await Assert.That((field.Count, field.Contributions(0), field.Contributions(1))).IsEqualTo((0, 0, 0));
    }

    [Test]
    public async Task VersionThreeAddsIndependentStaticContributionsFromProducedMaps()
    {
        var content = TerrainContent.Load(Path.Combine(Terrain, "physical.json"));
        await Assert.That((content.Version, content.PhysicalDefinitions.Count, content.PhysicalPlacements.Count)).IsEqualTo((3, 2, 11));
        await Assert.That(content.NavigationDomains.Count).IsEqualTo(TerrainContent.Load(Path.Combine(Terrain, "navigation.json")).NavigationDomains.Count);

        var field = TerrainPhysicalLoader.Load(content, Roles);
        var scratch = new SegmentScratch();
        bool Blocks(int role, WorldPosition a, WorldPosition b) => field.IsObstructed(a, b, role, scratch);

        // Nine placements share one definition; the stairs declare sight explicitly empty.
        await Assert.That((field.Count, field.Contributions(0), field.Contributions(1))).IsEqualTo((11, 10, 11));
        await Assert.That(Blocks(0, P(0, -200), P(600, -200))).IsTrue();
        await Assert.That(Blocks(0, P(0, -200, 95), P(600, -200, 95))).IsFalse(); // the cliff is 0.9 high
        await Assert.That(Blocks(0, P(50, -40), P(50, 40))).IsFalse();
        await Assert.That(Blocks(1, P(50, -40), P(50, 40))).IsTrue();

        // Geometry with no visual placement obstructs; a visual placement without geometry does not.
        await Assert.That(content.Placements.Any(p => p.Position.X == -1000 && p.Position.Z == 600)).IsFalse();
        await Assert.That(Blocks(0, P(-1200, 600), P(-800, 600))).IsTrue();
        await Assert.That(Blocks(0, P(-500, 0), P(-200, 0))).IsFalse();

        // Only the required roles are retained, and one the content does not declare is an error.
        var sight = TerrainPhysicalLoader.Load(content, ["vision"]);
        await Assert.That(sight.Catalog.Roles).IsEquivalentTo(new[] { "vision" });
        await Assert.That(() => TerrainPhysicalLoader.Load(content, ["vision", "smell"])).Throws<SimulationException>();
    }

    [Test]
    public async Task StaticContributionsAnswerAsTheSameBodiesWould()
    {
        var content = TerrainContent.Load(Path.Combine(Terrain, "physical.json"));
        var field = TerrainPhysicalLoader.Load(content, Roles);
        var world = new SimulationWorld();
        var bodies = world.RegisterSpatial("bodies", field.Catalog);
        world.Setup(context =>
        {
            for (var i = 0; i < field.Count; i++)
            {
                context.Write(bodies).Add(context.CreateEntity(), field.Body(i));
            }

            return 0;
        });
        var scratch = new SegmentScratch();
        var random = new Random(11);
        var segments = Enumerable.Range(0, 2000).Select(_ => (
            From: P(random.Next(-1300, 700), random.Next(-500, 900), random.Next(-20, 130)),
            To: P(random.Next(-1300, 700), random.Next(-500, 900), random.Next(-20, 130)))).ToArray();
        var mutable = world.Execute(
            Operation.Define<int, int[]>("ask", AccessSet.Of(Access.Read(bodies)), (context, _) =>
            {
                var spatial = context.Spatial(bodies);
                var found = new int[segments.Length];
                for (var i = 0; i < segments.Length; i++)
                {
                    found[i] = (spatial.IsObstructed(segments[i].From, segments[i].To, 0, scratch) ? 1 : 0) +
                        (spatial.IsObstructed(segments[i].From, segments[i].To, 1, scratch) ? 2 : 0);
                }

                return found;
            }),
            0);
        var fixedContent = segments.Select(s =>
            (field.IsObstructed(s.From, s.To, 0, scratch) ? 1 : 0) + (field.IsObstructed(s.From, s.To, 1, scratch) ? 2 : 0)).ToArray();

        await Assert.That(mutable.SequenceEqual(fixedContent)).IsTrue();
        await Assert.That(fixedContent.Count(v => v != 0)).IsGreaterThan(200);
    }

    [Test]
    public async Task ABakedRotatedSampleIsNotRotatedTwice()
    {
        var survey = Path.Combine(Find("spatial"), "shell_survey");
        using var scene = new Scene(manifest =>
        {
            var definition = manifest["physicalDefinitions"]![0]!;
            definition["package"] = "assets/survey";
            definition["orientationIndex"] = 1;
            definition["bakedYaw"] = 37;
            definition["roles"] = JsonNode.Parse("""{"vision":{"map":"walls","minY":0,"maxY":2},"movement":null}""");
            manifest["physicalDefinitions"]!.AsArray().RemoveAt(1);
            manifest["physicalPlacements"] = JsonNode.Parse("""[{"id":"shell","definition":"cliff-face","x":0,"y":0,"z":0,"yaw":37}]""");
        });
        Scene.CopyDirectory(survey, Path.Combine(scene.Root, "assets", "survey"));

        var content = TerrainContent.Load(scene.Manifest);
        var field = TerrainPhysicalLoader.Load(content, ["vision"]);
        var produced = ProducerPackage.Load(survey)
            .State(new SampleSelection("s", 0, [new RoleSelection("vision", "walls", new MeterRange(0, 2))]) { OrientationIndex = 1, BakedYawDegrees = 37 })
            .Geometry[0].Mask!;

        // At the baked heading the produced cells lie where they were produced.
        var scratch = new SegmentScratch();
        var cell = produced.CellSizeMeters * 100;
        var wrong = 0;
        for (var row = 0; row < produced.Height; row++)
        {
            for (var column = 0; column < produced.Width; column++)
            {
                var x = (int)Math.Round((produced.OffsetX + column + 0.5) * cell);
                var z = (int)Math.Round((produced.OffsetZ + row + 0.5) * cell);
                wrong += field.IsObstructed(P(x, z, 10), P(x, z, 150), 0, scratch) != produced.IsSet(column, row) ? 1 : 0;
            }
        }

        await Assert.That(produced.Count).IsGreaterThan(0);
        await Assert.That(wrong).IsEqualTo(0);
    }

    /// <summary>Declarations refused by the manifest itself, before any package is opened.</summary>
    [Test]
    [Arguments("physicalDefinitions", null)]
    [Arguments("physicalPlacements", "{}")]
    [Arguments("physicalDefinitions/0/id", "\"\"")]
    [Arguments("physicalDefinitions/1/id", "\"cliff-face\"")]
    [Arguments("physicalDefinitions/0/package", "\"../cliff_top\"")]
    [Arguments("physicalDefinitions/0/package", "\"C:/cliff_top\"")]
    [Arguments("physicalDefinitions/0/timeIndex", "-1")]
    [Arguments("physicalDefinitions/0/orientationIndex", "0.5")]
    [Arguments("physicalDefinitions/0/bakedYaw", "360")]
    [Arguments("physicalDefinitions/0/bakedYaw", null)]
    [Arguments("physicalDefinitions/0/roles", "[]")]
    [Arguments("physicalDefinitions/0/roles/vision", "{\"minY\":0,\"maxY\":1}")]
    [Arguments("physicalDefinitions/0/roles/vision", "{\"map\":\"solid\",\"minY\":1,\"maxY\":1}")]
    [Arguments("physicalDefinitions/0/roles/vision", "{\"map\":\"solid\",\"minY\":2,\"maxY\":1}")]
    [Arguments("physicalPlacements/1/id", "\"cliff-200--300\"")]
    [Arguments("physicalPlacements/0/definition", "\"cliff\"")]
    [Arguments("physicalPlacements/0/definition", "\"Cliff-face\"")]
    [Arguments("physicalPlacements/0/x", "1.5")]
    [Arguments("physicalPlacements/0/z", "2147483648")]
    [Arguments("physicalPlacements/0/yaw", "-1")]
    [Arguments("schemaVersion", "4")]
    public async Task MalformedDeclarationsAreRefused(string path, string? replacement)
    {
        using var scene = new Scene(manifest => Replace(manifest, path, replacement));

        var failure = await Assert.That(() => TerrainContent.Load(scene.Manifest)).Throws<SimulationException>();
        await Assert.That(failure!.Code).IsEqualTo("terrain.invalid");
    }

    [Test]
    public async Task RepeatedRoleKeysAreRefused()
    {
        using var scene = new Scene(_ => { });
        var text = File.ReadAllText(scene.Manifest).Replace("\"roles\":{\"vision\":null,", "\"roles\":{\"vision\":null,\"vision\":null,", StringComparison.Ordinal);
        await Assert.That(text.Contains("\"vision\":null,\"vision\":null", StringComparison.Ordinal)).IsTrue();
        File.WriteAllText(scene.Manifest, text);

        await Assert.That(() => TerrainContent.Load(scene.Manifest)).Throws<SimulationException>();
    }

    /// <summary>Well formed declarations that do not resolve: render loading succeeds, physical loading does not.</summary>
    [Test]
    [Arguments("physicalDefinitions/0/package", "\"assets/missing\"")]
    [Arguments("physicalDefinitions/0/timeIndex", "3")]
    [Arguments("physicalDefinitions/0/orientationIndex", "1")]
    [Arguments("physicalDefinitions/0/bakedYaw", "90")]
    [Arguments("physicalDefinitions/0/roles/vision/map", "\"walls\"")]
    [Arguments("physicalDefinitions/0/roles", "{\"vision\":null}")]
    [Arguments("physicalDefinitions/1/roles/movement/map", "\"walls\"")]
    public async Task UnresolvedDeclarationsFailThePhysicalLoadOnly(string path, string replacement)
    {
        using var scene = new Scene(manifest => Replace(manifest, path, replacement));
        var content = TerrainContent.Load(scene.Manifest);

        var failure = await Assert.That(() => TerrainPhysicalLoader.Load(content, Roles)).Throws<SimulationException>();
        await Assert.That(failure!.Code).IsEqualTo("spatial.import");
    }

    [Test]
    public async Task AnUnusedDefinitionIsValidatedToo()
    {
        using var scene = new Scene(manifest =>
        {
            manifest["physicalPlacements"] = new JsonArray();
            manifest["physicalDefinitions"]![1]!["roles"]!["movement"]!["map"] = "walls";
        });

        await Assert.That(() => TerrainPhysicalLoader.Load(TerrainContent.Load(scene.Manifest), Roles)).Throws<SimulationException>();
    }

    private static void Replace(JsonNode manifest, string path, string? replacement)
    {
        var steps = path.Split('/');
        var parent = manifest;
        foreach (var step in steps[..^1])
        {
            parent = (parent is JsonArray items ? items[int.Parse(step)] : parent[step])!;
        }

        if (replacement is null)
        {
            parent.AsObject().Remove(steps[^1]);
        }
        else
        {
            parent[steps[^1]] = JsonNode.Parse(replacement);
        }
    }

    private static string Find(string name)
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "tests", "fixtures", name);
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"tests/fixtures/{name} was not found");
    }

    /// <summary>An edited copy of the physical scene with the packages its physical definitions name.</summary>
    private sealed class Scene : IDisposable
    {
        public Scene(Action<JsonNode> edit)
        {
            Root = Directory.CreateTempSubdirectory("physical").FullName;
            Manifest = Path.Combine(Root, "physical.json");
            var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(Terrain, "physical.json")))!;
            edit(manifest);
            File.WriteAllText(Manifest, manifest.ToJsonString());
            foreach (var package in new[] { "cliff_top", "stairs_top" })
            {
                CopyDirectory(Path.Combine(Terrain, "assets", package), Path.Combine(Root, "assets", package));
            }
        }

        public string Root { get; }

        public string Manifest { get; }

        public static void CopyDirectory(string from, string to)
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
