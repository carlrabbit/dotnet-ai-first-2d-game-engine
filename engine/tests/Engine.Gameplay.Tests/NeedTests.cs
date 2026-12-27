namespace Engine.Gameplay.Tests;

/// <summary>Authoring, sparse membership, refusals and a need the shared code knows nothing about.</summary>
public sealed class NeedTests
{
    // A fourth need with other state and mathematics, defined here without any change to the shared code.
    private readonly record struct RestState(double Debt, SimulationInstant Since, SimulationInstant Woke);

    private readonly record struct Shift(int Weight);

    private readonly record struct Nap(int Hours);

    private sealed class RestNeed() : NeedDefinition<RestState, Shift, Nap>(
        "rest", "hours of sleep debt", 50, "debt plus the growth of the square root of hours awake", "weight ignores it")
    {
        public override bool IsValid(in RestState state) => state.Debt is >= 0 and <= 50 && state.Woke.Ticks >= 0 && state.Woke <= state.Since;

        public override SimulationInstant BaselineOf(in RestState state) => state.Since;

        public override double Evaluate(in RestState state, SimulationInstant at) =>
            Math.Min(Maximum, state.Debt + (Math.Sqrt(Hours(state.Woke, at)) - Math.Sqrt(Hours(state.Woke, state.Since))));

        public override RestState Rebase(in RestState state, SimulationInstant at) => state with { Debt = Evaluate(in state, at), Since = at };

        public override Shift ConditionOf(in RestState state) => default;

        public override bool AcceptsCondition(in Shift condition) => condition.Weight == 0;

        public override RestState WithCondition(in RestState rebased, in Shift condition) => rebased;

        public override bool AcceptsInput(in Nap input) => input.Hours > 0;

        public override RestState Satisfy(in RestState rebased, in Nap input) =>
            rebased with { Debt = Math.Max(0, rebased.Debt - input.Hours), Woke = rebased.Since };

        private static double Hours(SimulationInstant from, SimulationInstant to) => (to.Ticks - from.Ticks) / 3_600_000_000d;
    }

    /// <summary>A broken definition: each fault returns something that must not be committed.</summary>
    internal sealed class BrokenNeed() : NeedDefinition<double, int, int>("broken", "none", 1, "deliberately wrong", "wrong")
    {
        public override bool IsValid(in double state) => double.IsFinite(state);

        public override SimulationInstant BaselineOf(in double state) => default;

        public override double Evaluate(in double state, SimulationInstant at) => state;

        public override double Rebase(in double state, SimulationInstant at) => state == 0.4 ? 0.9 : state;

        public override int ConditionOf(in double state) => 0;

        public override bool AcceptsCondition(in int condition) => true;

        // 0 is what a release restores; 1 is out of bounds; 2 is in bounds with no usable motivation.
        public override double WithCondition(in double rebased, in int condition) =>
            condition switch { 1 => double.NaN, 0 or 2 => 1, _ => rebased };

        public override bool AcceptsInput(in int input) => true;

        public override double Satisfy(in double rebased, in int input) => input;

        public override double Motivate(in double state, double deprivation) => deprivation switch
        {
            0.7 => double.NegativeInfinity,
            0.8 => double.NaN,
            > 0.5 => double.PositiveInfinity,
            _ => 0,
        };
    }

    [Test]
    public async Task AFourthNeedComposesFromItsOwnDefinitionAlone()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var rest = new Need<RestState, Shift, Nap>(world, new RestNeed());
        var subject = clock.Setup(context => context.CreateEntity());

