using Engine.Gameplay.Examples;
using Engine.Gameplay.Perception;
using Engine.Simulation;

namespace Engine.Gameplay.Tests;

/// <summary>The settlement, the survivors and the horde, headless under the coordinator.</summary>
public sealed class PerceptionScenarioTests
{
    private static readonly SimulationDuration Span = SimulationDuration.FromSeconds(6);

    private static string Snapshot(PerceptionWorld world) => world.Clock.Execute(
        Operation.Define<int, string>(
            "snapshot",
            AccessSet.Exclusive,
            (context, _) =>
            {
                var lines = new List<string>();
                foreach (var entry in context.Read(world.Personal))
                {
                    lines.Add($"p {entry.Source} {entry.Target.Entity} {entry.Value}");
                }

                foreach (var entry in context.Read(world.Shared))
                {
                    lines.Add($"s {entry.Source} {entry.Target.Entity} {entry.Value}");
                }

                foreach (var cohort in world.HordeCohorts)
                {
                    var pursuits = context.Read(cohort);
                    foreach (var id in pursuits)
                    {
                        lines.Add($"z {id} {pursuits.Get(id)}");
                    }
                }

                return string.Join('\n', lines.Order());
            }),
        0);

    [Test]
    public async Task ClonesShareOneCollectionAndSurvivorsEachKeepTheirOwn()
    {
        var world = new PerceptionWorld().Populate();
        var result = world.Advance(Span);
        await Assert.That((result.Status, result.Rejected, result.Faulted)).IsEqualTo((AdvanceStatus.Reached, 0, 0));

        var (shared, personal, holders, pursuing) = world.Clock.Execute(
            Operation.Define<int, (int, int, int, int)>("count", AccessSet.Exclusive, (context, _) =>
            {
                var owners = new HashSet<EntityId>();
                foreach (var entry in context.Read(world.Personal))
                {
                    owners.Add(entry.Source);
                }

                var following = 0;
                foreach (var cohort in world.HordeCohorts)
                {
                    var pursuits = context.Read(cohort);
                    foreach (var id in pursuits)
                    {
                        following += pursuits.Get(id).Target.IsNone ? 0 : 1;
                    }
                }

                return (context.Read(world.Shared).Count, context.Read(world.Personal).Count, owners.Count, following);
            }),
            0);

        // 500 clones, at most one record per facility whatever their number.
        await Assert.That(world.Clones.Count).IsEqualTo(500);
        await Assert.That(shared).IsBetween(1, world.Facilities.Count);
        await Assert.That(world.Clones.Count(c => world.FindFacility(c) is not null)).IsEqualTo(500);
        await Assert.That(holders).IsBetween(50, 100);
        await Assert.That(personal).IsGreaterThan(holders);
        await Assert.That(pursuing).IsBetween(20, 200);
        await Assert.That(world.Acquisitions[(int)Acquisition.Revised]).IsGreaterThan(0);
        await Assert.That(world.Acquisitions[(int)Acquisition.NotMember]).IsEqualTo(0);
        await Assert.That(world.Sightings.Sum(b => b.RefusedFills + b.ExpiredBatches + b.DiscardedFills)).IsEqualTo(0L);
        await Assert.That(world.Sightings.All(b => b.PublishedBatches == b.TakenBatches)).IsTrue();
    }

    [Test]
    public async Task SerialAndParallelRunsKnowTheSameThingsAndBoundedRunsToo()
    {
        var parallel = new PerceptionWorld().Populate();
        var serial = new PerceptionWorld().Populate();
        var bounded = new PerceptionWorld().Populate();
        parallel.Advance(Span);
        serial.Advance(Span, ExecutionMode.Serial);
        AdvanceResult result;
        do
        {
            result = bounded.Clock.AdvanceTo(SimulationInstant.Zero + Span, budget: 1);
        }
        while (result.Status == AdvanceStatus.BudgetExhausted);

        var expected = Snapshot(serial);
        await Assert.That(expected.Length).IsGreaterThan(1000);
        await Assert.That(Snapshot(parallel)).IsEqualTo(expected);
        await Assert.That(Snapshot(bounded)).IsEqualTo(expected);
        await Assert.That(string.Join(",", parallel.Acquisitions)).IsEqualTo(string.Join(",", serial.Acquisitions));
        await Assert.That(string.Join(",", bounded.Acquisitions)).IsEqualTo(string.Join(",", serial.Acquisitions));
    }

