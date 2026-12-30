namespace Engine.Simulation.Tests;

/// <summary>
/// Queries against a brute force that shares nothing with the engine but the catalog: it places every occupied
/// cell as a world polygon with its own transform and intersects polygons by clipping.
/// </summary>
public sealed class SpatialOracleTests
{
    private static readonly string[] Names = ["crate", "ell", "beam", "pillars", "huge", "door"];

    [Test]
    [Arguments(1, 400, 900)]
    [Arguments(2, 75, 700)]
    [Arguments(3, 5000, 1500)]
    public async Task OccupancyAndRangeQueriesAgreeWithBruteForceThroughChurn(int seed, int cellSize, int spread)
    {
        var random = new Random(seed);
        var yard = new Yard(cellSize);
        var live = new Dictionary<EntityId, SpatialBody>();
        SpatialBody Any() => Yard.At(
            Names[random.Next(random.Next(20) == 0 ? Names.Length : 4)],
            random.Next(-spread, spread),
            random.Next(-spread, spread),
            random.Next(4) == 0 ? 90 * random.Next(4) : random.NextSingle() * 360,
            random.Next(8) == 0 ? random.Next(-400, 400) : 0);

        for (var i = 0; i < 60; i++)
        {
            var body = Any();
            live.Add(yard.Spawn(body), body);
        }

        var missed = new List<string>();
        var checkedOverlaps = 0;
        for (var round = 0; round < 12; round++)
        {
            // Moves, removals and reuse of freed slots, immediate and atomic.
            for (var i = 0; i < 8; i++)
            {
                var id = live.Keys.ElementAt(random.Next(live.Count));
                var body = Any();
                if (random.Next(3) == 0)
                {
                    yard.Run((y, context) => context.DestroyEntity(id));
                    live.Remove(id);
                    live.Add(yard.Spawn(body), body);
                }
                else
                {
                    yard.Run((y, context) => context.Write(y.Bodies).Set(id, body));
                    live[id] = body;
                }
            }

            for (var probe = 0; probe < 6; probe++)
            {
                // Half the probes start beside an existing body, where near misses and contacts are.
                var candidate = Any();
                if (probe % 2 == 0)
                {
                    var near0 = live.Values.ElementAt(random.Next(live.Count));
                    candidate = candidate with
                    {
                        Position = new WorldPosition(near0.Position.X + (25 * random.Next(-6, 7)), near0.Position.Y, near0.Position.Z + (25 * random.Next(-6, 7))),
                    };
                }

                var (role, other) = (random.Next(5) == 0 ? Yard.Cover : Yard.Solid, random.Next(5) == 0 ? Yard.Cover : Yard.Solid);
                var found = yard.Overlapping(candidate, role, other);
                await Assert.That(found.Distinct().Count()).IsEqualTo(found.Length);
                foreach (var (id, body) in live)
                {
                    var area = Brute.OverlapArea(candidate, role, body, other);
                    var reported = found.Contains(id);
                    checkedOverlaps += reported ? 1 : 0;
                    if ((area > 1e-2 && !reported) || (area < 1e-9 && reported))
                    {
                        missed.Add($"overlap round {round}: {candidate} vs {body}: area {area}, reported {reported}");
                    }
                }

                var (cx, cz, half) = (random.Next(-spread, spread), random.Next(-spread, spread), random.Next(1, spread));
                var near = yard.Near(cx, cz, half);
                var radial = yard.Run((y, context) =>
                {
                    context.Spatial(y.Bodies).QueryRadius(new WorldPosition(cx, 0, cz), half, y.Results);
                    return y.Results.Items.ToArray();
                });
                await Assert.That(near.Distinct().Count()).IsEqualTo(near.Length);
                await Assert.That(radial.Distinct().Count()).IsEqualTo(radial.Length);
                foreach (var (id, body) in live)
                {
                    var (minX, minZ, maxX, maxZ) = Brute.Extent(body);
                    var gap = Math.Max(Math.Max(minX - (cx + half), cx - half - maxX), Math.Max(minZ - (cz + half), cz - half - maxZ));
                    var distance = Math.Sqrt(Math.Pow(Math.Max(0, Math.Max(minX - cx, cx - maxX)), 2) + Math.Pow(Math.Max(0, Math.Max(minZ - cz, cz - maxZ)), 2));

                    // Bounds are conservative to the centimetre, never short.
                    if ((gap <= 0 && !near.Contains(id)) || (gap > 1.001 && near.Contains(id)) ||
                        (distance <= half && !radial.Contains(id)) || (distance > half + 1.5 && radial.Contains(id)))
                    {
                        missed.Add($"range round {round}: {body}: gap {gap}, distance {distance}");
                    }
                }
            }
        }

        await Assert.That(missed).IsEmpty();
        await Assert.That(checkedOverlaps).IsGreaterThan(20);
        foreach (var id in live.Keys)
        {
            yard.Run((y, context) => context.DestroyEntity(id));
        }

        var statistics = yard.Statistics;
        await Assert.That((statistics.Members, statistics.Memberships, statistics.OccupiedCells, statistics.OversizeMembers)).IsEqualTo((0, 0, 0, 0));
    }

