using static Engine.Simulation.Tests.Time;

namespace Engine.Simulation.Tests;

/// <summary>Waves, groups, ordering and overlap: a zombie population.</summary>
public sealed class TemporalExecutionTests
{
    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task PartitionedNeedsRunBeforeMovementAndReachTheSameState(ExecutionMode mode)
    {
        var world = new SimulationWorld();
        var hunger = world.RegisterComponent<int>("hunger");
        var position = world.RegisterComponent<int>("position");
        var ids = world.Setup(context =>
        {
            var created = new EntityId[64];
            for (var i = 0; i < created.Length; i++)
            {
                created[i] = context.CreateEntity();
                context.Write(hunger).Add(created[i], 0);
                context.Write(position).Add(created[i], 0);
            }

            return created;
        });
        var clock = world.Coordinate();
        using var barrier = new Barrier(2);
        var needs = KeyRange.Partition(ids.Length, 2).Select((range, i) => (WorkSource)clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>($"needs{i}", AccessSet.Of(Access.Write(hunger, range)), (context, _) =>
            {
                // Passing the barrier proves that both partitions were inside their bodies at once.
                if (mode == ExecutionMode.Parallel)
                {
                    Wait.For(barrier);
                }

                context.Write(hunger).Update(0, static (EntityId _, ref int h, int _) => h++);
                return default;
            }),
            Ms(500),
            AtMs(500))).ToArray();
        clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("movement", AccessSet.Of(Access.Read(hunger), Access.Write(position)), (context, _) =>
            {
                var needsNow = context.Read(hunger);
                var places = context.Write(position);
                foreach (var id in places)
                {
                    places.Set(id, places.Get(id) + needsNow.Get(id));
                }

                return default;
            }),
            Ms(500),
            AtMs(500),
            needs);

        var result = clock.AdvanceTo(AtSeconds(2), mode: mode);
        var final = clock.Execute(
            Operation.Define<Unit, int[]>("read", AccessSet.Of(Access.Read(position)), (context, _) =>
            {
                var values = new int[ids.Length];
                for (var i = 0; i < ids.Length; i++)
                {
                    values[i] = context.Read(position).Get(ids[i]);
                }

                return values;
            }),
            default);

        await Assert.That(result.Dispatched).IsEqualTo(12);
        await Assert.That(final.All(p => p == 1 + 2 + 3 + 4)).IsTrue();
    }

    [Test]
    public async Task SimultaneousConflictingRequestsRunInTheirDeclaredOrder()
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var bites = clock.RegisterRequests<int>("bite");
        var executed = new List<int>();
        clock.Handle(bites, Operation.Define<int, CommitResult>("bite", AccessSet.Of(Access.Write(log)), (context, name) =>
        {
            executed.Add(name);
            context.Write(log).Set(new StockAddress(0, 0), name);
            return default;
        }));
        const int Count = 200;
        var expected = new List<int>();
        for (var round = 1; round <= 5; round++)
        {
            var due = AtSeconds(round);
            for (var i = 0; i < Count; i++)
            {
                // Later insertions get earlier orders in blocks of ten; insertion decides inside a block.
                clock.Schedule(bites, due, (round * 1_000) + i, order: (Count - 1 - i) / 10);
            }

            expected.AddRange(Enumerable.Range(0, Count).OrderBy(i => (Count - 1 - i) / 10).ThenBy(i => i).Select(i => (round * 1_000) + i));
        }

        var result = clock.AdvanceTo(AtSeconds(5));

        await Assert.That(result.Dispatched).IsEqualTo(5 * Count);
        await Assert.That(executed.SequenceEqual(expected)).IsTrue();
    }

    [Test]
    public async Task IndependentWorkOverlapsAndNothingOvertakesAPendingConflict()
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var vat = world.RegisterStore("vat", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var executed = new List<string>();
        using var barrier = new Barrier(2);
        void Kind(string name, AccessSet access, Action body)
        {
            var queue = clock.RegisterRequests<int>(name);
            clock.Schedule(queue, At(1), 0);
            clock.Handle(queue, Operation.Define<int, CommitResult>(name, access, (_, _) =>
            {
                body();
                return default;
            }));
        }

        void Record(string name)
        {
            lock (executed)
            {
                executed.Add(name);
            }
        }

        // "last" conflicts only with "second", which waits for "first": it must not get ahead of "second".
        Kind("first", AccessSet.Of(Access.Write(vat)), () =>
        {
            Wait.For(barrier);
            Record("first");
        });
        Kind("second", AccessSet.Of(Access.Write(vat), Access.Write(log)), () => Record("second"));
        Kind("last", AccessSet.Of(Access.Write(log)), () => Record("last"));
        Kind("free", AccessSet.None, () => Wait.For(barrier));

        clock.AdvanceTo(At(1));

        await Assert.That(executed.SequenceEqual(["first", "second", "last"])).IsTrue();
    }

    [Test]
    public async Task ReschedulingRanksBehindThoseAlreadyWaiting()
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
        var first = clock.Schedule(queue, AtSeconds(1), 1);
        var second = clock.Schedule(queue, AtSeconds(1), 2);
        clock.Schedule(queue, AtSeconds(1), 3);
        clock.Reschedule(queue, first, AtSeconds(2));
        clock.Reschedule(queue, first, AtSeconds(1));
        clock.Reschedule(queue, second, AtSeconds(1));

        // Away and back inside one scope is no change, so the place is kept.
        var roundTrip = clock.Execute(
            Operation.Define<Unit, CommitResult>("round trip", AccessSet.Of(Access.Structure(queue)), (context, _) =>
                context.Atomic(second, (scope, handle) =>
                {
                    scope.Write(queue).Reschedule(handle, AtSeconds(9), order: -1);
                    scope.Write(queue).Reschedule(handle, AtSeconds(1), order: 0);
                    return Decision.Commit;
                })),
            default);

        clock.AdvanceTo(AtSeconds(1));

        await Assert.That(roundTrip.Status).IsEqualTo(CommitStatus.NoChange);
        await Assert.That(executed.SequenceEqual([2, 3, 1])).IsTrue();
    }

    [Test]
    public async Task SchedulingConflictsSerializeWhileIndependentWorkOverlaps()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var followUps = clock.RegisterRequests<int>("follow up");
        var groans = clock.RegisterRequests<int>("groan");
        using var barrier = new Barrier(2);
        var inside = 0;
        var overlapped = false;
        var executed = new List<int>();
        Operation<PeriodicTick, CommitResult> Scheduler(int name, bool meet) => Operation.Define<PeriodicTick, CommitResult>(
            $"scheduler{name}",
            AccessSet.Of(Access.Structure(followUps)),
            (context, _) =>
            {
                overlapped |= Interlocked.Increment(ref inside) != 1;
                if (meet)
                {
                    Wait.For(barrier);
                }

                context.Write(followUps).ScheduleAfter(Seconds(1), name);
                Interlocked.Decrement(ref inside);
                return default;
            });
        clock.AddFixedStep(Scheduler(1, meet: true), Seconds(10), AtSeconds(1));
        clock.AddFixedStep(Scheduler(2, meet: false), Seconds(10), AtSeconds(1));
        clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("unrelated", AccessSet.None, (_, _) =>
            {
                Wait.For(barrier);
                return default;
            }),
            Seconds(10),
            AtSeconds(1));
        clock.Handle(followUps, Operation.Define<int, CommitResult>("follow up", AccessSet.Of(Access.Structure(groans)), (_, name) =>
        {
            executed.Add(name);
            return default;
        }));

        // Two requests of one queue overlap: dispatching them does not hold the queue.
        using var pair = new Barrier(2);
        clock.Handle(groans, Operation.Define<int, CommitResult>("groan", AccessSet.None, (_, _) =>
        {
            Wait.For(pair);
            return default;
        }));
        clock.Schedule(groans, AtSeconds(3), 1);
        clock.Schedule(groans, AtSeconds(3), 2);

        var result = clock.AdvanceTo(AtSeconds(3));

        await Assert.That((result.Status, result.Dispatched)).IsEqualTo((AdvanceStatus.Reached, 7));
        await Assert.That(overlapped).IsFalse();
        await Assert.That(executed.SequenceEqual([1, 2])).IsTrue();
    }

    [Test]
    public async Task OnlyPendingRequestsCanBeCancelledOnceAGroupIsDispatched()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var shots = clock.RegisterRequests<int>("shot");
        var walks = clock.RegisterRequests<int>("walk");
        var calls = clock.RegisterRequests<int>("call");
        var sameGroup = default(RequestHandle);
        var conflicting = default(RequestHandle);
        var laterGroup = default(RequestHandle);
        var outcomes = new List<(bool, bool, bool, bool)>();
        var walked = 0;
        var called = 0;
        var access = AccessSet.Of(Access.Structure(shots), Access.Structure(walks), Access.Structure(calls));
        var handled = clock.Handle(shots, Operation.Define<int, CommitResult>("shot", access, (context, n) =>
        {
            if (n == 1)
            {
                var own = context.Write(shots).TryGet(context.Request, out var self) && self.IsDispatched;
                outcomes.Add((
                    own,
                    context.Write(calls).Cancel(sameGroup),
                    context.Write(shots).Cancel(conflicting),
                    context.Write(walks).Cancel(laterGroup)));
            }

            return default;
        }));

        // The call handler claims nothing, so it shares a group with the first shot despite the shot's claim.
        clock.Handle(calls, Operation.Define<int, CommitResult>("call", AccessSet.None, (_, _) =>
        {
            Interlocked.Increment(ref called);
            return default;
        }));
        clock.Handle(
            walks,
            Operation.Define<int, CommitResult>("walk", AccessSet.None, (_, _) =>
            {
                walked++;
                return default;
            }),
            handled);
        clock.Schedule(shots, AtSeconds(1), 1);
        conflicting = clock.Schedule(shots, AtSeconds(1), 2);
        sameGroup = clock.Schedule(calls, AtSeconds(1), 4);
        laterGroup = clock.Schedule(walks, AtSeconds(1), 3);

        var result = clock.AdvanceTo(AtSeconds(1));

        // Dispatched: itself and the call of its group. Pending: the conflicting shot and the later level.
        await Assert.That(outcomes.Single()).IsEqualTo((true, false, true, true));
        await Assert.That((result.Dispatched, called, walked)).IsEqualTo((2, 1, 0));
    }

    [Test]
    [Arguments(ExecutionMode.Serial, int.MaxValue)]
    [Arguments(ExecutionMode.Parallel, int.MaxValue)]
    [Arguments(ExecutionMode.Serial, 1)]
    [Arguments(ExecutionMode.Parallel, 2)]
    public async Task WorkThatBecomesDueNowRunsInALaterWaveHoweverAdvancementIsCut(ExecutionMode mode, int budget)
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var spread = clock.RegisterRequests<int>("spread");
        var after = clock.RegisterRequests<int>("after");
        var executed = new List<string>();
        var infect = Operation.Define<int, CommitResult>("spread", AccessSet.Of(Access.Structure(spread), Access.Write(log)), (context, n) =>
        {
            executed.Add($"s{n}@{context.Now.Ticks}");
            if (n < 10)
            {
                // A lower order does not let new work into the wave that created it.
                context.Write(spread).Schedule(context.Now, n + 10, order: -1);
            }

            return default;
        });
        var spreading = clock.Handle(spread, infect);
        clock.Handle(
            after,
            Operation.Define<int, CommitResult>("after", AccessSet.Of(Access.Write(log)), (context, n) =>
            {
                executed.Add($"a{n}@{context.Now.Ticks}");
                return default;
            }),
            spreading);
        foreach (var n in new[] { 1, 2, 3 })
        {
            clock.Schedule(spread, At(5), n);
        }

        clock.Schedule(after, At(5), 1);
        clock.Schedule(spread, At(6), 20);

        var dispatched = 0;
        var calls = 0;
        AdvanceResult result;
        do
        {
            result = clock.AdvanceTo(At(10), budget, mode);
            dispatched += result.Dispatched;
            calls++;
        }
        while (result.Status == AdvanceStatus.BudgetExhausted);

        await Assert.That(executed.SequenceEqual(["s1@5", "s2@5", "s3@5", "a1@5", "s11@5", "s12@5", "s13@5", "s20@6"])).IsTrue();
        await Assert.That((result.Status, dispatched, calls > 1)).IsEqualTo((AdvanceStatus.Reached, 8, budget != int.MaxValue));
    }

    [Test]
    public async Task ARunawayInstantIsReportedAcrossSmallBudgetsAndDropsNothing()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var loop = clock.RegisterRequests<int>("loop");
        var runs = 0;
        var current = default(RequestHandle);
        clock.Handle(loop, Operation.Define<int, CommitResult>("loop", AccessSet.Of(Access.Structure(loop)), (context, n) =>
        {
            runs++;
            current = context.Write(loop).Schedule(context.Now, n);
            return default;
        }));
        clock.Schedule(loop, At(5), 1);
        clock.SameInstantWaveLimit = 5;

        var statuses = new List<AdvanceStatus>();
        for (var i = 0; i < 8; i++)
        {
            statuses.Add(clock.AdvanceTo(At(10), budget: 1).Status);
        }

        var stuck = (runs, clock.Now, clock.Storage(loop).Pending);
        var reported = clock.AdvanceTo(At(10));
        clock.SameInstantWaveLimit = 7;
        var raised = clock.AdvanceTo(At(10));
        var afterRaise = runs;
        clock.Cancel(loop, current);
        var released = clock.AdvanceTo(At(10));

        await Assert.That(statuses.Count(s => s == AdvanceStatus.BudgetExhausted)).IsEqualTo(5);
        await Assert.That(statuses.Skip(5).All(s => s == AdvanceStatus.SameInstantLimit)).IsTrue();
        await Assert.That(stuck).IsEqualTo((5, At(5), 1));
        await Assert.That((reported.Status, reported.DueRemaining)).IsEqualTo((AdvanceStatus.SameInstantLimit, 1));
        await Assert.That((raised.Status, afterRaise)).IsEqualTo((AdvanceStatus.SameInstantLimit, 7));
        await Assert.That((released.Status, released.Reached)).IsEqualTo((AdvanceStatus.Reached, At(10)));
    }

    [Test]
    public async Task HostWorkAtASettledInstantDoesNotAccumulateTowardsTheLimit()
    {
        var clock = new SimulationWorld().Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var runs = 0;
        clock.Handle(queue, Operation.Define<int, CommitResult>("run", AccessSet.None, (_, _) =>
        {
            runs++;
            return default;
        }));
        clock.SameInstantWaveLimit = 2;

        for (var i = 0; i < 10; i++)
        {
            clock.Schedule(queue, clock.Now, i);
            clock.AdvanceTo(clock.Now);
        }

        await Assert.That(runs).IsEqualTo(10);
    }

    [Test]
    public async Task AGroupLargerThanTheAdmissionWindowRunsCompletelyAndInOrder()
    {
        var world = new SimulationWorld();
        var log = world.RegisterStore("log", new LedgerLayout(1, 1), 0);
        var clock = world.Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var executed = new List<int>();
        var free = 0;
        var clean = Operation.Define<int, CommitResult>("logged", AccessSet.Of(Access.Write(log)), (_, n) =>
        {
            executed.Add(n);
            return default;
        });
        var other = clock.RegisterRequests<int>("other");
        clock.Handle(queue, clean);
        clock.Handle(other, Operation.Define<int, CommitResult>("free", AccessSet.None, (_, _) =>
        {
            Interlocked.Increment(ref free);
            return default;
        }));
        for (var i = 0; i < 5_000; i++)
        {
            clock.Schedule(queue, At(1), i);
            clock.Schedule(other, At(1), i);
        }

        var result = clock.AdvanceTo(At(1));

        await Assert.That(result.Dispatched).IsEqualTo(10_000);
        await Assert.That(executed.SequenceEqual(Enumerable.Range(0, 5_000))).IsTrue();
        await Assert.That(free).IsEqualTo(5_000);
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }
}