    [Test]
    public async Task CompatibleEvaluationsReallyRunTogether()
    {
        var world = new PerceptionWorld(new PerceptionScale(Clones: 8, Scouts: 1, Facilities: 2, Survivors: 4, Zombies: 4)).Populate();
        using var meet = new Barrier(2);
        var buffers = new[] { new ObservationBuffer<int>(), new ObservationBuffer<int>() };
        var together = 0;
        var evaluations = buffers.Select((buffer, i) => world.Clock.AddFixedStep(
            buffer.DefineProducer<PeriodicTick>($"meet-{i}", AccessSet.Of(Access.Read(world.Bodies)), (context, _, fill) =>
            {
                // Both must be inside their bodies at once, with the same read claim.
                if (meet.SignalAndWait(TimeSpan.FromSeconds(30)))
                {
                    Interlocked.Increment(ref together);
                }

                fill.Add(i);
                return default;
            }),
            SimulationDuration.FromSeconds(100),
            SimulationInstant.Zero)).ToArray<WorkSource>();
        var order = new List<int>();
        world.Clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("gather", AccessSet.None, (context, tick) =>
            {
                foreach (var buffer in buffers)
                {
                    using var batch = buffer.Take(context, new SensoryOccurrence(tick.Due));
                    foreach (var item in batch)
                    {
                        order.Add(item);
                    }
                }

                return default;
            }),
            SimulationDuration.FromSeconds(100),
            SimulationInstant.Zero,
            evaluations);

        var result = world.Advance(SimulationDuration.FromMilliseconds(1));
        await Assert.That(result.Faulted).IsEqualTo(0);
        await Assert.That(together).IsEqualTo(2);
        await Assert.That(order).IsEquivalentTo(new[] { 0, 1 });
    }

    [Test]
    public async Task HiddenDestructionChangesNothingUntilSomeoneLooksAtThePlace()
    {
        var world = new PerceptionWorld(new PerceptionScale(Clones: 4, Scouts: 1, Facilities: 2, Survivors: 30, Zombies: 0)).Populate();
        world.Advance(SimulationDuration.FromSeconds(1));
        Dictionary<(EntityId, SubjectId), Known<SubjectFact>> Knowledge() => world.Clock.Execute(
            Operation.Define<int, Dictionary<(EntityId, SubjectId), Known<SubjectFact>>>(
                "knowledge", AccessSet.Of(Access.Read(world.Personal)), (context, _) =>
                {
                    var all = new Dictionary<(EntityId, SubjectId), Known<SubjectFact>>();
                    foreach (var entry in context.Read(world.Personal))
                    {
                        all.Add((entry.Source, entry.Target), entry.Value);
                    }

                    return all;
                }),
            0);
        var before = Knowledge();
        var gone = before.Keys.GroupBy(k => k.Item2).OrderByDescending(g => g.Count()).First().Key;
        var holders = before.Keys.Where(k => k.Item2 == gone).ToArray();

        // Destroyed where nobody is told: at this point every holder knows exactly what it knew.
        world.Clock.Execute(Operation.Define<int, bool>("destroy", (context, _) => context.DestroyEntity(gone.Entity)), 0);
        var hidden = Knowledge();
        await Assert.That(holders.All(k => k.Item1 == gone.Entity || hidden[k] == before[k])).IsTrue();

        world.Advance(SimulationDuration.FromSeconds(8));
        var after = Knowledge();
        var others = holders.Where(k => k.Item1 != gone.Entity).ToArray();

        // It can never be seen again: each holder either still remembers it there, or found the place empty.
        await Assert.That(others.Length).IsGreaterThan(0);
        await Assert.That(others.All(k => after[k] == before[k] ||
            (after[k].Presence == KnowledgePresence.Absent && after[k].ObservedAt > before[k].ObservedAt &&
                after[k].Fact == before[k].Fact))).IsTrue();
        await Assert.That(others.Count(k => after[k].Presence == KnowledgePresence.Absent)).IsGreaterThan(0);
    }

    [Test]
    public async Task AbsenceIsRecordedOnlyByLookingAtTheEmptyPlace()
    {
        // One survivor and one thing straight ahead of it, with nothing else near.
        var world = new SimulationWorld();
        var bodies = world.RegisterSpatial("bodies", PerceptionWorld.Catalog);
        var (watcher, thing) = world.Setup(context =>
        {
            var a = context.CreateEntity();
            var b = context.CreateEntity();
            context.Write(bodies).Add(a, new SpatialBody(new WorldPosition(0, 0, 0), default, PerceptionWorld.Catalog.Id("survivor")));
            context.Write(bodies).Add(b, new SpatialBody(new WorldPosition(500, 0, 0), default, PerceptionWorld.Catalog.Id("zombie")));
            return (a, b);
        });
        var scratch = new PerceptionScratch();
        (bool Detected, bool CanSee) Look(Yaw facing) => world.Execute(
            Operation.Define<Yaw, (bool, bool)>("look", AccessSet.Of(Access.Read(bodies)), (context, yaw) =>
            {
                var spatial = context.Spatial(bodies);
                var observer = new Observer(watcher, default, yaw);
                spatial.Perceive(in observer, PerceptionWorld.Eyes, null, scratch);
                return (scratch.Detections.Length != 0, spatial.CanSense(in observer, PerceptionWorld.Eyes, new WorldPosition(500, 0, 0), null, scratch));
            }),
            facing);

        await Assert.That(Look(default)).IsEqualTo((true, true));
        world.Execute(Operation.Define<int, bool>("destroy", (context, _) => context.DestroyEntity(thing)), 0);
        await Assert.That(Look(new Yaw(180))).IsEqualTo((false, false)); // nondetection, not absence
        await Assert.That(Look(default)).IsEqualTo((false, true)); // the place is visible and empty
    }
}
