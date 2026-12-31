namespace Engine.Navigation.Tests;

/// <summary>Staggered starts, the timing of a straightened path, and movement inside a larger rejected operation.</summary>
public class CorrectionTests
{
    /// <summary>The least distance over a tick between two actors, each a timed polyline of (seconds, x, z).</summary>
    private static double Least((double T, double X, double Z)[] a, (double T, double X, double Z)[] b)
    {
        var least = double.MaxValue;
        for (var i = 0; i <= 100_000; i++)
        {
            var t = 0.1 * i / 100_000;
            var (p, q) = (At(a, t), At(b, t));
            least = Math.Min(least, Math.Sqrt(Math.Pow(p.X - q.X, 2) + Math.Pow(p.Z - q.Z, 2)));
        }

        return least;

        static (double X, double Z) At((double T, double X, double Z)[] path, double t)
        {
            for (var k = 1; k < path.Length; k++)
            {
                var (from, to) = (path[k - 1], path[k]);
                if (t < to.T)
                {
                    var part = Math.Max(0, (t - from.T) / (to.T - from.T));
                    return (from.X + ((to.X - from.X) * part), from.Z + ((to.Z - from.Z) * part));
                }
            }

            return (path[^1].X, path[^1].Z);
        }
    }

    [Test]
    [Arguments(300, true)]
    [Arguments(300, false)]
    [Arguments(350, true)]
    public async Task An_actor_that_starts_within_the_tick_stands_until_it_does(int z, bool passerFirst)
    {
        // The passer crosses a metre in the whole tick. The other, 60 cm ahead of it, asks to move aside only
        // 60 ms in: from 300 the passer is on top of it just then, from 350 it has room.
        var world = new NavWorld(
            NavWorld.Square(), policies: [NavWorld.Walk(speed: 1000), NavWorld.Walk("fast", speed: 2500)]);
        var passer = passerFirst ? world.Actor(300, 300) : default;
        var late = world.Actor(360, z);
        passer = passerFirst ? passer : world.Actor(300, 300);
        world.Interact(passer, uint.MaxValue, radius: 10);
        world.Interact(late, uint.MaxValue, radius: 10);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(passer), 1, 0));
        var control = world.Acquire(late, "fast");
        world.Run(0.06);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(control, 0, 1));
        world.Run(0.04);

        var (to, aside) = (world.Position(passer), world.Position(late));
        var least = Least(
            [(0, 300, 300), (0.1, to.X, to.Z)], [(0, 360, z), (0.06, 360, z), (0.1, aside.X, aside.Z)]);
        await Assert.That(least).IsGreaterThanOrEqualTo(20 - 1e-6);
        await Assert.That(aside).IsEqualTo((360, z + 100));
        await Assert.That(to.X).IsEqualTo(z == 300 ? 300 : 400);
    }

    [Test]
    public async Task A_straightened_path_keeps_the_time_its_actor_spends_near_the_end()
    {
        // Twenty five centimetres at full speed, then slow ground: the actor is at 325 from 25 ms on. Another
        // crosses 15 cm ahead of there at 30 ms.
        var world = new NavWorld(
            NavWorld.Square().Material("mud", 330, 299, 400, 301),
            policies: [NavWorld.Walk(speed: 1000) with { MaterialSpeeds = new Dictionary<string, double> { ["mud"] = 0.001 } }]);
        var walker = world.Actor(300, 300);
        var crosser = world.Actor(340, 270);
        world.Interact(walker, uint.MaxValue, radius: 10);
        world.Interact(crosser, uint.MaxValue, radius: 10);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(walker), 1, 0));
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(crosser), 0, 1));
        world.Run(0.1);

        var (first, second) = (world.Position(walker), world.Position(crosser));
        var least = Least(
            [(0, 300, 300), (0.025, first.X, 300), (0.1, first.X, 300)], [(0, 340, 270), (0.1, second.X, second.Z)]);
        await Assert.That(first).IsEqualTo((325, 300));
        await Assert.That(least).IsGreaterThanOrEqualTo(20 - 1e-6);
    }

    private static Operation<bool, CommitResult> Composed<TArgs>(Operation<TArgs, CommitResult> part, TArgs args) =>
        Operation.Define<bool, CommitResult>("test.composed", part.Access, (context, commit) => context.Atomic(
            (part, args, commit), static (scope, s) =>
            {
                var result = s.part.Invoke(scope, s.args);
                if (result.Status == CommitStatus.Rejected)
                {
                    return Decision.Reject(result.Reason!);
                }

                return s.commit ? Decision.Commit : Decision.Reject("test.outer");
            }));

    private static NavWorld Walled() => new(
        NavWorld.Square(2000).Restrict("ground", 900, 0, 940, 900).Restrict("ground", 900, 1100, 940, 2000),
        policies: [NavWorld.Walk(speed: 2000)]);

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_movement_batch_inside_a_larger_operation_leaves_a_route_that_can_be_walked(bool commit)
    {
        var world = Walled();
        var actor = world.Actor(700, 700);
        var receipt = world.Go(actor, world.At(1400, 1500));
        world.Run(0.1);
        var tick = default(PeriodicTick);
        var walkedInside = 0;

        // Repeatedly, across the corners of the way through: time passes short of the schedule, then the batch
        // runs inside an operation of the game's.
        for (var i = 0; i < 12 && !world.Inspect(receipt).Terminal; i++)
        {
            world.Run(0.05);
            var (mover, position) = (world.Mover(actor), world.Position(actor));
            var result = world.Clock.Execute(Composed(world.Movement.Step, tick), commit);
            await Assert.That(result.IsCommitted).IsEqualTo(commit);
            if (!commit)
            {
                await Assert.That(world.Mover(actor)).IsEqualTo(mover);
                await Assert.That(world.Position(actor)).IsEqualTo(position);
            }

            walkedInside += world.Position(actor) == position ? 0 : 1;
            world.Run(0.05);
        }

        world.Run(2);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
        await Assert.That(walkedInside > 0).IsEqualTo(commit);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_rejected_transition_completion_leaves_the_entry_and_a_route_that_can_be_walked(bool stepToo)
    {
        var manifest = NavWorld.Square().Context("roof")
            .Domain("top", "roof", Manifest.Box(0, 0, 3000, 3000))
            .Restrict("roof", 900, 0, 940, 900).Restrict("roof", 900, 1100, 940, 3000)
            .Connect("up", "ground", (500, 500), "roof", (500, 500));
        var world = new NavWorld(manifest,
            profiles: [NavWorld.Walker(connections: "up") with { Domains = ["land", "top"] }],
            policies: [NavWorld.Walk(speed: 2000)]);
        var actor = world.Actor(100, 500);
        var receipt = world.Go(actor, world.At(1400, 1500, "roof"));
        world.Run(1);
        var state = world.Inspect(receipt);
        await Assert.That(state.Status).IsEqualTo(MovementStatus.AwaitingTransition);
        var mover = world.Mover(actor);
        var body = world.Body(actor);
        var member = world.Edit(c => c.Read(world.Navigation.Members).Get(actor));
        world.Run(0.05);

        // The completion succeeds inside a larger operation, which may go on to run a batch, and is then refused.
        var completion = new TransitionCompletion(receipt, state.Transition);
        var outer = Operation.Define<bool, CommitResult>(
            "test.outer", AccessSet.Union(world.Movement.CompleteTransition.Access, world.Movement.Step.Access),
            (context, batch) => context.Atomic((world.Movement, completion, batch), static (scope, s) =>
            {
                var inner = s.Movement.CompleteTransition.Invoke(scope, s.completion);
                if (s.batch)
                {
                    s.Movement.Step.Invoke(scope, default);
                }

                return Decision.Reject(inner.Status == CommitStatus.Rejected ? inner.Reason! : "test.outer");
            }));
        var result = world.Clock.Execute(outer, stepToo);
        await Assert.That(result.Reason).IsEqualTo("test.outer");
        await Assert.That(world.Mover(actor)).IsEqualTo(mover);
        await Assert.That(world.Body(actor)).IsEqualTo(body);
        await Assert.That(world.Edit(c => c.Read(world.Navigation.Members).Get(actor))).IsEqualTo(member);
        await Assert.That(world.Inspect(receipt)).IsEqualTo(state);

        world.Run(0.3);
        await Assert.That(world.Position(actor)).IsEqualTo((500, 500));
        var allowed = world.Clock.Execute(world.Movement.CompleteTransition, completion);
        await Assert.That(allowed.IsCommitted).IsTrue();
        world.Run(2);
        await Assert.That(world.Inspect(receipt).Status).IsEqualTo(MovementStatus.Arrived);
        await Assert.That(world.Position(actor)).IsEqualTo((1400, 1500));
        await Assert.That(world.Movement.Routes.Live).IsEqualTo(0);
        await Assert.That(world.Navigation.Statistics.Meshes).IsEqualTo(0);
    }
}
