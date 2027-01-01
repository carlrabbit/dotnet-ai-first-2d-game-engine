using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Who knows what, and who can sense what. A Farm-Punk settlement whose clones share what its scouts report,
// survivors who each keep what they saw themselves, and a local horde that only tracks what is in front of it.
// Names, ranges and cadences are illustrations, not game rules.

/// <summary>A game's name for a facility: the full entity identity, kept after the entity is gone.</summary>
public readonly record struct FacilityId(EntityId Entity);

/// <summary>A survivor's name for something they saw, with the same property.</summary>
public readonly record struct SubjectId(EntityId Entity);

public readonly record struct FacilityFact(WorldPosition Position) : IComparable<FacilityFact>
{
    public int CompareTo(FacilityFact other) => Positions.Compare(Position, other.Position);

    public static bool operator <(FacilityFact left, FacilityFact right) => left.CompareTo(right) < 0;

    public static bool operator >(FacilityFact left, FacilityFact right) => left.CompareTo(right) > 0;

    public static bool operator <=(FacilityFact left, FacilityFact right) => left.CompareTo(right) <= 0;

    public static bool operator >=(FacilityFact left, FacilityFact right) => left.CompareTo(right) >= 0;
}

public readonly record struct SubjectFact(WorldPosition Position) : IComparable<SubjectFact>
{
    public int CompareTo(SubjectFact other) => Positions.Compare(Position, other.Position);

    public static bool operator <(SubjectFact left, SubjectFact right) => left.CompareTo(right) < 0;

    public static bool operator >(SubjectFact left, SubjectFact right) => left.CompareTo(right) > 0;

    public static bool operator <=(SubjectFact left, SubjectFact right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SubjectFact left, SubjectFact right) => left.CompareTo(right) >= 0;
}

internal static class Positions
{
    public static int Compare(WorldPosition a, WorldPosition b) =>
        a.X != b.X ? a.X.CompareTo(b.X) : a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Y.CompareTo(b.Y);
}

public readonly record struct Membership(int Role);

public readonly record struct Scout(int Route);

public readonly record struct Survivor(int Route);

/// <summary>All a zombie keeps: whom it follows and where that was. Overwritten, never accumulated.</summary>
public readonly record struct Pursuit(EntityId Target, WorldPosition LastSeen, SimulationInstant At);

public readonly record struct SurvivorSighting(EntityId Observer, SubjectId Subject, Known<SubjectFact> Observed);

public readonly record struct FacilityReport(EntityId Observer, FacilityId Facility, Known<FacilityFact> Observed);

/// <summary>Sizes of the composition.</summary>
public sealed record PerceptionScale(int Clones = 500, int Scouts = 8, int Facilities = 40, int Survivors = 100, int Zombies = 200)
{
    public int Cohorts { get; init; } = 4;
}

public sealed class PerceptionWorld : IPersistentGame
{
    public const uint CloneCategory = 1;
    public const uint FacilityCategory = 2;
    public const uint ZombieCategory = 4;
    public const uint SurvivorCategory = 8;
    public const byte Sight = 2;

    public static readonly SimulationDuration LookInterval = SimulationDuration.FromMilliseconds(500);
    public static readonly SimulationDuration StalkInterval = SimulationDuration.FromMilliseconds(200);

    public static readonly Sense Eyes = new(
        "eyes", 1500, CloneCategory | SurvivorCategory | ZombieCategory, 120, "vision", 160, 100);

    public static readonly Sense Survey = new("survey", 2000, FacilityCategory, 360, "vision", 160, 50);

    public static readonly Sense Hunger = new("hunt", 1200, SurvivorCategory | CloneCategory, 200, "vision", 150, 100);

    private readonly SimulationDuration _period = SimulationDuration.FromSeconds(8);

