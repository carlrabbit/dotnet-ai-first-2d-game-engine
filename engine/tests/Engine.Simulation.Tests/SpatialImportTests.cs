using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Engine.Simulation.Producer;

namespace Engine.Simulation.Tests;

/// <summary>The headless import of committed packages produced by the pinned producer, and of broken ones.</summary>
public sealed class SpatialImportTests
{
    private static readonly string Fixtures = FindFixtures();

    private static readonly RoleSelection[] Roles =
        [new("walls", "walls"), new("footprint", "footprint"), new("porch", "porch"), new("none", null)];

    [Test]
    public async Task TheProducersBuildingSurveyImportsWithItsRolesAndBounds()
    {
        var package = ProducerPackage.Load(Path.Combine(Fixtures, "shell_survey"));

        var state = package.State(new SampleSelection("standing", 1, Roles));

        await Assert.That(package.MapNames).IsEquivalentTo(["footprint", "walls", "porch"]);
        await Assert.That(state.Bounds).IsEqualTo(new LocalBox(new(-2.25, 2.25), new(-0.05, 2.65), new(-1.75, 1.75)));
        var walls = state.Geometry[0].Mask!;
        await Assert.That((walls.CellSizeMeters, walls.OffsetX, walls.OffsetZ, walls.Width, walls.Height, walls.Count))
            .IsEqualTo((0.25, -8, -6, 16, 12, 48));
        await Assert.That(walls.IsSet(0, 0)).IsTrue();
        await Assert.That(walls.IsSet(5, 5)).IsFalse();
        await Assert.That(state.Geometry[3].Mask).IsNull();

        // The porch region lies beyond the authored bounds: the broad phase still finds it.
        var yard = Survey(state, out var catalog, out var bodies);
        var house = yard.Setup(context => Place(context, bodies, new(new(0, 0, 0), new Yaw(0), catalog.Id("house"))));
        var found = yard.Execute(Operation.Define<int, int>("porch", AccessSet.Of(Access.Read(bodies)), (context, _) =>
        {
            var results = new SpatialResults();
            context.Spatial(bodies).Query(new SpatialArea(-10, 290, 10, 299), results);
            return results.Count;
        }), 0);
        await Assert.That(house.IsNone).IsFalse();
        await Assert.That(found).IsEqualTo(1);
    }

    /// <summary>
    /// The producer also surveyed the building turned by 37 degrees. Placing the neutral geometry at yaw 37
    /// must cover every cell the producer occupies there; the opposite sense must not.
    /// </summary>
    [Test]
    public async Task FreeYawAgreesWithTheProducersTurnedSample()
    {
        var package = ProducerPackage.Load(Path.Combine(Fixtures, "shell_survey"));
        var neutral = package.State(new SampleSelection("neutral", 1, Roles));
        var turned = package.State(new SampleSelection("turned", 1, Roles) { OrientationIndex = 1, BakedYawDegrees = 37 });

        for (var role = 0; role < 3; role++)
        {
            await Assert.That(Uncovered(neutral, turned.Geometry[role].Mask!, role, 37)).IsEqualTo(0);
            await Assert.That(Uncovered(neutral, turned.Geometry[role].Mask!, role, -37)).IsGreaterThan(5);
        }
    }

    [Test]
    public async Task APreRotatedSampleNeedsItsDeclaredYawAndIsNotTurnedTwice()
    {
        var package = ProducerPackage.Load(Path.Combine(Fixtures, "shell_survey"));
        var turned = new SampleSelection("turned", 1, Roles) { OrientationIndex = 1 };

        await Assert.That(() => package.State(turned)).Throws<SimulationException>();
        await Assert.That(() => package.State(turned with { BakedYawDegrees = -37 })).Throws<SimulationException>();
        await Assert.That(() => package.State(new SampleSelection("neutral", 1, Roles) { BakedYawDegrees = 37 })).Throws<SimulationException>();

        // Registered at 37, a body facing 37 occupies exactly the produced turned cells: a one centimetre
        // probe at every cell centre hits it where the produced map is set and nowhere else.
        var state = package.State(turned with { BakedYawDegrees = 37 });
        var mask = state.Geometry[0].Mask!;
        var dot = new PhysicalState("dot", 0, new LocalBox(new(0, 0.01), new(-1, 3), new(0, 0.01)), [new RoleGeometry("walls", GroundMask.FromRows(0.01, 0, 0, "#"), new(-1, 3))]);
        var house = state with { Geometry = [state.Geometry[0]] };
        var catalog = new PhysicalCatalog(["walls"], [new PhysicalDefinition("house", [house]), new PhysicalDefinition("dot", [dot])]);
        var world = new SimulationWorld();
        var bodies = world.RegisterSpatial("bodies", catalog);
        world.Setup(context => Place(context, bodies, new SpatialBody(default, new Yaw(37), catalog.Id("house"))));
        var disagreements = world.Execute(Operation.Define<int, int>("probe", AccessSet.Of(Access.Read(bodies)), (context, _) =>
        {
            var results = new SpatialResults();
            var wrong = 0;
            for (var row = 0; row < mask.Height; row++)
            {
                for (var column = 0; column < mask.Width; column++)
                {
                    var centre = new WorldPosition(((mask.OffsetX + column) * 25) + 12, 0, ((mask.OffsetZ + row) * 25) + 12);
                    context.Spatial(bodies).FindOverlaps(new SpatialBody(centre, new Yaw(0), catalog.Id("dot")), 0, 0, results);
                    wrong += (results.Count == 1) == mask.IsSet(column, row) ? 0 : 1;
                }
            }

            return wrong;
        }), 0);
        await Assert.That(disagreements).IsEqualTo(0);
    }

