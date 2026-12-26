using static Engine.Simulation.Tests.Time;

namespace Engine.Simulation.Tests;

/// <summary>Discrete event jumps, churn against a reference model and faults: remote clone production.</summary>
public sealed class TemporalFailureTests
{
    [Test]
    public async Task ALargeJumpVisitsOnlyDueInstantsAndSkipsNoMixedWork()
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var clones = clock.RegisterRequests<int>("clone");
        var visited = new List<(long, string)>();
        var access = AccessSet.Of(Access.Write(log));
        clock.Handle(clones, Operation.Define<int, CommitResult>("clone", access, (context, n) =>
        {
            visited.Add((context.Now.Ticks / 1_000_000, $"clone{n}"));
            return default;
        }));
        clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("audit", access, (context, _) =>
            {
                visited.Add((context.Now.Ticks / 1_000_000, "audit"));
                return default;
            }),
            Seconds(1_000),
            AtSeconds(1_000));
        clock.Schedule(clones, AtSeconds(2_500), 3);
        clock.Schedule(clones, AtSeconds(10), 1);
        clock.Schedule(clones, AtSeconds(1_700), 2);
        clock.Schedule(clones, AtSeconds(1_000_000), 4);

        var steps = 0;
        var instants = new List<long>();
        while (clock.AdvanceTo(AtSeconds(3_600), budget: 1).Status == AdvanceStatus.BudgetExhausted)
        {
            steps++;
            instants.Add(clock.Now.Ticks / 1_000_000);
        }

        await Assert.That(visited.SequenceEqual([(10, "clone1"), (1_000, "audit"), (1_700, "clone2"), (2_000, "audit"), (2_500, "clone3"), (3_000, "audit")])).IsTrue();
        await Assert.That(instants.SequenceEqual([10, 1_000, 1_700, 2_000, 2_500])).IsTrue();
        await Assert.That((clock.Now, clock.Storage(clones).Pending)).IsEqualTo((AtSeconds(3_600), 1));
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task ChurnWithRollbacksMatchesASortedReferenceModel(int seed)
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var executed = new List<int>();
        clock.Handle(queue, Operation.Define<int, CommitResult>("run", AccessSet.Of(Access.Write(log)), (_, n) =>
        {
            executed.Add(n);
            return default;
        }));

        var random = new Random(seed);
        var model = new Dictionary<RequestHandle, (long Due, int Order, long Sequence, int Name)>();
        var retired = new List<RequestHandle>();
        var expected = new List<int>();
        long sequence = 0;
        var names = 0;
        var script = new List<(int Kind, int Due, int Order, int Pick)>();
        var edit = Operation.Define<bool, CommitResult>("edit", AccessSet.Of(Access.Structure(queue)), (context, reject) =>
            context.Atomic(reject, (scope, refuse) =>
            {
                var writer = scope.Write(queue);
                var working = new Dictionary<RequestHandle, (long Due, int Order, long Sequence, int Name)>(model);
                var removed = new List<RequestHandle>();
                foreach (var (kind, delay, order, pick) in script)
                {
                    var due = scope.Now.Ticks + delay;
                    if (kind == 0 || working.Count == 0)
                    {
                        var name = ++names;
                        working.Add(writer.Schedule(At(due), name, order), (due, order, sequence++, name));
                        continue;
                    }

                    var handle = working.Keys.ElementAt(pick % working.Count);
                    if (kind == 1)
                    {
                        Check(writer.Cancel(handle));
                        working.Remove(handle);
                        removed.Add(handle);
                    }
                    else
                    {
                        Check(writer.Reschedule(handle, At(due), order));
                        var old = working[handle];
                        if (old.Due != due || old.Order != order)
                        {
                            working[handle] = (due, order, sequence++, old.Name);
                        }
                    }
                }

                Check(writer.Count == working.Count);
                if (refuse)
                {
                    retired.AddRange(working.Keys.Where(h => !model.ContainsKey(h)));
                    return Decision.Reject("roll back");
                }

                // A request that ends the scope with its original content also keeps its original place.
                foreach (var (handle, before) in model)
                {
                    if (working.TryGetValue(handle, out var after) && (after.Due, after.Order) == (before.Due, before.Order))
                    {
                        working[handle] = before;
                    }
                }

                model = working;
                retired.AddRange(removed);
                return Decision.Commit;
            }));

        for (var round = 0; round < 600; round++)
        {
            script.Clear();
            for (var i = random.Next(1, 12); i > 0; i--)
            {
                script.Add((random.Next(3), random.Next(0, 40), random.Next(-2, 3), random.Next(1_000)));
            }

            clock.Execute(edit, random.Next(4) == 0);

            var target = clock.Now.Ticks + random.Next(0, 15);
            clock.AdvanceTo(At(target), budget: random.Next(1, 40) == 1 ? 1 : int.MaxValue);
            var reached = clock.Now.Ticks;
            foreach (var (handle, request) in model.Where(p => p.Value.Due <= reached)
                         .OrderBy(p => p.Value.Due).ThenBy(p => p.Value.Order).ThenBy(p => p.Value.Sequence).ToArray())
            {
                if (clock.TryGet(queue, handle, out _))
                {
                    // Left over by a budget stop.
                    continue;
                }

                expected.Add(request.Name);
                model.Remove(handle);
                retired.Add(handle);
            }

            Check(clock.Storage(queue).Pending == model.Count);
            foreach (var (handle, request) in model)
            {
                Check(clock.TryGet(queue, handle, out var found) && found.Request.Due.Ticks == request.Due && found.Request.Args == request.Name);
            }
        }

        var survivors = retired.Count(h => clock.TryGet(queue, h, out _));

        await Assert.That(executed.SequenceEqual(expected)).IsTrue();
        await Assert.That(expected.Count).IsGreaterThan(200);
        await Assert.That(survivors).IsEqualTo(0);
        await Assert.That(retired.Distinct().Count()).IsEqualTo(retired.Count);
        await Assert.That(clock.Storage(queue).Capacity).IsLessThanOrEqualTo(512);

        static void Check(bool holds)
        {
            if (!holds)
            {
                throw new InvalidOperationException("The queue diverged from the model.");
            }
        }
    }

    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task AFaultKeepsCommittedEffectsAndPendingWorkAndRetriesNothing(ExecutionMode mode)
    {
        var world = new SimulationWorld();
        var vats = world.RegisterStore("vats", new LedgerLayout(1, 4), 0);
        var clock = world.Coordinate();
        var grow = clock.RegisterRequests<int>("grow");
        var ship = clock.RegisterRequests<int>("ship");
        var runs = 0;
        var shipped = 0;
        var growing = clock.Handle(grow, Operation.Define<int, CommitResult>("grow", AccessSet.Of(Access.Write(vats, new KeyRange(0, 3))), (context, vat) =>
        {
            Interlocked.Increment(ref runs);

            // An immediate write is a commit of its own; the failure after it does not take it back.
            context.Write(vats).Set(new StockAddress(0, vat), context.Write(vats).Get(new StockAddress(0, vat)) + 1);
            return vat == 1
                ? throw new InvalidDataException("contaminated")
                : vat == 2 ? context.Atomic(0, static (_, _) => Decision.Reject("vat closed")) : default;
        }));
        clock.Handle(
            ship,
            Operation.Define<int, CommitResult>("ship", AccessSet.None, (_, _) =>
            {
                shipped++;
                return default;
            }),
            growing);
        var period = clock.AddFixedStep(Operation.Define<PeriodicTick, CommitResult>("meter", AccessSet.None, static (_, _) => default), Seconds(1), AtSeconds(1));
        using var evidence = world.Subscribe(new MutationFilter { Stores = [grow] });
        var handles = Enumerable.Range(0, 3).Select(vat => clock.Schedule(grow, AtSeconds(1), vat)).ToArray();
        clock.Schedule(ship, AtSeconds(1), 0);
        clock.Schedule(grow, AtSeconds(2), 3 - 3);
        evidence.Clear();

        var faulted = clock.AdvanceTo(AtSeconds(5), mode: mode);
        var fault = clock.Fault!;
        var stopped = (clock.Now, runs, shipped, clock.Storage(grow).Pending, clock.Storage(ship).Pending);
        var again = clock.AdvanceTo(AtSeconds(5), mode: mode);
        var gone = clock.TryGet(grow, handles[1], out _);
        clock.Acknowledge();
        var resumed = clock.AdvanceTo(AtSeconds(5), mode: mode);
        var stock = clock.Execute(
            Operation.Define<Unit, int[]>("stock", AccessSet.Of(Access.Read(vats)), (context, _) =>
            {
                var cells = context.Read(vats);
                return [cells.Get(new StockAddress(0, 0)), cells.Get(new StockAddress(0, 1)), cells.Get(new StockAddress(0, 2))];
            }),
            default);

        await Assert.That((faulted.Status, faulted.Dispatched, faulted.Faulted, faulted.Rejected, faulted.DueRemaining))
            .IsEqualTo((AdvanceStatus.Faulted, 3, 1, 0, 2));
        await Assert.That((fault.At, fault.Work.Single().Request, fault.Work.Single().Source)).IsEqualTo((AtSeconds(1), handles[1], (WorkSource)growing));
        await Assert.That(fault.Work.Single().Error).IsTypeOf<InvalidDataException>();
        await Assert.That(stopped).IsEqualTo((AtSeconds(1), 2, 0, 2, 1));
        await Assert.That((again.Status, again.Dispatched, gone)).IsEqualTo((AdvanceStatus.Faulted, 0, false));
        await Assert.That(resumed.Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That((runs, shipped, period.NextDue)).IsEqualTo((4, 1, AtSeconds(6)));
        await Assert.That(stock.SequenceEqual([2, 1, 1])).IsTrue();
        var outcomes = evidence.Snapshot()
            .Where(r => r.Kind is MutationKind.RequestCompleted or MutationKind.RequestRejected or MutationKind.RequestFaulted && r.Request != default)
            .ToLookup(r => r.Kind, r => r.Request);
        await Assert.That(outcomes[MutationKind.RequestFaulted].Single()).IsEqualTo(handles[1]);
        await Assert.That(outcomes[MutationKind.RequestRejected].Single()).IsEqualTo(handles[2]);
        await Assert.That(outcomes[MutationKind.RequestCompleted].Count()).IsEqualTo(2);
    }

    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task AFaultStopsLaterConflictingWorkWhileIndependentWorkSettles(ExecutionMode mode)
    {
        var world = new SimulationWorld();
        var vat = world.RegisterStore("vat", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var risky = clock.RegisterRequests<int>("risky");
        var dependent = clock.RegisterRequests<int>("dependent");
        var apart = clock.RegisterRequests<int>("apart");
        using var barrier = new Barrier(2);
        var seen = new List<int>();
        var independent = 0;
        var measured = 0;
        var cell = new StockAddress(0, 0);
        var claim = AccessSet.Of(Access.Write(vat));
        void Meet()
        {
            if (mode == ExecutionMode.Parallel)
            {
                Wait.For(barrier);
            }
        }

        clock.Handle(risky, Operation.Define<int, CommitResult>("risky", claim, (context, _) =>
        {
            Meet();
            context.Write(vat).Set(cell, context.Write(vat).Get(cell) + 1);
            throw new InvalidDataException("contaminated");
        }));
        clock.Handle(dependent, Operation.Define<int, CommitResult>("dependent", claim, (context, _) =>
        {
            seen.Add(context.Write(vat).Get(cell));
            return default;
        }));
        clock.Handle(apart, Operation.Define<int, CommitResult>("apart", AccessSet.None, (_, _) =>
        {
            Meet();
            independent++;
            return default;
        }));
        var meter = clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("meter", AccessSet.Of(Access.Read(vat)), (_, _) =>
            {
                measured++;
                return default;
            }),
            Seconds(10),
            At(1));
        clock.Schedule(risky, At(1), 0);
        var waiting = clock.Schedule(dependent, At(1), 0, order: 3);
        clock.Schedule(apart, At(1), 0);

        var faulted = clock.AdvanceTo(At(1), mode: mode);
        var found = clock.TryGet(dependent, waiting, out var kept);
        var before = (seen.Count, independent, measured, meter.NextDue);
        clock.Acknowledge();
        var resumed = clock.AdvanceTo(At(1), mode: mode);
        var after = clock.AdvanceTo(At(1), mode: mode);

        await Assert.That((faulted.Status, faulted.Dispatched, faulted.Faulted, faulted.DueRemaining))
            .IsEqualTo((AdvanceStatus.Faulted, 2, 1, 2));
        await Assert.That((found, kept.Handle, kept.IsDispatched, kept.Request.Due, kept.Request.Order))
            .IsEqualTo((true, waiting, false, At(1), 3));
        await Assert.That(before).IsEqualTo((0, 1, 0, At(1)));
        await Assert.That((resumed.Status, resumed.Dispatched, after.Dispatched)).IsEqualTo((AdvanceStatus.Reached, 2, 0));
        await Assert.That((independent, measured)).IsEqualTo((1, 1));
        await Assert.That(seen.SequenceEqual([1])).IsTrue();
    }

    [Test]
    public async Task AQueueOffersNoInspectionOutsideAdmission()
    {
        var declared = typeof(RequestQueue<>).GetMembers(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly);

        await Assert.That(declared.Select(m => m.Name)).IsEmpty();
    }

    [Test]
    public async Task SeveralFailuresOfOneGroupAreReportedTogether()
    {
        var clock = new SimulationWorld().Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        clock.Handle(queue, Operation.Define<int, CommitResult>("run", AccessSet.None, (_, n) => n % 2 == 0 ? default : throw new InvalidDataException($"{n}")));
        for (var i = 0; i < 6; i++)
        {
            clock.Schedule(queue, At(1), i);
        }

        var result = clock.AdvanceTo(At(1));

        await Assert.That(result.Faulted).IsEqualTo(3);
        await Assert.That(clock.Acknowledge().Work.Select(w => w.Error.Message).SequenceEqual(["1", "3", "5"])).IsTrue();
        await Assert.That(Wait.CodeOf(() => clock.Acknowledge())).IsEqualTo("time.fault");
    }

    [Test]
    public async Task RequestsWithoutAHandlerAreNeverPassedOver()
    {
        var clock = new SimulationWorld().Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        clock.Schedule(queue, AtSeconds(1), 1);

        var code = Wait.CodeOf(() => clock.AdvanceTo(AtSeconds(9)));
        var kept = (clock.Now, clock.Storage(queue).Pending);
        var handled = clock.Handle(queue, Operation.Define<int, CommitResult>("run", AccessSet.None, static (_, _) => default));
        var result = clock.AdvanceTo(AtSeconds(9));

        await Assert.That((code, kept, result.Dispatched)).IsEqualTo(("request.unhandled", (AtSeconds(1), 1), 1));
        await Assert.That(Wait.CodeOf(() => clock.Handle(queue, Operation.Define<int, CommitResult>("again", AccessSet.None, static (_, _) => default), handled)))
            .IsEqualTo("request.handled");
    }

    [Test]
    public async Task QueuesTakeInvariantsAndListWhatIsPending()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var kept = clock.Schedule(queue, AtSeconds(1), 4);
        clock.Cancel(queue, clock.Schedule(queue, AtSeconds(1), -9));
        using var evidence = world.Subscribe(new MutationFilter { Outcomes = true });

        // The cancelled slot's leftover content is not a pending request and does not violate anything.
        queue.Require("positive", static (in Request<int> r) => r.Args > 0);
        var refused = clock.Schedule(queue, AtSeconds(1), -1);
        var moved = clock.Reschedule(queue, kept, AtSeconds(2));
        var listed = clock.Execute(
            Operation.Define<Unit, (int Count, RequestHandle Handle, int Args)>("list", AccessSet.Of(Access.Read(queue)), (context, _) =>
            {
                Span<ScheduledRequest<int>> pending = stackalloc ScheduledRequest<int>[4];
                var count = context.Read(queue).CopyTo(pending);
                return (count, pending[0].Handle, pending[0].Request.Args);
            }),
            default);

        await Assert.That((refused.IsNone, moved)).IsEqualTo((true, true));
        await Assert.That(listed).IsEqualTo((1, kept, 4));
        await Assert.That(evidence.Snapshot().Count(r => r.Kind == MutationKind.Rejected)).IsEqualTo(1);
    }

    [Test]
    public async Task HandlesAreComponentValuesAndEvidenceExports()
    {
        var farm = new Farm();
        using var evidence = farm.World.Subscribe(new MutationFilter { Fields = [farm.Workshops.Field("Completion"), farm.Completions.Field("Due")] });
        farm.Clock.Execute(farm.Start, (false, 0));
        var records = evidence.Snapshot();
        using var stream = new MemoryStream();

        MutationExport.WriteJson(stream, records);
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());

        await Assert.That(records.Single(r => r.Store == farm.Workshops).After<RequestHandle>()).IsEqualTo(farm.State.Completion);
        await Assert.That(records.Count(r => r.Kind == MutationKind.RequestScheduled)).IsEqualTo(1);
        await Assert.That(json).Contains("RequestScheduled");
        await Assert.That(json).Contains(farm.State.Completion.ToString());
    }
}
