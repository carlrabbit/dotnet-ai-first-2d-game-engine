using static Engine.Simulation.Tests.Time;

namespace Engine.Simulation.Tests;

/// <summary>Semantic time, clock authority and periodic schedules.</summary>
public sealed class TemporalClockTests
{
    [Test]
    public async Task FixedStepSystemsKeepTheirPhaseWithoutDriftHoweverAdvancementIsCut()
    {
        var whole = Run(static clock => clock.AdvanceTo(AtSeconds(3)));
        var chunked = Run(static clock =>
        {
            while (clock.Now < AtSeconds(3))
            {
                clock.AdvanceTo(At(Math.Min(clock.Now.Ticks + 7_001, AtSeconds(3).Ticks)));
            }
        });
        var budgeted = Run(static clock =>
        {
            while (clock.AdvanceTo(AtSeconds(3), budget: 1).Status == AdvanceStatus.BudgetExhausted)
            {
            }
        });

        var fast = Enumerable.Range(1, 30).Select(i => $"fast@{i * 100_000} +100000");
        var slow = Enumerable.Range(1, 3).Select(i => $"slow@{i * 1_000_000} +1000000");
        await Assert.That(whole.Order().SequenceEqual(fast.Concat(slow).Order())).IsTrue();
        await Assert.That(chunked.Order().SequenceEqual(whole.Order())).IsTrue();
        await Assert.That(budgeted.Order().SequenceEqual(whole.Order())).IsTrue();

        static List<string> Run(Action<SimulationCoordinator> advance)
        {
            var clock = new SimulationWorld().Coordinate();
            var log = new List<string>();
            var sync = new Lock();
            Operation<PeriodicTick, CommitResult> System(string name) => Operation.Define<PeriodicTick, CommitResult>(name, AccessSet.None, (context, tick) =>
            {
                lock (sync)
                {
                    log.Add($"{name}@{context.Now.Ticks} +{tick.Elapsed.Microseconds}");
                }

                return default;
            });
            clock.AddFixedStep(System("fast"), Ms(100), AtMs(100));
            clock.AddFixedStep(System("slow"), Seconds(1), AtSeconds(1));
            advance(clock);
            return log;
        }
    }