    [Test]
    public async Task EmptyMapsAreValidAndMissingOnesAreNotSilentlyEmpty()
    {
        using var copy = new Copy("barricade_top");
        copy.Edit(manifest =>
        {
            var entry = manifest["spatial"]!["maps"]![0]!["entries"]![0]!;
            entry["path"] = null;
            entry["width"] = 0;
            entry["height"] = 0;
            entry["cells"] = 0;
        });
        var package = ProducerPackage.Load(copy.Directory);

        var state = package.State(new SampleSelection("s", 0, [new RoleSelection("solid", "solid")]));

        await Assert.That(state.Geometry[0].Mask!.Count).IsEqualTo(0);
        await Assert.That(() => package.State(new SampleSelection("s", 0, [new RoleSelection("solid", "absent")]))).Throws<SimulationException>();
        await Assert.That(() => package.State(new SampleSelection("s", 0, []) { TimeIndex = 3 })).Throws<SimulationException>();
        await Assert.That(() => new PhysicalCatalog(["solid"], [new PhysicalDefinition("d", [package.State(new SampleSelection("s", 0, []))])]))
            .Throws<SimulationException>();
    }

    [Test]
    [Arguments("schema")]
    [Arguments("units")]
    [Arguments("axes")]
    [Arguments("cell-size")]
    [Arguments("cells")]
    [Arguments("width")]
    [Arguments("offset")]
    [Arguments("traversal")]
    [Arguments("rooted")]
    [Arguments("missing-image")]
    [Arguments("gray-pixel")]
    [Arguments("empty-with-image")]
    [Arguments("time-reference")]
    [Arguments("component-reference")]
    [Arguments("bounds")]
    [Arguments("not-json")]
    public async Task MalformedPackagesAreRefused(string defect)
    {
        using var copy = new Copy("barricade_top");
        copy.Edit(manifest =>
        {
            var spatial = manifest["spatial"]!;
            var map = spatial["maps"]![0]!;
            var entry = map["entries"]![0]!;
            switch (defect)
            {
                case "schema": manifest["schemaVersion"] = 2; break;
                case "units": spatial["units"] = "feet"; break;
                case "axes": map["axes"]!["row"] = "-z"; break;
                case "cell-size": map["cellSizeMeters"] = 0; break;
                case "cells": entry["cells"] = entry["cells"]!.GetValue<int>() + 1; break;
                case "width": entry["width"] = entry["width"]!.GetValue<int>() + 1; break;
                case "offset": entry["offset"] = new JsonArray(1); break;
                case "traversal": entry["path"] = "maps/../../x.png"; break;
                case "rooted": entry["path"] = Path.Combine(copy.Directory, entry["path"]!.GetValue<string>()); break;
                case "missing-image": entry["path"] = "maps/none.png"; break;
                case "gray-pixel":
                    var width = entry["width"]!.GetValue<int>();
                    var height = entry["height"]!.GetValue<int>();
                    var pixels = new byte[width * height * 4];
                    pixels.AsSpan(0, 4).Fill(128);
                    File.WriteAllBytes(Path.Combine(copy.Directory, entry["path"]!.GetValue<string>()), Png(width, height, pixels));
                    break;
                case "empty-with-image": entry["cells"] = 0; break;
                case "time-reference": entry["timeIndex"] = 4; break;
                case "component-reference": map["componentIds"] = new JsonArray(77); break;
                case "bounds": spatial["samples"]![0]!["components"]![0]!["bounds"]!["min"] = new JsonArray(100, 0, 0); break;
                default: break;
            }
        });
        if (defect == "not-json")
        {
            File.WriteAllText(Path.Combine(copy.Directory, "manifest.json"), "{");
        }

        await Assert.That(() => ProducerPackage.Load(copy.Directory)).Throws<SimulationException>();
    }

