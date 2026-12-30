namespace Engine.Simulation.Tests;

/// <summary>What caller code running inside a world may do on its own thread, and what everyone else may do meanwhile.</summary>
public sealed class SynchronousBoundaryTests
{
    private static readonly Operation<int, int> Echo = Operation.Define<int, int>("echo", AccessSet.None, static (_, n) => n);

    [Test]
    [Arguments("execute")]
    [Arguments("setup")]
    [Arguments("run")]
    [Arguments("subscribe")]
    [Arguments("unsubscribe")]
    [Arguments("register")]
    [Arguments("require")]
    public async Task AnOperationCannotScheduleOrAdministerItsWorld(string call)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        var subscription = world.Subscribe(new MutationFilter());
        using var batch = new ExecutionBatch();
        batch.Add(Echo, 1);
        Action reenter = call switch
        {
            "execute" => () => world.Execute(Echo, 1),
            "setup" => () => world.Setup(_ => 0),
            "run" => () => world.Run(batch),
            "subscribe" => () => world.Subscribe(new MutationFilter()),
            "unsubscribe" => subscription.Dispose,
            "register" => () => world.RegisterComponent<long>("late"),
            _ => () => numbers.Require("late", static (in int _) => true),
        };

        var code = world.Execute(Operation.Define<Unit, string>("outer", (_, _) => Wait.CodeOf(reenter)), default);

        await Assert.That(code).IsEqualTo("operation.reentrant");
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }

    [Test]
    public async Task ABodyThatUsesAnotherWorldStaysRefusedByItsOwn()
    {
        var outer = new SimulationWorld();
        var other = new SimulationWorld();
        var codes = new List<string>();
        var inOther = Operation.Define<Unit, Unit>("other", AccessSet.None, (_, _) =>
        {
            codes.Add(Wait.CodeOf(() => outer.Execute(Echo, 1)));
            codes.Add(Wait.CodeOf(() => other.Execute(Echo, 1)));
            return default;
        });
        var inOuter = Operation.Define<Unit, int>("outer", AccessSet.None, (_, _) =>
        {
            other.Execute(inOther, default);

            // Back in the first boundary only: the other world is free again, this one is not.
            codes.Add(Wait.CodeOf(() => outer.Execute(Echo, 1)));
            return other.Execute(Echo, 7);
        });

        var result = outer.Execute(inOuter, default);

        await Assert.That(result).IsEqualTo(7);
        await Assert.That(codes.SequenceEqual(["operation.reentrant", "operation.reentrant", "operation.reentrant"])).IsTrue();
        await Assert.That((outer.Execute(Echo, 1), other.Execute(Echo, 2))).IsEqualTo((1, 2));
    }

    [Test]
    public async Task ACallbackMayOnlyUnsubscribeAlsoFromAnOperationOfAnotherWorld()
    {
        var world = new SimulationWorld();
        var other = new SimulationWorld();
        var own = world.Subscribe(new MutationFilter());
        var codes = new List<string>();
        using var evidence = world.Subscribe(new MutationFilter(), _ =>
        {
            codes.Add(Wait.CodeOf(() => world.Execute(Echo, 1)));
            other.Execute(
                Operation.Define<Unit, Unit>("relay", AccessSet.None, (_, _) =>
                {
                    codes.Add(Wait.CodeOf(() => world.Execute(Echo, 1)));
                    codes.Add(Wait.CodeOf(own.Dispose));
                    return default;
                }),
                default);
        });

        world.Setup(s => s.CreateEntity());

        await Assert.That(codes.SequenceEqual(["operation.reentrant", "operation.reentrant", "none"])).IsTrue();
        await Assert.That(own.IsDisposed).IsTrue();
        await Assert.That(evidence.CallbackFaultCount).IsEqualTo(0);
    }

    [Test]
    [Arguments("operation")]
    [Arguments("setup")]
    [Arguments("serial batch")]
    [Arguments("parallel batch")]
    [Arguments("invariant")]
    [Arguments("callback")]
    public async Task AnExceptionLeavesItsThreadUsable(string source)
    {
        var world = new SimulationWorld();
        var numbers = world.RegisterComponent<int>("number");
        world.Setup(s =>
        {
            s.Write(numbers).Add(s.CreateEntity(), 1);
            return 0;
        });
        var fail = Operation.Define<Unit, int>("fail", AccessSet.None, static (_, _) => throw new InvalidDataException("body"));
        using var batch = new ExecutionBatch();
        batch.Add(fail, default);

        // Everything runs on one thread, so a boundary left behind would refuse the last call.
        var after = await Task.Factory.StartNew(
            () =>
            {
                try
                {
                    switch (source)
                    {
                        case "operation":
                            world.Execute(fail, default);
                            break;
                        case "setup":
                            world.Setup<int>(_ => throw new InvalidDataException("body"));
                            break;
                        case "serial batch":
                            world.Run(batch, default, ExecutionMode.Serial);
                            break;
                        case "parallel batch":
                            world.Run(batch);
                            break;
                        case "invariant":
                            numbers.Require("throws", static (in int _) => throw new InvalidDataException("body"));
                            break;
                        default:
                            using (world.Subscribe(new MutationFilter(), _ => throw new InvalidDataException("body")))
                            {
                                world.Setup(s => s.CreateEntity());
                            }

                            break;
                    }
                }
                catch (InvalidDataException)
                {
                }

                return world.Execute(Echo, 5);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        await Assert.That(after).IsEqualTo(5);
        await Assert.That(world.Admission).IsEqualTo((0, 0));
    }

    [Test]
    public async Task AnIndependentCallerIsAdmittedWhileAnOperationRuns()
    {
        var world = new SimulationWorld();
        using var running = new ManualResetEventSlim();
        using var served = new ManualResetEventSlim();
        var result = 0;
        var independent = Wait.Start(() =>
        {
            Wait.For(running);
            result = world.Execute(Echo, 5);
            served.Set();
        });

        world.Execute(
            Operation.Define<Unit, Unit>("running", AccessSet.None, (_, _) =>
            {
                running.Set();
                Wait.For(served);
                return default;
            }),
            default);
        Wait.For(independent);

        await Assert.That(result).IsEqualTo(5);
    }
}