    [Test]
    [Arguments(0f)]
    [Arguments(90f)]
    [Arguments(180f)]
    [Arguments(270f)]
    public async Task BoundaryContactIsNotOverlapAndOneCentimetreIs(float yaw)
    {
        var yard = new Yard();
        var fixedCrate = yard.Spawn(Yard.At("crate", -1000, -1000));

        foreach (var (dx, dz) in new[] { (100, 0), (-100, 0), (0, 100), (0, -100), (100, 100) })
        {
            await Assert.That(yard.Overlapping(Yard.At("crate", -1000 + dx, -1000 + dz, yaw))).IsEmpty();
        }

        await Assert.That(yard.Overlapping(Yard.At("crate", -901, -1000, yaw))).IsEquivalentTo([fixedCrate]);
        await Assert.That(yard.Overlapping(Yard.At("crate", -1000, -1099, yaw))).IsEquivalentTo([fixedCrate]);
    }

    [Test]
    public async Task ElevationSeparatesAndThinRotatedGeometryIsNotMissed()
    {
        var yard = new Yard();

        // The beam is 1 cm thick at 2 to 2.5 m: it passes over a crate and hits a pillar.
        var beam = yard.Spawn(Yard.At("beam", 0, 0, 30));
        await Assert.That(yard.Overlapping(Yard.At("crate", 0, 0))).IsEmpty();
        await Assert.That(yard.Overlapping(Yard.At("crate", 0, 0, y: 100))).IsEmpty(); // top touches the beam at 2 m
        await Assert.That(yard.Overlapping(Yard.At("crate", 0, 0, y: 101))).IsEquivalentTo([beam]);
        await Assert.That(yard.Overlapping(Yard.At("crate", 0, 0, y: 250))).IsEmpty();
        await Assert.That(yard.Overlapping(Yard.At("crate", 0, 0, 45, y: 101))).IsEquivalentTo([beam]);
    }

    private static class Brute
    {
        public static (double MinX, double MinZ, double MaxX, double MaxZ) Extent(SpatialBody body)
        {
            var state = Yard.Catalog.Definitions[body.Definition.Value - 1].States[body.State];
            var points = new List<(double X, double Z)>();
            foreach (var x in new[] { state.Bounds.X.Min * 100, state.Bounds.X.Max * 100 })
            {
                foreach (var z in new[] { state.Bounds.Z.Min * 100, state.Bounds.Z.Max * 100 })
                {
                    points.Add(Place(body, x, z));
                }
            }

            foreach (var geometry in state.Geometry)
            {
                points.AddRange(Cells(body, geometry).SelectMany(c => c));
            }

            // The engine bounds the local rectangle of everything before rotating it.
            var local = points.Select(p => Unplace(body, p.X, p.Z)).ToList();
            var corners = new[]
            {
                Place(body, local.Min(p => p.X), local.Min(p => p.Z)), Place(body, local.Max(p => p.X), local.Min(p => p.Z)),
                Place(body, local.Min(p => p.X), local.Max(p => p.Z)), Place(body, local.Max(p => p.X), local.Max(p => p.Z)),
            };
            return (corners.Min(p => p.X), corners.Min(p => p.Z), corners.Max(p => p.X), corners.Max(p => p.Z));
        }

