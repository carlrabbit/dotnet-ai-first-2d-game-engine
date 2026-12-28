namespace Engine.Simulation.Tests;

/// <summary>Segment obstruction by bodies and static content.</summary>
public sealed class SightTests
{
    private static WorldPosition P(int x, int z, int y = 100) => new(x, y, z);

    private static SightWorld With(params SpatialBody[] bodies)
    {
        var world = new SightWorld();
        foreach (var body in bodies)
        {
            world.Spawn(body);
        }

        return world;
    }

    private static StaticPhysicalField Field(params SpatialBody[] bodies) => new(SightCatalog.Catalog, bodies);

    /// <summary>Mutable and static content of the same placement must agree on every case, both ways round.</summary>
    private static async Task Expect(bool blocked, SpatialBody body, WorldPosition from, WorldPosition to, int role = SightCatalog.Vision)
    {
        var world = With(body);
        var field = Field(body);
        var scratch = new SegmentScratch();
        foreach (var (a, b) in new[] { (from, to), (to, from) })
        {
            await Assert.That(world.Blocked(a, b, role)).IsEqualTo(blocked).Because($"mutable {a} to {b}");
            await Assert.That(field.IsObstructed(a, b, role, scratch)).IsEqualTo(blocked).Because($"static {a} to {b}");
        }
    }

    [Test]
    public async Task InteriorIntersectionBlocksAndExteriorContactDoesNot()
    {
        var block = SightCatalog.At("block", 0, 0); // [-50, 50] on X and Z, [0, 200] on Y
        await Expect(true, block, P(-200, 10), P(200, 10));
        await Expect(true, block, P(0, 10), P(200, 10)); // starts inside
        await Expect(true, block, P(49, 10), P(200, 10));
        await Expect(false, block, P(50, 10), P(200, 10)); // starts on a face, leaves
        await Expect(false, block, P(-200, 50), P(200, 50)); // along a face
        await Expect(false, block, P(-200, -50), P(200, -50));
        await Expect(false, block, P(50, -200), P(50, 200));
        await Expect(false, block, P(0, 100), P(100, 0)); // touches the corner (50, 50) only
        await Expect(false, block, P(-200, 51), P(200, 51));
        await Expect(true, block, P(-200, 49), P(200, 49));
    }

    [Test]
    public async Task SeamsBetweenOccupiedCellsOfOneMapAreInterior()
    {
        var block = SightCatalog.At("block", 0, 0);
        await Expect(true, block, P(-200, 0), P(200, 0)); // along the seam
        await Expect(true, block, P(0, -200), P(0, 200));
        await Expect(true, block, P(-200, -200), P(200, 200)); // through the inner corner
        await Expect(true, block, P(0, -10), P(0, 10)); // within the seam

        // Turned by a quarter and by an arbitrary angle the seam stays closed.
        await Expect(true, SightCatalog.At("block", 0, 0, 90), P(-200, 0), P(200, 0));
        await Expect(true, SightCatalog.At("block", 1000, 1000, 45), P(900, 900), P(1100, 1100));
    }

    [Test]
    public async Task DiagonalNeighboursAndConcaveCornersDoNotFillTheGap()
    {
        var diagonal = SightCatalog.At("diagonal", 0, 0); // cells [-50,0]x[-50,0] and [0,50]x[0,50]
        await Expect(false, diagonal, P(-100, 100), P(100, -100)); // through the shared corner into the gaps
        await Expect(true, diagonal, P(-100, -100), P(100, 100));
        await Expect(false, diagonal, P(0, -200), P(0, 200)); // exterior faces on both halves
        await Expect(false, diagonal, P(-200, 0), P(200, 0));

        var ell = SightCatalog.At("ell", 0, 0); // empty quadrant x in [0,50], z in [-50,0]
        await Expect(false, ell, P(1, -200), P(1, -1));
        await Expect(true, ell, P(0, -40), P(0, 40)); // the line continues from a face into a seam
        await Expect(false, ell, P(0, -200), P(0, -1)); // only the face part
        await Expect(false, ell, P(50, -200), P(50, -1));
    }

    [Test]
    public async Task HolesAreOpenAndTheirWallsAreNot()
    {
        var ring = SightCatalog.At("ring", 0, 0); // outer [-80,120], hole [-40,80]
        await Expect(false, ring, P(-30, -30), P(70, 70));
        await Expect(true, ring, P(0, 0), P(200, 0));
        await Expect(false, ring, P(-40, -40), P(80, -40)); // along the inner wall
        await Expect(true, ring, P(-60, -200), P(-60, 200)); // inside the wall
    }

