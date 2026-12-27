using System.Text.Json.Nodes;

namespace Engine.Simulation.Tests;

/// <summary>Exchange v1 ingestion and planar semantics, headless.</summary>
public sealed class TerrainContentTests
{
    private const string Valid = """
        {
         "schemaVersion":1,
         "definitions":[{"id":"grass","packages":{"top":"assets/grass_top","iso":"assets/grass_iso"}}],
         "placements":[{"id":"p1","definition":"grass","x":-250,"y":0,"z":-2147483648,"yaw":0},
                       {"id":"p2","definition":"grass","x":0,"y":100,"z":0,"yaw":359.5}],
         "contexts":["ground","bridge"],
         "materials":[{"context":"ground","material":"grass","minX":-200,"minZ":-100,"maxX":0,"maxZ":100},
                      {"context":"ground","material":"grass","minX":-100,"minZ":-100,"maxX":100,"maxZ":100},
                      {"context":"ground","material":"mud","minX":100,"minZ":-100,"maxX":200,"maxZ":100},
                      {"context":"bridge","material":"planks","minX":-200,"minZ":-100,"maxX":200,"maxZ":100}],
         "restrictions":[{"context":"ground","minX":-100,"minZ":0,"maxX":0,"maxZ":100},
                         {"context":"ground","minX":-50,"minZ":50,"maxX":50,"maxZ":150}],
         "connections":[{"id":"stairs","from":{"context":"ground","x":100,"z":150,"y":0},"to":{"context":"bridge","x":200,"z":150,"y":100},"bidirectional":true},
                        {"id":"drop","from":{"context":"bridge","x":0,"z":0,"y":100},"to":{"context":"ground","x":0,"z":0,"y":0},"bidirectional":false}]
        }
        """;

    [Test]
    public async Task ResolvedContentKeepsDefinitionsPlacementsAndConnectionDirection()
    {
        var content = Load(Valid);

        await Assert.That(content.Definitions.Count).IsEqualTo(1);
        await Assert.That(content.Placements.Count).IsEqualTo(2);
        await Assert.That(content.Placements.All(p => p.Definition == 0)).IsTrue();
        await Assert.That(content.Placements[0].Position).IsEqualTo(new WorldPosition(-250, 0, int.MinValue));
        await Assert.That(content.Placements[1].Yaw.Degrees).IsEqualTo(359.5f);
        await Assert.That(content.Placements[1].Position.Y).IsEqualTo(100);
        await Assert.That(content.PackageDirectory(0, "iso").Replace('\\', '/')).EndsWith("assets/grass_iso");
        await Assert.That(() => content.PackageDirectory(0, "side")).Throws<SimulationException>();

        var drop = content.Connections[1];
        await Assert.That(drop.Bidirectional).IsFalse();
        await Assert.That(content.ContextName(drop.From.Context)).IsEqualTo("bridge");
        await Assert.That(content.ContextName(drop.To.Context)).IsEqualTo("ground");
        await Assert.That(drop.From.Position.Y).IsEqualTo(100);
    }

    [Test]
    public async Task RegionsAreHalfOpenAndContextsDoNotAlias()
    {
        var content = Load(Valid);
        var ground = content.Context("ground");
        var bridge = content.Context("bridge");

        string? Material(TerrainContextId context, int x, int z) => content.TryGetMaterial(context, x, z, out var m) ? m : null;

        await Assert.That(Material(ground, -200, -100)).IsEqualTo("grass");
        await Assert.That(Material(ground, -201, 0)).IsNull();
        await Assert.That(Material(ground, 99, 99)).IsEqualTo("grass");
        await Assert.That(Material(ground, 100, 99)).IsEqualTo("mud");
        await Assert.That(Material(ground, 199, 100)).IsNull();
        await Assert.That(Material(ground, 200, 0)).IsNull();
        await Assert.That(Material(bridge, 100, 99)).IsEqualTo("planks");

        await Assert.That(content.IsRestricted(ground, -100, 0)).IsTrue();
        await Assert.That(content.IsRestricted(ground, 0, 0)).IsFalse();
        await Assert.That(content.IsRestricted(ground, 0, 50)).IsTrue();
        await Assert.That(content.IsRestricted(ground, 49, 149)).IsTrue();
        await Assert.That(content.IsRestricted(ground, 49, 150)).IsFalse();
        await Assert.That(content.IsRestricted(bridge, -100, 0)).IsFalse();

        await Assert.That(content.TryContext("cellar", out _)).IsFalse();
        await Assert.That(() => content.IsRestricted(default, 0, 0)).Throws<SimulationException>();
    }