    /// <summary>
    /// A produced package with a ground map and a sprite map of the same barricade. The producer lists them
    /// apart; only the ground map is physical, and it equals the one of the ground-only package.
    /// </summary>
    [Test]
    public async Task APackageWithSpriteMapsImportsOnlyItsGroundMaps()
    {
        var directory = Path.Combine(Fixtures, "barricade_mixed");
        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")))!;
        await Assert.That(manifest["visual"]!["maps"]![0]!["name"]!.GetValue<string>()).IsEqualTo("outline");
        await Assert.That(manifest["visual"]!["maps"]![0]!["entries"]![0]!["cells"]!.GetValue<int>()).IsGreaterThan(0);
        var selection = new SampleSelection("s", 0, [new RoleSelection("solid", "solid")]);

        var package = ProducerPackage.Load(directory);
        var mixed = package.State(selection).Geometry[0].Mask!;
        var groundOnly = ProducerPackage.Load(Path.Combine(Fixtures, "barricade_top")).State(selection).Geometry[0].Mask!;

        await Assert.That(package.MapNames).IsEquivalentTo(["solid"]);
        await Assert.That((mixed.CellSizeMeters, mixed.OffsetX, mixed.OffsetZ, mixed.Width, mixed.Height, mixed.Count))
            .IsEqualTo((groundOnly.CellSizeMeters, groundOnly.OffsetX, groundOnly.OffsetZ, groundOnly.Width, groundOnly.Height, groundOnly.Count));
        await Assert.That(() => package.State(new SampleSelection("s", 0, [new RoleSelection("solid", "outline")]))).Throws<SimulationException>();
    }

    [Test]
    [Arguments(0.0, 0.0)]
    [Arguments(0.0, 2.0)]
    [Arguments(0.0, 1.000001)]
    [Arguments(0.6, 0.6)]
    public async Task AnOrientationThatIsNotAUnitQuaternionIsRefused(double y, double w)
    {
        using var copy = new Copy("barricade_top");
        copy.Edit(manifest => manifest["orientations"]![0]!["orientation"] = new JsonArray(0, y, 0, w));

        await Assert.That(() => ProducerPackage.Load(copy.Directory)).Throws<SimulationException>();
    }

    [Test]
    public async Task ProducerRoundingKeepsAnOrientationValid()
    {
        using var copy = new Copy("barricade_top");
        copy.Edit(manifest => manifest["orientations"]![0]!["orientation"] = new JsonArray(0, 0, 0, 0.999999999));

        var state = ProducerPackage.Load(copy.Directory).State(new SampleSelection("s", 0, [new RoleSelection("solid", "solid")]));

        await Assert.That(state.BakedYawDegrees).IsEqualTo(0f);
    }

    [Test]
    [Arguments(float.NaN)]
    [Arguments(float.PositiveInfinity)]
    [Arguments(float.NegativeInfinity)]
    public async Task ANonFiniteBakedYawIsRefused(float yaw)
    {
        var package = ProducerPackage.Load(Path.Combine(Fixtures, "shell_survey"));

        foreach (var orientation in new[] { 0, 1 })
        {
            var selection = new SampleSelection("s", 1, Roles) { OrientationIndex = orientation, BakedYawDegrees = yaw };
            await Assert.That(() => package.State(selection)).Throws<SimulationException>();
        }
    }

    [Test]
    [Arguments(0, 1)]
    [Arguments(1, 0)]
    [Arguments(0, int.MaxValue)]
    [Arguments(int.MaxValue, 0)]
    [Arguments(int.MaxValue, 1)]
    [Arguments(65536, 65536)]
    [Arguments(GroundMask.MaxCells + 1, 1)]
    [Arguments(-1, -1)]
    public async Task InvalidMapDimensionsAreRefused(int width, int height)
    {
        await Assert.That(() => GroundMask.Create(1, 0, 0, width, height, static (_, _) => true)).Throws<ArgumentOutOfRangeException>();

        using var copy = new Copy("barricade_top");
        copy.Edit(manifest =>
        {
            var entry = manifest["spatial"]!["maps"]![0]!["entries"]![0]!;
            entry["width"] = width;
            entry["height"] = height;
        });
        await Assert.That(() => ProducerPackage.Load(copy.Directory)).Throws<SimulationException>();
    }

    [Test]
    public async Task TheSmallestAndWidestMapsAreAccepted()
    {
        var empty = GroundMask.Create(1, 0, 0, 0, 0, static (_, _) => true);
        var widest = GroundMask.Create(1, 0, 0, GroundMask.MaxCells, 1, static (column, _) => column == GroundMask.MaxCells - 1);

        await Assert.That((empty.Count, empty.ByteSize)).IsEqualTo((0, 0L));
        await Assert.That((widest.Count, widest.ByteSize)).IsEqualTo((1, (long)GroundMask.MaxCells / 8));
        await Assert.That(widest.IsSet(GroundMask.MaxCells - 1, 0)).IsTrue();
        await Assert.That(() => GroundMask.FromRows(1, 0, 0, "", "")).Throws<ArgumentOutOfRangeException>();
    }