    [Test]
    public async Task ZeroLengthIsClearAndVerticalSegmentsNeedFootprintAndElevation()
    {
        var block = SightCatalog.At("block", 0, 0);
        await Expect(false, block, P(10, 10), P(10, 10));
        await Expect(true, block, P(10, 10, 100), P(10, 10, 101));
        await Expect(true, block, P(10, 10, 500), P(10, 10, -500));
        await Expect(true, block, P(0, 0, 500), P(0, 0, 0)); // down the crossing of two seams
        await Expect(false, block, P(10, 10, 200), P(10, 10, 500)); // ends on top
        await Expect(false, block, P(10, 10, -100), P(10, 10, 0));
        await Expect(false, block, P(50, 10, -100), P(50, 10, 500)); // down an exterior face
        await Expect(false, block, P(90, 10, -100), P(90, 10, 500));
    }

    [Test]
    public async Task ElevationIntervalsAreOpenAtTheirFaces()
    {
        var slab = SightCatalog.At("slab", 0, 0); // 200 to 250 above its position
        await Expect(false, slab, P(-200, 10, 100), P(200, 10, 100));
        await Expect(false, slab, P(-200, 10, 200), P(200, 10, 200));
        await Expect(false, slab, P(-200, 10, 250), P(200, 10, 250));
        await Expect(true, slab, P(-200, 10, 201), P(200, 10, 201));
        await Expect(true, slab, P(-200, 10, 0), P(200, 10, 450));

        // Height follows the body.
        await Expect(true, SightCatalog.At("block", 0, 0, y: 1000), P(-200, 10, 1100), P(200, 10, 1100));
        await Expect(false, SightCatalog.At("block", 0, 0, y: 1000), P(-200, 10, 100), P(200, 10, 100));
    }

    [Test]
    public async Task RolesBakedYawAndStateSelectTheGeometry()
    {
        var table = SightCatalog.At("table", 0, 0);
        await Expect(false, table, P(-200, 10, 40), P(200, 10, 40), SightCatalog.Vision);
        await Expect(true, table, P(-200, 10, 40), P(200, 10, 40), SightCatalog.Movement);

        await Expect(true, SightCatalog.At("door", 0, 0), P(0, -100), P(0, 100));
        await Expect(false, SightCatalog.At("door", 0, 0, state: 1), P(0, -100), P(0, 100));
        await Expect(true, SightCatalog.At("door", 0, 0, state: 1), P(-100, 30), P(100, 30));

        // Geometry produced at 30 degrees lies along +X only when the body is at 30 degrees.
        await Expect(true, SightCatalog.At("baked", 0, 0, 30), P(200, -100, 50), P(200, 100, 50));
        await Expect(false, SightCatalog.At("baked", 0, 0), P(200, -100, 50), P(200, 100, 50));
    }

    [Test]
    public async Task OnlyNamedBodiesAreIgnoredAndContributionsAreNotMerged()
    {
        var world = new SightWorld();
        var near = world.Spawn(SightCatalog.At("block", 0, 0));
        var far = world.Spawn(SightCatalog.At("block", 300, 0));
        await Assert.That(world.Blocked(P(0, 0), P(300, 0))).IsTrue();
        await Assert.That(world.Blocked(P(0, 0), P(300, 0), ignore: near)).IsTrue();
        await Assert.That(world.Blocked(P(0, 0), P(300, 0), ignore: near, also: far)).IsFalse();

        // Two bodies side by side leave their common face a way through: no union is formed between them.
        var gap = With(SightCatalog.At("block", 0, -50), SightCatalog.At("block", 0, 50));
        await Assert.That(gap.Blocked(P(-200, 0), P(200, 0))).IsFalse();
        await Assert.That(Field(SightCatalog.At("block", 0, -50), SightCatalog.At("block", 0, 50))
            .IsObstructed(P(-200, 0), P(200, 0), SightCatalog.Vision, new SegmentScratch())).IsFalse();
    }