    [Test]
    public async Task ContextIdsBelongToTheContentThatIssuedThem()
    {
        var first = Load(Valid);

        // The same names and ordinals, and a different context in the same ordinal.
        var second = Load(Valid);
        var renamed = Load(Valid.Replace("\"bridge\"", "\"cellar\""));
        var own = first.Context("bridge");

        foreach (var foreign in (TerrainContextId[])[second.Context("bridge"), renamed.Context("cellar")])
        {
            await Assert.That(foreign.Value).IsEqualTo(own.Value);
            await Assert.That(foreign).IsNotEqualTo(own);
            await Assert.That(() => first.TryGetMaterial(foreign, 0, 0, out _)).Throws<SimulationException>();
            await Assert.That(() => first.IsRestricted(foreign, 0, 0)).Throws<SimulationException>();
            await Assert.That(() => first.ContextName(foreign)).Throws<SimulationException>();
        }

        await Assert.That(first.TryGetMaterial(own, 0, 0, out var material) ? material : null).IsEqualTo("planks");
        await Assert.That(first.Connections.All(c => first.ContextName(c.From.Context).Length > 0 && first.ContextName(c.To.Context).Length > 0)).IsTrue();
        await Assert.That(() => first.ContextName(second.Connections[0].To.Context)).Throws<SimulationException>();
    }

    [Test]
    public async Task EmptyArraysOtherThanContextsAreValid()
    {
        var content = Load("""{"schemaVersion":1,"definitions":[],"placements":[],"contexts":["ground"],"materials":[],"restrictions":[],"connections":[]}""");

        await Assert.That(content.Placements.Count).IsEqualTo(0);
        await Assert.That(content.TryGetMaterial(content.Context("ground"), 0, 0, out _)).IsFalse();
        await Assert.That(content.IsRestricted(content.Context("ground"), 0, 0)).IsFalse();
    }

    /// <summary>One defect each; the path is property names and array indices into the valid manifest.</summary>
    [Test]
    [Arguments("schemaVersion", "2")]
    [Arguments("definitions", null)]
    [Arguments("connections", "{}")]
    [Arguments("definitions/0/id", "\"\"")]
    [Arguments("definitions/0/packages/top", "\"../outside\"")]
    [Arguments("definitions/0/packages/top", "\"assets/../../outside\"")]
    [Arguments("definitions/0/packages/top", "\"/rooted\"")]
    [Arguments("definitions/0/packages/top", "\"C:/rooted\"")]
    [Arguments("definitions/0/packages/iso", "\"assets\\\\grass\"")]
    [Arguments("placements/1/id", "\"p1\"")]
    [Arguments("placements/0/definition", "\"Grass\"")]
    [Arguments("placements/0/x", "1.5")]
    [Arguments("placements/0/y", "2147483648")]
    [Arguments("placements/0/z", null)]
    [Arguments("placements/0/yaw", "360")]
    [Arguments("placements/0/yaw", "-1")]
    [Arguments("placements/0/yaw", "\"0\"")]
    [Arguments("contexts", "[]")]
    [Arguments("contexts", "[\"bridge\"]")]
    [Arguments("contexts/1", "\"ground\"")]
    [Arguments("materials/0/context", "\"cellar\"")]
    [Arguments("materials/0/material", "\"\"")]
    [Arguments("materials/0/maxX", "-200")]
    [Arguments("materials/2/minX", "99")]
    [Arguments("restrictions/0/context", "\"cellar\"")]
    [Arguments("restrictions/0/maxZ", "-1")]
    [Arguments("connections/1/id", "\"stairs\"")]
    [Arguments("connections/0/to/context", "\"cellar\"")]
    [Arguments("connections/0/from/y", null)]
    [Arguments("connections/0/bidirectional", null)]
    [Arguments("connections/0/bidirectional", "1")]
    public async Task InvalidContentIsRefused(string path, string? replacement)
    {
        var manifest = JsonNode.Parse(Valid)!;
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
        else if (parent is JsonArray array)
        {
            array[int.Parse(steps[^1])] = JsonNode.Parse(replacement);
        }
        else
        {
            parent[steps[^1]] = JsonNode.Parse(replacement);
        }

        var failure = await Assert.That(() => Load(manifest.ToJsonString())).Throws<SimulationException>();
        await Assert.That(failure!.Code).IsEqualTo("terrain.invalid");
    }