    private static SimulationWorld Survey(PhysicalState state, out PhysicalCatalog catalog, out ComponentStore<SpatialBody> bodies)
    {
        var roles = state.Geometry.Select(g => g.Role).ToArray();
        catalog = new PhysicalCatalog(roles, [new PhysicalDefinition("house", [state])]);
        var world = new SimulationWorld();
        bodies = world.RegisterSpatial("bodies", catalog);
        return world;
    }

    private static EntityId Place(SimContext context, ComponentStore<SpatialBody> bodies, SpatialBody body)
    {
        var id = context.CreateEntity();
        context.Write(bodies).Add(id, body);
        return id;
    }

    /// <summary>Cells of the producer's turned map that no cell of the turned neutral geometry shares area with.</summary>
    private static int Uncovered(PhysicalState neutral, GroundMask expected, int role, double yaw)
    {
        var mask = neutral.Geometry[role].Mask!;
        var (sin, cos) = Math.SinCos(yaw * Math.PI / 180);
        var cell = mask.CellSizeMeters;
        var uncovered = 0;
        for (var row = 0; row < expected.Height; row++)
        {
            for (var column = 0; column < expected.Width; column++)
            {
                if (!expected.IsSet(column, row))
                {
                    continue;
                }

                // Undo the turn on the produced cell, then clip it against every neutral cell.
                var turned = new (double X, double Z)[4];
                for (var corner = 0; corner < 4; corner++)
                {
                    var x = (expected.OffsetX + column + (corner is 1 or 2 ? 1 : 0)) * cell;
                    var z = (expected.OffsetZ + row + (corner >= 2 ? 1 : 0)) * cell;
                    turned[corner] = ((x * cos) - (z * sin), (x * sin) + (z * cos));
                }

                var covered = false;
                for (var k = 0; k < mask.Height && !covered; k++)
                {
                    for (var i = 0; i < mask.Width && !covered; i++)
                    {
                        covered = mask.IsSet(i, k) && AreaInside(turned, (mask.OffsetX + i) * cell, (mask.OffsetZ + k) * cell, cell) > 1e-9;
                    }
                }

                uncovered += covered ? 0 : 1;
            }
        }

        return uncovered;
    }

    private static double AreaInside((double X, double Z)[] polygon, double minX, double minZ, double size)
    {
        var output = polygon.ToList();
        Func<(double X, double Z), double>[] sides = [p => p.X - minX, p => minX + size - p.X, p => p.Z - minZ, p => minZ + size - p.Z];
        foreach (var side in sides)
        {
            var input = output;
            output = [];
            for (var i = 0; i < input.Count; i++)
            {
                var (a, b) = (input[i], input[(i + 1) % input.Count]);
                var (sa, sb) = (side(a), side(b));
                if (sa >= 0)
                {
                    output.Add(a);
                }

                if (sa * sb < 0)
                {
                    var t = sa / (sa - sb);
                    output.Add((a.X + (t * (b.X - a.X)), a.Z + (t * (b.Z - a.Z))));
                }
            }
        }

        var sum = 0.0;
        for (var i = 1; i + 1 < output.Count; i++)
        {
            sum += ((output[i].X - output[0].X) * (output[i + 1].Z - output[0].Z)) - ((output[i + 1].X - output[0].X) * (output[i].Z - output[0].Z));
        }

        return Math.Abs(sum / 2);
    }

    private static string FindFixtures()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
        {
            var candidate = Path.Combine(at.FullName, "tests", "fixtures", "spatial");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/spatial was not found");
    }

    private static byte[] Png(int width, int height, byte[] rgba)
    {
        using var raw = new MemoryStream();
        using (var zlib = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgba, y * width * 4, width * 4);
            }
        }

        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 6);
        foreach (var (type, data) in new[] { ("IHDR", header), ("IDAT", raw.ToArray()), ("IEND", Array.Empty<byte>()) })
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            png.Write(length);
            png.Write(System.Text.Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]); // The decoder does not check the CRC.
        }

        return png.ToArray();
    }

    private sealed class Copy : IDisposable
    {
        public Copy(string fixture)
        {
            var source = Path.Combine(Fixtures, fixture);
            Directory = System.IO.Directory.CreateTempSubdirectory("m059-import-").FullName;
            foreach (var file in System.IO.Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(Directory, Path.GetRelativePath(source, file));
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        public string Directory { get; }

        public void Edit(Action<JsonNode> change)
        {
            var path = Path.Combine(Directory, "manifest.json");
            var manifest = JsonNode.Parse(File.ReadAllText(path))!;
            change(manifest);
            File.WriteAllText(path, manifest.ToJsonString());
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}