        await Assert.That(clock.Execute(rest.Attach, new NeedAttachment<RestState>(subject, new(4, default, default))).IsCommitted).IsTrue();
        clock.AdvanceBy(SimulationDuration.FromSeconds(25 * 3600));
        var reading = clock.Execute(rest.Read, new NeedQuery(subject));
        await Assert.That((reading.Need, reading.Subject, reading.At, reading.Deprivation, reading.Motivation))
            .IsEqualTo(("rest", subject, NeedSupport.At(25 * 3600), 9d, 9d));
        await Assert.That(clock.Execute(rest.Satisfy, new NeedSatisfaction<Nap>(subject, new(8))).IsCommitted).IsTrue();
        await Assert.That(clock.Execute(rest.Read, new NeedQuery(subject)).Deprivation).IsEqualTo(1d);
        // No prediction was authored.
        await Assert.That(clock.Execute(rest.Predict, new ThresholdQuery(subject, 20)).Outcome).IsEqualTo(ThresholdOutcome.Unknown);

        var catalog = CapabilityCatalog.Create(rest.Describe);
        await Assert.That(catalog.All.Single().Id).IsEqualTo("need.rest");
        await Assert.That(catalog.All.Single().Guarantees.Any(g => g.Contains("no threshold prediction"))).IsTrue();
    }

    [Test]
    public async Task MissingStaleForeignAndBadInputAreToldApart()
    {
        var world = new NeedsWorld();
        var without = world.SpawnCharacter(hunger: null);
        var gone = world.SpawnCharacter();
        var held = world.SpawnCharacter();
        world.Clock.Setup(context => context.DestroyEntity(gone));
        var foreign = new NeedsWorld().SpawnCharacter();
        world.Advance(100);

        NeedReading Read(EntityId id, SimulationInstant? at = null) => world.Clock.Execute(world.Hunger.Read, new NeedQuery(id, at));
        CommitResult Eat(EntityId id, double amount) =>
            world.Clock.Execute(world.Hunger.Satisfy, new NeedSatisfaction<Nutrition>(id, new(amount)));

        var missing = Read(without);
        await Assert.That((missing.Reason, double.IsNaN(missing.Deprivation))).IsEqualTo((NeedRejection.Missing, true));
        await Assert.That(Read(gone).Reason).IsEqualTo(NeedRejection.Subject);
        await Assert.That(Read(foreign).Reason).IsEqualTo(NeedRejection.Subject);
        await Assert.That(Read(default).Reason).IsEqualTo(NeedRejection.Subject);
        await Assert.That(Read(held, NeedSupport.At(99)).Reason).IsEqualTo(NeedRejection.Time);
        await Assert.That(Eat(without, 1).Reason).IsEqualTo(NeedRejection.Missing);
        await Assert.That(Eat(gone, 1).Reason).IsEqualTo(NeedRejection.Subject);
        await Assert.That(Eat(foreign, 1).Reason).IsEqualTo(NeedRejection.Subject);
        foreach (var amount in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            await Assert.That(Eat(held, amount).Reason).IsEqualTo(NeedRejection.Input);
        }

        await Assert.That(world.Clock.Execute(world.Hunger.Change, new NeedChange<HungerPace>(held, new(double.NaN))).Reason)
            .IsEqualTo(NeedRejection.Input);
        await Assert.That(world.Clock.Execute(world.Hunger.Applicable, held)).IsTrue();
        await Assert.That(world.Clock.Execute(world.Hunger.Applicable, without)).IsFalse();
    }

    [Test]
    public async Task AttachAndDetachKeepMembershipSparseAndRefuseUnusableState()
    {
        var world = new NeedsWorld();
        var subject = world.SpawnCharacter(hunger: null);
        var appetite = world.Appetites.IdOf("steady");
        world.Advance(10);
        CommitResult Attach(HungerState state) => world.Clock.Execute(world.Hunger.Attach, new NeedAttachment<HungerState>(subject, state));

        await Assert.That(Attach(new(default, 0, 1, default)).Reason).IsEqualTo(NeedRejection.State);
        await Assert.That(Attach(new(appetite, 101, 1, default)).Reason).IsEqualTo(NeedRejection.State);
        await Assert.That(Attach(new(appetite, double.NaN, 1, default)).Reason).IsEqualTo(NeedRejection.State);
        // A baseline in the future would make the present unanswerable.
        await Assert.That(Attach(new(appetite, 0, 1, NeedSupport.At(11))).Reason).IsEqualTo(NeedRejection.State);
        await Assert.That(Attach(new(appetite, 0, 1, new(-1))).Reason).IsEqualTo(NeedRejection.State);
        await Assert.That(Attach(new(appetite, 5, 1, NeedSupport.At(4))).IsCommitted).IsTrue();
        await Assert.That(Attach(new(appetite, 5, 1, NeedSupport.At(4))).Reason).IsEqualTo(NeedRejection.Attached);
        await Assert.That(world.Hunger(subject)).IsEqualTo(5 + (0.003 * 6)).Within(NeedSupport.Tolerance);
        await Assert.That(world.Clock.Execute(world.Hunger.Detach, subject).IsCommitted).IsTrue();
        await Assert.That(world.Clock.Execute(world.Hunger.Detach, subject).Reason).IsEqualTo(NeedRejection.Missing);
    }

    [Test]
    public async Task DefinitionsAreValidatedBeforeAnythingExists()
    {
        await Assert.That(() => new DefinitionCatalog<AppetiteDefinition>([new("a", -1, 1), new("b", double.NaN, 1)], HungerNeed.Validate))
            .Throws<DefinitionException>();
        // double.NaN has its sign bit set, so a sign check happens to refuse it; the other NaN passes one. Built from
        // bits because the compiler folds -double.NaN back to double.NaN.
        var unsignedNaN = BitConverter.Int64BitsToDouble(0x7FF8_0000_0000_0000);
        foreach (var bad in new[] { double.NaN, unsignedNaN, -1, 1_001, double.PositiveInfinity, double.NegativeInfinity })
        {
            await Assert.That(() => new SocialNeed(bad, 0)).Throws<ArgumentOutOfRangeException>();
            await Assert.That(() => new SocialNeed(0, bad)).Throws<ArgumentOutOfRangeException>();
        }

        _ = new SocialNeed(0, 0);
        _ = new SocialNeed(1_000, 1_000);
        var world = new SimulationWorld();
        _ = new Need<ExerciseState, Restlessness, Workout>(world, new ExerciseNeed());
        // A need's stable name is its store's name.
        await Assert.That(() => new Need<ExerciseState, Restlessness, Workout>(world, new ExerciseNeed())).Throws<Exception>();
    }

    [Test]
    public async Task AnInvalidAuthoredResultIsNeitherReportedNorCommitted()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var broken = new Need<double, int, int>(world, new BrokenNeed());
        var subject = clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(broken.Store).Add(id, 0.25);
            return id;
        });
        double Stored() => clock.Setup(context => context.Read(broken.Store).Get(subject));

        await Assert.That(clock.Execute(broken.Satisfy, new NeedSatisfaction<int>(subject, 7)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(clock.Execute(broken.Change, new NeedChange<int>(subject, 1)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(clock.Execute(broken.Hold, new NeedHoldRequest<int>(subject, 1, 1)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(Stored()).IsEqualTo(0.25);
        var estimate = clock.Execute(broken.Estimate, new NeedEstimateQuery<int>(subject, 1));
        await Assert.That(estimate.Before.IsAvailable).IsTrue();
        // Deprivation 1 is in bounds but its motivation is infinite.
        await Assert.That(estimate.After.Reason).IsEqualTo(NeedRejection.Result);
        clock.Setup(context => context.Write(broken.Store).Set(subject, 2));
        await Assert.That(clock.Execute(broken.Read, new NeedQuery(subject)).Reason).IsEqualTo(NeedRejection.Result);
    }

    [Test]
    public async Task AValidDeprivationWithNonFiniteMotivationNeverBecomesState()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var broken = new Need<double, int, int>(world, new BrokenNeed());
        var (subject, other) = clock.Setup(context =>
        {
            var first = context.CreateEntity();
            context.Write(broken.Store).Add(first, 0.25);
            return (first, context.CreateEntity());
        });
        double Stored() => clock.Setup(context => context.Read(broken.Store).Get(subject));
        bool Held() => clock.Setup(context => context.Read(broken.Holds).Has(subject));
        using var evidence = world.Subscribe(new MutationFilter());

        foreach (var deprivation in new[] { 1, 0.8, 0.7 })
        {
            await Assert.That(clock.Execute(broken.Attach, new NeedAttachment<double>(other, deprivation)).Reason)
                .IsEqualTo(NeedRejection.Result);
        }

        await Assert.That(clock.Execute(broken.Satisfy, new NeedSatisfaction<int>(subject, 1)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(clock.Execute(broken.Change, new NeedChange<int>(subject, 2)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(clock.Execute(broken.Hold, new NeedHoldRequest<int>(subject, 1, 2)).Reason).IsEqualTo(NeedRejection.Result);
        // A valid attachment in the same scope is rolled back with the refusal that follows it.
        var both = Composed.Atomic<int>(
            "broken.both",
            AccessSet.Union(broken.Attach.Access, broken.Satisfy.Access),
            (context, input) =>
            {
                var attached = broken.Attach.Invoke(context, new NeedAttachment<double>(other, 0.25));
                if (!attached.Succeeded())
                {
                    return Decision.Reject(attached.Reason!);
                }

                var satisfied = broken.Satisfy.Invoke(context, new NeedSatisfaction<int>(subject, input));
                return satisfied.Succeeded() ? Decision.Commit : Decision.Reject(satisfied.Reason!);
            });
        await Assert.That(clock.Execute(both, 1).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(clock.Execute(broken.Applicable, other)).IsFalse();
        await Assert.That((Stored(), Held())).IsEqualTo((0.25, false));
        await Assert.That(evidence.Drain()).IsEmpty();

        clock.Setup(context => context.Write(broken.Store).Set(subject, 0.4));
        await Assert.That(clock.Execute(broken.Rebase, subject).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That(Stored()).IsEqualTo(0.4);

        // A refused release keeps both the hold and the state.
        clock.Setup(context => context.Write(broken.Store).Set(subject, 0.25));
        await Assert.That(clock.Execute(broken.Hold, new NeedHoldRequest<int>(subject, 1, 3)).IsCommitted).IsTrue();
        await Assert.That(clock.Execute(broken.Release, new NeedRelease(subject, 1)).Reason).IsEqualTo(NeedRejection.Result);
        await Assert.That((Stored(), Held())).IsEqualTo((0.25, true));

        // Only a state that would be committed is judged, as in the estimate.
        clock.Setup(context => context.Write(broken.Store).Set(subject, 1));
        await Assert.That(clock.Execute(broken.Estimate, new NeedEstimateQuery<int>(subject, 0)).After.IsAvailable).IsTrue();
        await Assert.That(clock.Execute(broken.Satisfy, new NeedSatisfaction<int>(subject, 0)).IsCommitted).IsTrue();
        await Assert.That(Stored()).IsEqualTo(0d);
    }

    [Test]
    public async Task TheFourthNeedKeepsFractionalProgressionAcrossRebasing()
    {
        var world = new SimulationWorld();
        var clock = world.Coordinate();
        var rest = new Need<RestState, Shift, Nap>(world, new RestNeed());
        var (split, whole) = clock.Setup(context => (context.CreateEntity(), context.CreateEntity()));
        clock.Execute(rest.Attach, new NeedAttachment<RestState>(split, new(4, default, default)));
        clock.Execute(rest.Attach, new NeedAttachment<RestState>(whole, new(4, default, default)));

        const int Parts = 1_000;
        const int Seconds = 137;
        for (var i = 0; i < Parts; i++)
        {
            clock.AdvanceBy(SimulationDuration.FromSeconds(Seconds));
            clock.Execute(rest.Rebase, split);
        }

        var expected = 4 + Math.Sqrt(Parts * Seconds / 3600d);
        await Assert.That(clock.Execute(rest.Read, new NeedQuery(split)).Deprivation).IsEqualTo(expected).Within(1e-8);
        await Assert.That(clock.Execute(rest.Read, new NeedQuery(whole)).Deprivation).IsEqualTo(expected).Within(1e-8);
    }
}