    [Test]
    public async Task ExtremeCoordinatesLongDiagonalsAndOversizeBodiesAreFound()
    {
        const int Far = int.MaxValue - 10_000;
        foreach (var x in new[] { -Far, Far })
        {
            await Expect(true, SightCatalog.At("block", x, x), P(x - 200, x + 10), P(x + 200, x + 10));
            await Expect(false, SightCatalog.At("block", x, x), P(x - 200, x + 50), P(x + 200, x + 50));
            await Expect(true, SightCatalog.At("block", x, x, 45), P(x - 200, x - 200), P(x + 200, x + 200));
        }

        // From one end of the representable world to the other: far more cells than bodies.
        var lone = With(SightCatalog.At("block", 0, 0));
        lone.Scratch.ResetCounters();
        await Assert.That(lone.Blocked(P(int.MinValue, int.MinValue), P(int.MaxValue, int.MaxValue))).IsTrue();
        await Assert.That(lone.Scratch.Scans).IsEqualTo(1L);
        await Assert.That(lone.Scratch.CellsVisited).IsEqualTo(0L);

        // A body over more cells than the index files is still found by every traversal.
        var huge = With(SightCatalog.At("huge", 0, 0));
        foreach (var i in Enumerable.Range(0, 70))
        {
            huge.Spawn(SightCatalog.At("block", 50_000 + (i * 500), 50_000));
        }

        await Assert.That(huge.Run((w, c) => c.Spatial(w.Bodies).Statistics.OversizeMembers)).IsEqualTo(1);
        huge.Scratch.ResetCounters();
        await Assert.That(huge.Blocked(P(-9_500, -20_000), P(-9_500, -7_000))).IsTrue();
        await Assert.That(huge.Scratch.Scans).IsEqualTo(0L);
    }