    public PerceptionWorld(PerceptionScale? scale = null)
    {
        Scale = scale ?? new PerceptionScale();
        Bodies = World.RegisterSpatial("bodies", Catalog);
        Members = World.RegisterRelationship<EntityId, EntityId, Membership>("member-of", EndpointPolicy.Live, EndpointPolicy.Live);
        Shared = World.RegisterRelationship<EntityId, FacilityId, Known<FacilityFact>>(
            "settlement-knows", EndpointPolicy.Live, EndpointPolicy.Domain);
        Personal = World.RegisterRelationship<EntityId, SubjectId, Known<SubjectFact>>(
            "survivor-knows", EndpointPolicy.Live, EndpointPolicy.Domain);
        Scouts = World.RegisterComponent<Scout>("scout");
        var cohorts = Math.Max(1, Scale.Cohorts);
        SurvivorCohorts = [.. Enumerable.Range(0, cohorts).Select(i => World.RegisterComponent<Survivor>($"survivor-{i}"))];
        HordeCohorts = [.. Enumerable.Range(0, cohorts).Select(i => World.RegisterComponent<Pursuit>($"horde-{i}"))];
        Statics = BuildWalls();
        Clock = World.Coordinate();

        SurvivorScratch = [.. Enumerable.Range(0, cohorts).Select(_ => new PerceptionScratch())];
        HordeScratch = [.. Enumerable.Range(0, cohorts).Select(_ => new PerceptionScratch())];
        Sightings = [.. Enumerable.Range(0, cohorts).Select(_ => new ObservationBuffer<SurvivorSighting>())];
        Schedule(cohorts);
    }

    public static PhysicalCatalog Catalog { get; } = CreateCatalog();

    public PerceptionScale Scale { get; }

    public SimulationWorld World { get; } = new();

    public SimulationCoordinator Clock { get; }

    public StaticPhysicalField Statics { get; }

    public ComponentStore<SpatialBody> Bodies { get; }

    public ComponentStore<Scout> Scouts { get; }

    public ComponentStore<Survivor>[] SurvivorCohorts { get; }

    public ComponentStore<Pursuit>[] HordeCohorts { get; }

    public RelationshipStore<EntityId, EntityId, Membership> Members { get; }

    public RelationshipStore<EntityId, FacilityId, Known<FacilityFact>> Shared { get; }

    public RelationshipStore<EntityId, SubjectId, Known<SubjectFact>> Personal { get; }

    public EntityId Settlement { get; private set; }

    public List<EntityId> Clones { get; } = [];

    public List<EntityId> Survivors { get; } = [];

    public List<EntityId> Zombies { get; } = [];

    public List<EntityId> Facilities { get; } = [];

    public PerceptionScratch[] SurvivorScratch { get; }

    public PerceptionScratch[] HordeScratch { get; }

    public PerceptionScratch ScoutScratch { get; } = new();

    public ObservationBuffer<SurvivorSighting>[] Sightings { get; }

    public ObservationBuffer<FacilityReport> Reports { get; } = new();

    /// <summary>
    /// Acquisitions by outcome, indexed by <see cref="Acquisition"/>. A diagnostic of the host: the two
    /// acquiring operations have disjoint claims and may run together, so it is counted atomically.
    /// </summary>
    public long[] Acquisitions { get; } = new long[6];

    private void Count(Acquisition outcome) => Interlocked.Increment(ref Acquisitions[(int)outcome]);