    [Test]
    public async Task ElapsedTimeFollowsSuccessThroughRejectionAndFaultWhileThePhaseStays()
    {
        var clock = new SimulationWorld().Coordinate();
        var seen = new List<(long At, long Elapsed)>();
        var system = clock.AddElapsed(
            Operation.Define<PeriodicTick, CommitResult>("integrate", AccessSet.None, (context, tick) =>
            {
                seen.Add((context.Now.Ticks / 1_000, tick.Elapsed.Microseconds / 1_000));
                return context.Now == AtMs(2_000)
                    ? context.Atomic(0, static (_, _) => Decision.Reject("too cold"))
                    : context.Now == AtMs(3_000) ? throw new InvalidDataException("broken") : default;
            }),
            Seconds(1),
            firstDue: AtMs(1_000),
            baseline: AtMs(400));

        var first = clock.AdvanceTo(AtSeconds(10));
        var held = (system.NextDue, system.LastSuccess, clock.Now);
        var again = clock.AdvanceTo(AtSeconds(10));
        clock.Acknowledge();
        var resumed = clock.AdvanceTo(AtSeconds(4));

        await Assert.That((first.Status, first.Rejected, first.Faulted)).IsEqualTo((AdvanceStatus.Faulted, 1, 1));
        await Assert.That(held).IsEqualTo((AtSeconds(3), AtSeconds(1), AtSeconds(3)));
        await Assert.That((again.Status, again.Dispatched)).IsEqualTo((AdvanceStatus.Faulted, 0));
        await Assert.That(resumed.Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That(seen.SequenceEqual([(1_000, 600), (2_000, 1_000), (3_000, 2_000), (4_000, 3_000)])).IsTrue();
        await Assert.That(system.NextDue).IsEqualTo(AtSeconds(5));
    }

    [Test]
    public async Task ACoordinatedWorldRefusesCallerSuppliedTime()
    {
        var world = new SimulationWorld();
        var echo = Operation.Define<int, long>("echo", AccessSet.None, static (context, _) => context.Now.Ticks);
        using var batch = new ExecutionBatch();
        batch.Add(echo, 1);
        world.Setup(static _ => 0, ExecutionStamp.AtTick(90));
        var clock = world.Coordinate();

        var codes = new[]
        {
            Wait.CodeOf(() => world.Execute(echo, 1, ExecutionStamp.AtTick(7))),
            Wait.CodeOf(() => world.Execute(echo, 1)),
            Wait.CodeOf(() => world.Setup(static _ => 0)),
            Wait.CodeOf(() => world.Setup(static _ => 0, ExecutionStamp.AtTick(7))),
            Wait.CodeOf(() => world.Run(batch, ExecutionStamp.AtTick(7))),
            Wait.CodeOf(() => world.Run(batch, default, ExecutionMode.Serial)),
            Wait.CodeOf(() => world.Coordinate()),
        };
        clock.AdvanceTo(At(25));
        var at = (clock.Execute(echo, 1), clock.Setup(static context => context.Now.Ticks), clock.Run(batch).Succeeded);

        await Assert.That(codes.SequenceEqual(["time.coordinated", "time.coordinated", "time.coordinated", "time.coordinated", "time.coordinated", "time.coordinated", "time.coordinated"])).IsTrue();
        await Assert.That(at).IsEqualTo((25L, 25L, 1));
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }

    [Test]
    public async Task AStandaloneWorldKeepsItsStampsAndCannotBeCoordinatedAfterGameplay()
    {
        var world = new SimulationWorld();
        var echo = Operation.Define<int, long>("echo", AccessSet.None, static (context, _) => context.Now.Ticks);
        var later = world.Execute(echo, 1, ExecutionStamp.AtTick(50));
        var earlier = world.Execute(echo, 1, ExecutionStamp.AtTick(3));

        await Assert.That((later, earlier)).IsEqualTo((50L, 3L));
        await Assert.That(Wait.CodeOf(() => world.Coordinate())).IsEqualTo("time.started");
    }

    [Test]
    [Arguments(90L)]
    [Arguments(-5L)]
    public async Task StateCommittedAtACallerSuppliedInstantKeepsTheWorldStandalone(long tick)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var echo = Operation.Define<int, long>("echo", AccessSet.None, static (context, _) => context.Now.Ticks);
        world.Setup(
            context =>
            {
                context.Write(numbers).Add(context.CreateEntity(), 1);
                return 0;
            },
            ExecutionStamp.AtTick(tick));

        var code = Wait.CodeOf(() => world.Coordinate());
        var still = world.Execute(echo, 1, ExecutionStamp.AtTick(3));

        await Assert.That((code, still)).IsEqualTo(("time.started", 3L));
    }

    [Test]
    public async Task SetupAtTheOriginOrWithoutACommitStillAllowsACoordinator()
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        numbers.Require("positive", static (in int n) => n > 0);
        int Add(SimContext context, int value)
        {
            context.Write(numbers).Add(context.CreateEntity(), value);
            return value;
        }

        world.Setup(context => Add(context, 1));
        world.Setup(context => Add(context, 2), new ExecutionStamp(SimulationInstant.Zero, Correlation: 7));
        var refused = Wait.CodeOf(() => world.Setup(context => Add(context, -1), ExecutionStamp.AtTick(90)));
        world.Setup(static _ => 0, ExecutionStamp.AtTick(90));

        var clock = world.Coordinate();