    [Test]
    [Arguments("not json")]
    [Arguments("[]")]
    [Arguments("""{"schemaVersion":1,"schemaVersion":1,"definitions":[],"placements":[],"contexts":["ground"],"materials":[],"restrictions":[],"connections":[]}""")]
    public async Task MalformedDocumentsAreRefused(string manifest) =>
        await Assert.That(() => Load(manifest)).Throws<SimulationException>();

    /// <summary>The region tree answers and rejects exactly as a scan of every rectangle does.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task ManyRegionsAgreeWithAScan(int seed)
    {
        var random = new Random(seed);
        var materials = new List<(int X0, int Z0, int X1, int Z1, int Material)>();
        var restrictions = new List<(int X0, int Z0, int X1, int Z1)>();

        // Materials live in separate vertical bands, so only same-material rectangles overlap.
        for (var i = 0; i < 600; i++)
        {
            var material = random.Next(6);
            var x = (material * 1000) + random.Next(900);
            var z = random.Next(-3000, 3000);
            materials.Add((x, z, x + random.Next(1, 101), z + random.Next(1, i % 50 == 0 ? 4000 : 200), material));
            var rx = random.Next(-200, 6000);
            var rz = random.Next(-3000, 3000);
            restrictions.Add((rx, rz, rx + random.Next(1, 120), rz + random.Next(1, 120)));
        }

        string Manifest(IEnumerable<(int X0, int Z0, int X1, int Z1, int Material)> regions) =>
            $$"""{"schemaVersion":1,"definitions":[],"placements":[],"contexts":["ground"],"connections":[],"materials":[{{string.Join(',', regions.Select(r => $$"""{"context":"ground","material":"m{{r.Material}}","minX":{{r.X0}},"minZ":{{r.Z0}},"maxX":{{r.X1}},"maxZ":{{r.Z1}}}"""))}}],"restrictions":[{{string.Join(',', restrictions.Select(r => $$"""{"context":"ground","minX":{{r.X0}},"minZ":{{r.Z0}},"maxX":{{r.X1}},"maxZ":{{r.Z1}}}"""))}}]}""";

        var content = Load(Manifest(materials));
        var ground = content.Context("ground");
        var wrong = 0;
        var found = 0;
        for (var i = 0; i < 4000; i++)
        {
            // Half the probes sit on authored corners, where half openness matters.
            var (x, z) = (random.Next(-300, 6200), random.Next(-3300, 3300));
            if (i % 2 == 0)
            {
                var r = materials[random.Next(materials.Count)];
                (x, z) = (i % 4 == 0 ? r.X0 : r.X1, i % 8 < 4 ? r.Z0 : r.Z1);
            }

            var expected = materials.Where(r => x >= r.X0 && x < r.X1 && z >= r.Z0 && z < r.Z1).Select(r => $"m{r.Material}").FirstOrDefault();
            var actual = content.TryGetMaterial(ground, x, z, out var material) ? material : null;
            var restricted = restrictions.Any(r => x >= r.X0 && x < r.X1 && z >= r.Z0 && z < r.Z1);
            wrong += actual != expected || content.IsRestricted(ground, x, z) != restricted ? 1 : 0;
            found += expected is null ? 0 : 1;
        }

        await Assert.That(wrong).IsEqualTo(0);
        await Assert.That(found).IsGreaterThan(200);

        // One foreign rectangle over any authored one is refused, wherever it sits in the tree.
        for (var i = 0; i < 20; i++)
        {
            var under = materials[random.Next(materials.Count)];
            var intruder = (under.X1 - 1, under.Z1 - 1, under.X1 + 5, under.Z1 + 5, under.Material == 0 ? 1 : 0);
            await Assert.That(() => Load(Manifest(materials.Append(intruder)))).Throws<SimulationException>();
        }
    }

    [Test]
    public async Task WarmedSemanticQueriesAllocateNothing()
    {
        var content = Load(Valid);
        var ground = content.Context("ground");

        int Query()
        {
            var hits = 0;
            for (var i = 0; i < 10_000; i++)
            {
                hits += content.TryGetMaterial(ground, (i % 500) - 250, (i % 300) - 150, out _) ? 1 : 0;
                hits += content.IsRestricted(ground, (i % 500) - 250, (i % 300) - 150) ? 1 : 0;
            }

            return hits;
        }

        Query();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var hits = Query();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        await Assert.That(hits).IsGreaterThan(0);
        await Assert.That(allocated).IsEqualTo(0);
    }

    private static TerrainContent Load(string manifest)
    {
        var path = Path.Combine(Path.GetTempPath(), $"terrain-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, manifest);
        try
        {
            return TerrainContent.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