        public static double OverlapArea(SpatialBody a, int roleA, SpatialBody b, int roleB)
        {
            var first = Geometry(a, roleA);
            var second = Geometry(b, roleB);
            if (first.Mask is null || second.Mask is null)
            {
                return 0;
            }

            var height = Math.Min(a.Position.Y + (first.Elevation.Max * 100), b.Position.Y + (second.Elevation.Max * 100)) -
                Math.Max(a.Position.Y + (first.Elevation.Min * 100), b.Position.Y + (second.Elevation.Min * 100));
            if (height <= 1e-4)
            {
                return 0;
            }

            var others = Cells(b, second).ToList();
            var area = 0.0;
            foreach (var cell in Cells(a, first))
            {
                foreach (var other in others)
                {
                    // Cheap rejection of far cells; both are squares.
                    if (Math.Abs(cell[0].X - other[0].X) > 15000 || Math.Abs(cell[0].Z - other[0].Z) > 15000)
                    {
                        continue;
                    }

                    area += Area(Clip(cell, other));
                    if (area > 1)
                    {
                        return area;
                    }
                }
            }

            return area;
        }

        private static RoleGeometry Geometry(SpatialBody body, int role) =>
            Yard.Catalog.Definitions[body.Definition.Value - 1].States[body.State].Geometry.Single(g => g.Role == Yard.Catalog.Roles[role]);

        private static (double X, double Z) Place(SpatialBody body, double x, double z)
        {
            var angle = body.Yaw.Degrees * Math.PI / 180;
            return (body.Position.X + (x * Math.Cos(angle)) + (z * Math.Sin(angle)), body.Position.Z - (x * Math.Sin(angle)) + (z * Math.Cos(angle)));
        }

        private static (double X, double Z) Unplace(SpatialBody body, double x, double z)
        {
            var angle = body.Yaw.Degrees * Math.PI / 180;
            var (dx, dz) = (x - body.Position.X, z - body.Position.Z);
            return ((dx * Math.Cos(angle)) - (dz * Math.Sin(angle)), (dx * Math.Sin(angle)) + (dz * Math.Cos(angle)));
        }

        private static IEnumerable<(double X, double Z)[]> Cells(SpatialBody body, RoleGeometry geometry)
        {
            if (geometry.Mask is not { } mask)
            {
                yield break;
            }

            var size = mask.CellSizeMeters * 100;
            for (var row = 0; row < mask.Height; row++)
            {
                for (var column = 0; column < mask.Width; column++)
                {
                    if (mask.IsSet(column, row))
                    {
                        var (x, z) = ((mask.OffsetX + column) * size, (mask.OffsetZ + row) * size);
                        yield return [Place(body, x, z), Place(body, x + size, z), Place(body, x + size, z + size), Place(body, x, z + size)];
                    }
                }
            }
        }

        /// <summary>Sutherland-Hodgman against a convex polygon of the same winding.</summary>
        private static List<(double X, double Z)> Clip((double X, double Z)[] subject, (double X, double Z)[] clip)
        {
            var output = subject.ToList();
            var winding = Math.Sign(Signed(clip));
            for (var i = 0; i < clip.Length && output.Count > 0; i++)
            {
                var (a, b) = (clip[i], clip[(i + 1) % clip.Length]);
                double Side((double X, double Z) p) => winding * (((b.X - a.X) * (p.Z - a.Z)) - ((b.Z - a.Z) * (p.X - a.X)));
                var input = output;
                output = [];
                for (var j = 0; j < input.Count; j++)
                {
                    var (p, q) = (input[j], input[(j + 1) % input.Count]);
                    var (sp, sq) = (Side(p), Side(q));
                    if (sp >= 0)
                    {
                        output.Add(p);
                    }

                    if (sp * sq < 0)
                    {
                        var t = sp / (sp - sq);
                        output.Add((p.X + (t * (q.X - p.X)), p.Z + (t * (q.Z - p.Z))));
                    }
                }
            }

            return output;
        }

        private static double Area(IReadOnlyList<(double X, double Z)> polygon) => Math.Abs(Signed(polygon));

        // Relative to the first vertex, so that large coordinates do not cancel.
        private static double Signed(IReadOnlyList<(double X, double Z)> polygon)
        {
            var sum = 0.0;
            for (var i = 1; i + 1 < polygon.Count; i++)
            {
                sum += ((polygon[i].X - polygon[0].X) * (polygon[i + 1].Z - polygon[0].Z)) - ((polygon[i + 1].X - polygon[0].X) * (polygon[i].Z - polygon[0].Z));
            }

            return sum / 2;
        }
    }
}