    /// <summary>The start world of a new game. A loaded game brings its own.</summary>
    public PerceptionWorld Populate()
    {
        Clock.Setup(context =>
        {
            Populate(context);
            return 0;
        });
        return this;
    }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Bodies);
        save.Saved(Members);
        save.Saved(Shared);
        save.Saved(Personal);
        save.Saved(Scouts);
        foreach (var cohort in SurvivorCohorts)
        {
            save.Saved(cohort);
        }

        foreach (var cohort in HordeCohorts)
        {
            save.Saved(cohort);
        }

        // The walls are built in code, so the game says which map saved positions are valid on.
        save.Map("walls", WallsSha256());
    }

    /// <summary>Refills the lists from the stores.</summary>
    public void AfterLoad(SimContext context)
    {
        Clones.Clear();
        Survivors.Clear();
        Zombies.Clear();
        Facilities.Clear();
        var bodies = context.Read(Bodies);
        var facility = Catalog.Id("facility");
        foreach (var id in bodies)
        {
            if (bodies.Get(id).Definition == facility)
            {
                Facilities.Add(id);
            }
        }

        foreach (var member in context.Read(Members))
        {
            Settlement = member.Target;
            Clones.Add(member.Source);
        }

        // The walk of the example depends on the position in the list, so each goes back to its own.
        var survivors = new SortedList<int, EntityId>();
        foreach (var cohort in SurvivorCohorts)
        {
            var reader = context.Read(cohort);
            foreach (var id in reader)
            {
                survivors.Add(reader.Get(id).Route, id);
            }
        }

        Survivors.AddRange(survivors.Values);
        foreach (var cohort in HordeCohorts)
        {
            foreach (var id in context.Read(cohort))
            {
                Zombies.Add(id);
            }
        }
    }

    public AdvanceResult Advance(SimulationDuration by, ExecutionMode mode = ExecutionMode.Parallel) => Clock.AdvanceBy(by, mode: mode);

    /// <summary>Nearest facility the clone's settlement knows to be there; no sensing and no search of the world.</summary>
    public FacilityId? FindFacility(EntityId clone) => Clock.Execute(_find ??= DefineFind(), clone);

    private Operation<EntityId, FacilityId?>? _find;

    private Operation<EntityId, FacilityId?> DefineFind() => Operation.Define<EntityId, FacilityId?>(
        "find-facility",
        AccessSet.Of(Access.Read(Bodies), Access.Read(Members), Access.Read(Shared)),
        (context, clone) =>
        {
            var from = context.Read(Bodies).Get(clone).Position;
            var shared = context.Read(Shared);
            FacilityId? best = null;
            var nearest = double.MaxValue;
            foreach (var membership in context.Read(Members).From(clone))
            {
                foreach (var entry in shared.From(membership.Target))
                {
                    double dx = (double)entry.Value.Fact.Position.X - from.X, dz = (double)entry.Value.Fact.Position.Z - from.Z;
                    var distance = (dx * dx) + (dz * dz);
                    if (entry.Value.Presence == KnowledgePresence.Present && distance < nearest)
                    {
                        (best, nearest) = (entry.Target, distance);
                    }
                }
            }

            return best;
        });

    private void Schedule(int cohorts)
    {
        // Everyone moves first, so that what is sensed at an instant is where things are at it.
        var move = Clock.AddFixedStep(DefineMove(), LookInterval, SimulationInstant.Zero);

        // Survivors are evaluated as batched cohorts that overlap, then acquired together.
        var looks = new WorkSource[cohorts];
        for (var cohort = 0; cohort < cohorts; cohort++)
        {
            looks[cohort] = Clock.AddFixedStep(DefineLook(cohort), LookInterval, SimulationInstant.Zero, move);
        }

        Clock.AddFixedStep(DefineRemember(), LookInterval, SimulationInstant.Zero, looks);

        // Scouts report at a slower cadence, into the collection all clones read.
        var survey = Clock.AddFixedStep(DefineSurvey(), LookInterval + LookInterval, SimulationInstant.Zero, move);
        Clock.AddFixedStep(DefineReport(), LookInterval + LookInterval, SimulationInstant.Zero, survey);

        // The horde is staggered: one cohort at a time, and nothing to acquire.
        for (var cohort = 0; cohort < cohorts; cohort++)
        {
            var offset = SimulationDuration.FromMicroseconds(StalkInterval.Microseconds * cohort / cohorts);
            Clock.AddFixedStep(DefineStalk(cohort), StalkInterval, SimulationInstant.Zero + offset, move);
        }
    }

    private Operation<PeriodicTick, CommitResult> DefineMove() => Operation.Define<PeriodicTick, CommitResult>(
        "wander",
        AccessSet.Of(Access.Write(Bodies)),
        (context, tick) =>
        {
            // A closed walk, so that the population of what has been seen settles.
            var phase = (int)(tick.Due.Ticks % _period.Microseconds / LookInterval.Microseconds);
            var step = phase < 8 ? 40 : -40;
            var writer = context.Write(Bodies);
            for (var i = 0; i < Survivors.Count; i += 2)
            {
                if (writer.TryGet(Survivors[i], out var body))
                {
                    var position = body.Position with { X = body.Position.X + (i % 4 == 0 ? step : 0), Z = body.Position.Z + (i % 4 == 0 ? 0 : step) };
                    writer.Set(Survivors[i], body with { Position = position, Yaw = new Yaw(body.Yaw.Degrees + 22.5f) });
                }
            }

            return default;
        });

    private Operation<PeriodicTick, CommitResult> DefineLook(int cohort)
    {
        var survivors = SurvivorCohorts[cohort];
        var buffer = Sightings[cohort];
        var scratch = SurvivorScratch[cohort];
        var seen = new HashSet<EntityId>();
        return buffer.DefineProducer<PeriodicTick>(
            $"look-{cohort}",
            AccessSet.Of(Access.Read(Bodies), Access.Read(survivors), Access.Read(Personal)),
            (context, tick, fill) =>
            {
                var spatial = context.Spatial(Bodies);
                var bodies = context.Read(Bodies);
                var known = context.Read(Personal);
                foreach (var id in context.Read(survivors))
                {
                    var body = bodies.Get(id);
                    var observer = new Observer(id, body.Position, body.Yaw);
                    spatial.Perceive(in observer, Eyes, Statics, scratch);
                    seen.Clear();
                    foreach (var found in scratch.Detections)
                    {
                        seen.Add(found.Target);
                        fill.Add(new SurvivorSighting(
                            id, new SubjectId(found.Target), new(new(found.Position), context.Now, Sight, KnowledgePresence.Present)));
                    }

                    // Only looking at the remembered place and finding it empty says that something is gone from it.
                    foreach (var memory in known.From(id))
                    {
                        if (memory.Value.Presence == KnowledgePresence.Present && !seen.Contains(memory.Target.Entity) &&
                            spatial.CanSense(in observer, Eyes, memory.Value.Fact.Position, Statics, scratch))
                        {
                            fill.Add(new SurvivorSighting(
                                id, memory.Target, new(memory.Value.Fact, context.Now, Sight, KnowledgePresence.Absent)));
                        }
                    }
                }

                return default;
            });
    }

    private Operation<PeriodicTick, CommitResult> DefineRemember()
    {
        AtomicBody<PeriodicTick> remember = (context, tick) =>
        {
            // Cohort order, not the order evaluations happened to finish in.
            foreach (var buffer in Sightings)
            {
                using var batch = buffer.Take(context, new SensoryOccurrence(tick.Due));
                foreach (var sighting in batch)
                {
                    Count(Knowledge.Acquire(context, Personal, sighting.Observer, sighting.Subject, sighting.Observed));
                }
            }

            return Decision.Commit;
        };
        return Operation.Define<PeriodicTick, CommitResult>(
            "remember", AccessSet.Of(Access.Structure(Personal)), (context, tick) => context.Atomic(tick, remember));
    }

    private Operation<PeriodicTick, CommitResult> DefineSurvey() => Reports.DefineProducer<PeriodicTick>(
        "survey",
        AccessSet.Of(Access.Read(Bodies), Access.Read(Scouts)),
        (context, tick, fill) =>
        {
            var spatial = context.Spatial(Bodies);
            var bodies = context.Read(Bodies);
            foreach (var id in context.Read(Scouts))
            {
                var body = bodies.Get(id);
                var observer = new Observer(id, body.Position, body.Yaw);
                spatial.Perceive(in observer, Survey, Statics, ScoutScratch);
                foreach (var found in ScoutScratch.Detections)
                {
                    fill.Add(new FacilityReport(
                        id, new FacilityId(found.Target), new(new(found.Position), context.Now, Sight, KnowledgePresence.Present)));
                }
            }

            return default;
        });

    private Operation<PeriodicTick, CommitResult> DefineReport()
    {
        AtomicBody<PeriodicTick> report = (context, tick) =>
        {
            using var batch = Reports.Take(context, new SensoryOccurrence(tick.Due));
            foreach (var item in batch)
            {
                Count(Knowledge.Contribute(
                    context, Shared, Members, item.Observer, Settlement, item.Facility, item.Observed));
            }

            return Decision.Commit;
        };
        return Operation.Define<PeriodicTick, CommitResult>(
            "report",
            AccessSet.Of(Access.Structure(Shared), Access.Read(Members)),
            (context, tick) => context.Atomic(tick, report));
    }

    private Operation<PeriodicTick, CommitResult> DefineStalk(int cohort)
    {
        var horde = HordeCohorts[cohort];
        var scratch = HordeScratch[cohort];
        return Operation.Define<PeriodicTick, CommitResult>(
            $"stalk-{cohort}",
            AccessSet.Of(Access.Read(Bodies), Access.Write(horde)),
            (context, tick) =>
            {
                var spatial = context.Spatial(Bodies);
                var bodies = context.Read(Bodies);
                var writer = context.Write(horde);
                foreach (var id in writer)
                {
                    var body = bodies.Get(id);
                    var observer = new Observer(id, body.Position, body.Yaw);
                    spatial.Perceive(in observer, Hunger, Statics, scratch);
                    if (scratch.Detections.Length != 0)
                    {
                        var nearest = scratch.Detections[0];
                        writer.Set(id, new Pursuit(nearest.Target, nearest.Position, context.Now));
                    }
                }

                return default;
            });
    }

    private void Populate(SimContext context)
    {
        var members = context.Write(Members);
        Settlement = context.CreateEntity();

        for (var i = 0; i < Scale.Facilities; i++)
        {
            Facilities.Add(Spawn(context, "facility", (i % 8 * 900) + 150, (i / 8 * 900) + 150, 0));
        }

        for (var i = 0; i < Scale.Clones; i++)
        {
            var clone = Spawn(context, "clone", i % 25 * 120, i / 25 * 120, i * 37 % 360);
            Clones.Add(clone);
            members.Add(clone, Settlement, new Membership(0));
            if (i < Scale.Scouts)
            {
                context.Write(Scouts).Add(clone, new Scout(i));
            }
        }

        for (var i = 0; i < Scale.Survivors; i++)
        {
            var id = Spawn(context, "survivor", (i % 10 * 450) + 4000, (i / 10 * 450) + 60, i * 73 % 360);
            Survivors.Add(id);
            context.Write(SurvivorCohorts[i % SurvivorCohorts.Length]).Add(id, new Survivor(i));
        }

        for (var i = 0; i < Scale.Zombies; i++)
        {
            var id = Spawn(context, "zombie", (i % 20 * 230) + 4100, (i / 20 * 430) + 200, i * 101 % 360);
            Zombies.Add(id);
            context.Write(HordeCohorts[i % HordeCohorts.Length]).Add(id, default);
        }
    }

    private EntityId Spawn(SimContext context, string definition, int x, int z, float yaw)
    {
        var id = context.CreateEntity();
        context.Write(Bodies).Add(id, new SpatialBody(new WorldPosition(x, 0, z), new Yaw(yaw), Catalog.Id(definition)));
        return id;
    }

    private static StaticPhysicalField BuildWalls() => new(Catalog, Walls());

    // What the walls are, as text: definition by name, so that reordering the catalog is no change of the map.
    private static string WallsSha256() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(
        '\n',
        Walls().Select(w => string.Create(
            CultureInfo.InvariantCulture,
            $"{Catalog.Definitions[w.Definition.Value - 1].Name} {w.Position.X} {w.Position.Y} {w.Position.Z} {w.Yaw.Degrees}"))))));

    private static List<SpatialBody> Walls()
    {
        var wall = Catalog.Id("wall");
        var table = Catalog.Id("table");
        var placements = new List<SpatialBody>();
        for (var x = 0; x < 16; x++)
        {
            for (var z = 0; z < 10; z++)
            {
                placements.Add(new SpatialBody(new WorldPosition((x * 600) + 300, 0, (z * 600) + 300), new Yaw((x + z) * 45 % 360), wall));
                placements.Add(new SpatialBody(new WorldPosition((x * 600) + 80, 0, (z * 600) + 500), default, table));
            }
        }

        return placements;
    }

    private static PhysicalCatalog CreateCatalog()
    {
        static PhysicalDefinition Box(string name, uint categories, double width, double depth, double height, bool blocksSight)
        {
            const double Cell = 0.1;
            int columns = (int)Math.Round(width / Cell), rows = (int)Math.Round(depth / Cell);
            var mask = GroundMask.Create(Cell, -columns / 2, -rows / 2, columns, rows, static (_, _) => true);
            var interval = new MeterRange(0, height);
            var bounds = new LocalBox(new(-width / 2, width / 2), interval, new(-depth / 2, depth / 2));
            return new PhysicalDefinition(name, [new PhysicalState("whole", categories, bounds,
            [
                blocksSight ? new RoleGeometry("vision", mask, interval) : RoleGeometry.Empty("vision"),
                new RoleGeometry("movement", mask, interval),
            ])]);
        }

        // A table stops movement and no one's sight.
        return new PhysicalCatalog(
            ["vision", "movement"],
            [
                Box("clone", CloneCategory, 0.4, 0.4, 1.8, blocksSight: false),
                Box("survivor", SurvivorCategory, 0.4, 0.4, 1.8, blocksSight: false),
                Box("zombie", ZombieCategory, 0.4, 0.4, 1.7, blocksSight: false),
                Box("facility", FacilityCategory, 1, 1, 1, blocksSight: false),
                Box("wall", 0, 3, 0.2, 2.5, blocksSight: true),
                Box("table", 0, 1.2, 0.8, 0.8, blocksSight: false),
            ]);
    }
}
