namespace Engine.Gameplay.Tests;

public sealed class NeedConcurrencyTests
{
    /// <summary>A probe: its satisfaction waits, bounded, until another one is inside its operation too.</summary>
    private sealed class MeetingNeed(string name, Barrier meeting, int[] met) : NeedDefinition<double, int, int>(name, "u", 1, "constant", "none")
    {
        public override bool IsValid(in double state) => true;

        public override SimulationInstant BaselineOf(in double state) => default;

        public override double Evaluate(in double state, SimulationInstant at) => state;

        public override double Rebase(in double state, SimulationInstant at) => state;

        public override int ConditionOf(in double state) => 0;

        public override bool AcceptsCondition(in int condition) => true;

        public override double WithCondition(in double rebased, in int condition) => rebased;

        public override bool AcceptsInput(in int input) => true;

        public override double Satisfy(in double rebased, in int input)
        {
            if (meeting.SignalAndWait(TimeSpan.FromSeconds(10)))
            {
                Interlocked.Increment(ref met[0]);
            }

            return 0;
        }
    }

    [Test]
    [NotInParallel]
    public async Task SatisfactionsOfDifferentNeedsRunAtTheSameTimeUnderRealAdmission()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        using var meeting = new Barrier(2);
        var met = new int[1];
        var first = new Need<double, int, int>(world, new MeetingNeed("first", meeting, met));
        var second = new Need<double, int, int>(world, new MeetingNeed("second", meeting, met));
        var subject = clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(first.Store).Add(id, 1);
            context.Write(second.Store).Add(id, 1);
            return id;
        });
        using var batch = new ExecutionBatch();
        batch.Add(first.Satisfy, new NeedSatisfaction<int>(subject, 0));
        batch.Add(second.Satisfy, new NeedSatisfaction<int>(subject, 0));

        clock.Run(batch).ThrowIfFailed();

        await Assert.That(met[0]).IsEqualTo(2);
    }

    [Test]
    public async Task OnlyOperationsOnTheSameStoreConflict()
    {
        var world = new NeedsWorld();

        await Assert.That(world.Hunger.Satisfy.Access.ConflictsWith(world.Social.Satisfy.Access)).IsFalse();
        await Assert.That(world.Eat.Access.ConflictsWith(world.Meet.Access)).IsFalse();
        await Assert.That(world.Exercise.Satisfy.Access.ConflictsWith(world.Eat.Access)).IsFalse();
        // Different actors alone do not make two writes of one store independent.
        await Assert.That(world.Hunger.Satisfy.Access.ConflictsWith(world.Hunger.Satisfy.Access)).IsTrue();
    }
}