        await Assert.That((refused, clock.Now)).IsEqualTo(("setup.rejected", SimulationInstant.Zero));
        await Assert.That(Wait.CodeOf(() => world.Setup(static _ => 0))).IsEqualTo("time.coordinated");
    }

    [Test]
    public async Task PastInstantsAndOverflowAreRefused()
    {
        var clock = new SimulationWorld().Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var tick = Operation.Define<PeriodicTick, CommitResult>("tick", AccessSet.None, static (_, _) => default);
        clock.AdvanceTo(AtSeconds(2));

        await Assert.That(Wait.CodeOf(() => clock.AdvanceTo(AtSeconds(1)))).IsEqualTo("time.past");
        await Assert.That(Wait.CodeOf(() => clock.AdvanceBy(Seconds(-1)))).IsEqualTo("time.past");
        await Assert.That(Wait.CodeOf(() => clock.Schedule(queue, AtSeconds(1), 0))).IsEqualTo("time.past");
        await Assert.That(Wait.CodeOf(() => clock.Schedule(queue, At(-1), 0))).IsEqualTo("time.past");
        await Assert.That(Wait.CodeOf(() => clock.AddFixedStep(tick, Seconds(1), AtSeconds(1)))).IsEqualTo("time.past");
        await Assert.That(Wait.CodeOf(() => clock.AddFixedStep(tick, SimulationDuration.Zero, AtSeconds(3)))).IsEqualTo("time.interval");
        await Assert.That(Wait.CodeOf(() => clock.AddElapsed(tick, Seconds(1), AtSeconds(3), AtSeconds(4)))).IsEqualTo("time.baseline");
        await Assert.That(() => clock.AdvanceBy(new SimulationDuration(long.MaxValue))).Throws<OverflowException>();
        await Assert.That(() => SimulationDuration.FromSeconds(long.MaxValue / 1_000)).Throws<OverflowException>();
        await Assert.That(clock.Now).IsEqualTo(AtSeconds(2));
    }

    [Test]
    public async Task AScheduleAtTheEndOfTimeRunsOnce()
    {
        var clock = new SimulationWorld().Coordinate();
        var runs = 0;
        clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("last", AccessSet.None, (_, _) =>
            {
                runs++;
                return default;
            }),
            Seconds(1),
            At(long.MaxValue - 5));

        var result = clock.AdvanceTo(At(long.MaxValue));

        await Assert.That((result.Status, runs)).IsEqualTo((AdvanceStatus.Reached, 1));
    }

    [Test]
    public async Task HostRequestsWaitForTheRunningAdvancement()
    {
        var clock = new SimulationWorld().Coordinate();
        using var running = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>("slow", AccessSet.None, (context, _) =>
            {
                if (context.Now == AtSeconds(1))
                {
                    running.Set();
                    Wait.For(release);
                }

                return default;
            }),
            Seconds(1),
            AtSeconds(1));

        // The host request conflicts with nothing, so only the coordinator can hold it back.
        var seen = 0L;
        var host = new Thread(() =>
        {
            Wait.For(running);
            seen = clock.Execute(Operation.Define<int, long>("echo", AccessSet.None, static (context, _) => context.Now.Ticks), 0);
        });
        var advance = Wait.Start(() => clock.AdvanceTo(AtSeconds(2)));
        host.Start();
        Wait.For(running);
        Wait.Until(() => (host.ThreadState & System.Threading.ThreadState.WaitSleepJoin) != 0 && running.IsSet);
        release.Set();
        Wait.For(advance);
        host.Join();

        await Assert.That(seen).IsEqualTo(AtSeconds(2).Ticks);
    }

    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task CodeInsideTheWorldCannotReachTheClock(ExecutionMode mode)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var clock = world.Coordinate();
        var queue = clock.RegisterRequests<int>("queue");
        var codes = new System.Collections.Concurrent.ConcurrentBag<string>();
        MutationSubscription? subscription = null;
        Action[] calls =
        [
            () => clock.AdvanceTo(AtSeconds(9)),
            () => clock.Execute(Operation.Define<int, int>("echo", AccessSet.None, static (_, n) => n), 0),
            () => clock.Setup(static _ => 0),
            () => clock.Schedule(queue, AtSeconds(9), 0),
            () => clock.TryGet(queue, default, out _),
            () => clock.Acknowledge(),
            () => clock.RegisterRequests<int>("late"),
        ];
        void Try()
        {
            foreach (var call in calls)
            {
                codes.Add(Wait.CodeOf(call));
            }
        }

        subscription = world.Subscribe(new MutationFilter(), _ =>
        {
            Try();
            subscription!.Dispose();
        });
        var add = Operation.Define<PeriodicTick, CommitResult>("add", AccessSet.Exclusive, (context, _) =>
        {
            Try();
            context.Write(numbers).Add(context.CreateEntity(), 1);
            return default;
        });
        clock.AddFixedStep(add, Seconds(1), AtSeconds(1));
        // Two independent systems form a group of their own, which in parallel mode runs on pool threads.
        for (var i = 0; i < 2; i++)
        {
            clock.AddFixedStep(
                Operation.Define<PeriodicTick, CommitResult>($"idle{i}", AccessSet.None, (_, _) =>
                {
                    Try();
                    return default;
                }),
                Seconds(1),
                AtSeconds(1));
        }

        var result = clock.AdvanceTo(AtSeconds(1), mode: mode);

        await Assert.That(result.Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That(codes.Count).IsEqualTo(4 * calls.Length);
        await Assert.That(codes.All(c => c == "operation.reentrant")).IsTrue();
        await Assert.That(subscription.IsDisposed).IsTrue();
        await Assert.That(subscription.CallbackFaultCount).IsEqualTo(0);
    }
}