    [Test]
    public async Task StagedChangesAreSeenInsideTheScopeAndGoneAfterRollback()
    {
        var world = new SightWorld();
        var moved = world.Spawn(SightCatalog.At("block", 0, 0));
        var doomed = world.Spawn(SightCatalog.At("block", 1000, 0));
        var door = world.Spawn(SightCatalog.At("door", 2000, 0));
        (bool, bool, bool, bool) Look(SimContext context)
        {
            var spatial = context.Spatial(world.Bodies);
            var found = new bool[4];
            for (var i = 0; i < found.Length; i++)
            {
                found[i] = spatial.IsObstructed(P(i * 1000, -200), P(i * 1000, 200), SightCatalog.Vision, world.Scratch);
            }

            return (found[0], found[1], found[2], found[3]);
        }

        (bool, bool, bool, bool) staged = default;
        var result = world.Run((w, context) => context.Atomic(0, (scope, _) =>
        {
            var bodies = scope.Write(w.Bodies);
            bodies.Set(moved, SightCatalog.At("block", 3000, 0));
            scope.DestroyEntity(doomed);
            bodies.Set(door, SightCatalog.At("door", 2000, 0, state: 1));
            staged = Look(scope);
            return Decision.Reject("only looking");
        }));

        await Assert.That(result.IsCommitted).IsFalse();
        await Assert.That(staged).IsEqualTo((false, false, false, true));
        await Assert.That(world.Run((_, context) => Look(context))).IsEqualTo((true, true, true, false));
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task RandomSceneAgreesWithAWorldSpaceOracle(int seed)
    {
        var random = new Random(seed);
        var shapes = SightCatalog.Shapes.Where(s => s != "huge").ToArray();
        var bodies = Enumerable.Range(0, 140).Select(i => SightCatalog.At(
            i == 0 ? "huge" : shapes[random.Next(shapes.Length)],
            random.Next(-3000, 3000), random.Next(-3000, 3000),
            i % 3 == 0 ? 90 * random.Next(4) : random.Next(3600) / 10f, y: random.Next(-100, 100))).ToArray();
        var world = With(bodies);
        var field = Field(bodies);
        var mixedMutable = With(bodies.Where((_, i) => i % 2 == 0).ToArray());
        var mixedStatic = Field(bodies.Where((_, i) => i % 2 == 1).ToArray());
        var scratch = new SegmentScratch();
        int wrong = 0, ambiguous = 0, blocked = 0, total = 0;
        for (var i = 0; i < 1500; i++)
        {
            var from = P(random.Next(-3500, 3500), random.Next(-3500, 3500), random.Next(-100, 350));
            var reach = i % 5 == 0 ? 6000 : 600;
            var to = P(from.X + random.Next(-reach, reach), from.Z + random.Next(-reach, reach), random.Next(-100, 350));
            var role = i % 4 == 0 ? SightCatalog.Movement : SightCatalog.Vision;
            if (SightOracle.Blocks(from, to, bodies, role) is not { } expected)
            {
                ambiguous++;
                continue;
            }

            total++;
            blocked += expected ? 1 : 0;
            var mutable = world.Blocked(from, to, role);
            var fixedField = field.IsObstructed(from, to, role, scratch);
            var mixed = mixedStatic.IsObstructed(from, to, role, scratch) || mixedMutable.Blocked(from, to, role);
            wrong += mutable != expected || fixedField != expected || mixed != expected ? 1 : 0;
        }

        await Assert.That(wrong).IsEqualTo(0);
        await Assert.That(ambiguous).IsLessThan(30);
        await Assert.That(blocked).IsGreaterThan(100);
        await Assert.That(total - blocked).IsGreaterThan(100);
    }

    [Test]
    public async Task StaticCandidateAccessIsBoundedByAreaAndRole()
    {
        var field = Field(SightCatalog.At("block", 0, 0), SightCatalog.At("table", 0, 0), SightCatalog.At("block", 5000, 0));
        var found = new StaticCandidates(1);
        field.Query(new SpatialArea(-100, -100, 100, 100), SightCatalog.Vision, found);
        await Assert.That(found.Items.ToArray()).IsEquivalentTo(new[] { 0 });
        field.Query(new SpatialArea(-100, -100, 100, 100), SightCatalog.Movement, found);
        await Assert.That(found.Items.ToArray().Order()).IsEquivalentTo(new[] { 0, 1 });
        await Assert.That((field.Count, field.Contributions(SightCatalog.Vision), field.Contributions(SightCatalog.Movement)))
            .IsEqualTo((3, 2, 3));
    }

    [Test]
    public async Task SensesFilterByRangeCategoryViewAndSight()
    {
        var world = new SightWorld();
        var me = world.Spawn(SightCatalog.At("table", 0, 0));
        var ahead = world.Spawn(SightCatalog.At("block", 500, 0));
        var behind = world.Spawn(SightCatalog.At("block", -500, 0));
        var up = world.Spawn(SightCatalog.At("block", 0, -500)); // yaw 90 faces -Z
        var edge = world.Spawn(SightCatalog.At("block", 1000, 0));
        var scratch = new PerceptionScratch();
        EntityId[] Sense(Sense sense, float facing, StaticPhysicalField? statics = null) => world.Run((w, context) =>
        {
            context.Spatial(w.Bodies).Perceive(new Observer(me, new WorldPosition(0, 0, 0), new Yaw(facing)), sense, statics, scratch);
            return scratch.Detections.ToArray().Select(d => d.Target).ToArray();
        });

        var all = new Sense("all", 1000);
        await Assert.That(Sense(all, 0)).IsEquivalentTo(new[] { ahead, behind, up, edge });
        await Assert.That(Sense(all with { Range = 999 }, 0)).IsEquivalentTo(new[] { ahead, behind, up });
        await Assert.That(Sense(all with { Categories = 2 }, 0)).IsEmpty();
        await Assert.That(Sense(all with { FieldOfViewDegrees = 90 }, 0)).IsEquivalentTo(new[] { ahead, edge });
        await Assert.That(Sense(all with { FieldOfViewDegrees = 90 }, 90)).IsEquivalentTo(new[] { up });
        await Assert.That(Sense(all with { FieldOfViewDegrees = 180 }, 0)).Contains(up); // exactly on the boundary

        // The nearer block hides the farther one; the observer and the target never hide themselves.
        await Assert.That(Sense(all with { ObstructionRole = "vision", EyeHeight = 100, TargetHeight = 100 }, 0)).DoesNotContain(edge);
        await Assert.That(Sense(all with { ObstructionRole = "vision", EyeHeight = 100, TargetHeight = 100 }, 0)).Contains(ahead);
        var wall = Field(SightCatalog.At("block", -250, 0));
        await Assert.That(Sense(all with { ObstructionRole = "vision", EyeHeight = 100, TargetHeight = 100 }, 0, wall)).DoesNotContain(behind);
        await Assert.That(Sense(all, 0, wall)).Contains(behind); // a sense without a role is not obstructed

        bool Can(WorldPosition point) => world.Run((w, context) => context.Spatial(w.Bodies).CanSense(
            new Observer(me, default, default), all with { ObstructionRole = "vision", EyeHeight = 100, TargetHeight = 100 }, point, null, scratch));
        await Assert.That(Can(new WorldPosition(250, 0, 0))).IsTrue();
        await Assert.That(Can(new WorldPosition(800, 0, 0))).IsFalse();
        await Assert.That(() => Sense(all with { FieldOfViewDegrees = 0 }, 0)).Throws<SimulationException>();
    }
}
