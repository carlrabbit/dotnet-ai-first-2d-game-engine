using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

public sealed class SynthesisTests
{
    [Test]
    public async Task AStartCompletesExactlyOnce()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var machine = game.SpawnMachine(100, 30);

        var estimate = game.Clock.Execute(synthesis.Estimate, machine);
        var start = game.Execute(synthesis.Start, machine);
        var spent = game.Stock(machine);
        var pending = game.Machine(machine).Pending;
        var busy = game.Execute(synthesis.Start, machine);
        // A second request for the same machine is not the one it waits for.
        game.Clock.Schedule(synthesis.Completions, game.Clock.Now + estimate.Duration, machine);
        // Dispatch counts include the once a second light drain of the same world.
        var early = game.Clock.AdvanceBy(estimate.Duration - SimulationDuration.FromMicroseconds(1));
        var due = game.Clock.AdvanceBy(SimulationDuration.FromMicroseconds(1));
        var later = game.Clock.AdvanceBy(Seconds(60));
        var done = game.Machine(machine);

        await Assert.That((estimate.CanStart, estimate.ProductAmount, estimate.Duration)).IsEqualTo((true, 5L, Seconds(3)));
        await Assert.That(estimate.Product).IsEqualTo(game.Resources.IdOf("fertilizer"));
        await Assert.That((start.IsCommitted, spent, pending.IsNone)).IsEqualTo((true, (60L, 20L, 0L), false));
        await Assert.That(busy.Reason).IsEqualTo(SynthesisRejection.Busy);
        await Assert.That((early.Dispatched, due.Dispatched, due.Rejected, later.Dispatched)).IsEqualTo((2, 3, 1, 60));
        await Assert.That((done.IsBusy, done.Last, done.Completed, game.Stock(machine))).IsEqualTo((false, SynthesisOutcome.Completed, 1L, (60L, 20L, 5L)));
    }

    [Test]
    public async Task AnEstimateIsRevalidatedAgainstTheStateAtStartAndCompletion()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var fertilizer = game.Resources.IdOf("fertilizer");
        var machine = game.SpawnMachine(40, 20, capacity: 100);

        var before = game.Clock.Execute(synthesis.Estimate, machine);
        game.Execute(synthesis.ConsumeEnergy, new QuantityChange(machine, game.Resources.IdOf("charge"), 1));
        var short_ = game.Execute(synthesis.Start, machine);
        var after = game.Clock.Execute(synthesis.Estimate, machine);
        game.Execute(synthesis.TransferEnergy, new QuantityTransfer(game.SpawnMachine(1, 0), machine, 1));
        var started = game.Execute(synthesis.Start, machine);
        // The output fills up while the run is under way.
        game.Execute(synthesis.ProduceProduct, new QuantityChange(machine, fertilizer, 99));
        var run = game.Clock.AdvanceBy(before.Duration);
        var done = game.Machine(machine);

        await Assert.That((before.CanStart, short_.Reason, after.Blocker))
            .IsEqualTo((true, QuantityRejection.Insufficient, QuantityRejection.Insufficient));
        await Assert.That(started.IsCommitted).IsTrue();
        // A terminal gameplay outcome with its cleanup committed, not a refused completion.
        await Assert.That((run.Dispatched, run.Rejected, done.IsBusy, done.Last, done.Completed))
            .IsEqualTo((4, 0, false, SynthesisOutcome.OutputBlocked, 0L));
        await Assert.That(game.Stock(machine)).IsEqualTo((0L, 10L, 99L));
    }

    [Test]
    public async Task AttachingDiagnosesDependenciesAndRemovalWaitsForIdle()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var recipe = synthesis.Recipes.IdOf("fertilizer");
        var foreign = new ReferenceGame().Synthesis.Recipes.IdOf("fertilizer");
        var bare = game.SpawnCharacter();
        var wrong = game.Probe(c =>
        {
            var id = c.CreateEntity();
            var biomass = game.Resources.IdOf("biomass");
            c.Write(synthesis.Energy).Add(id, new Reservoir(biomass, 1, 1));
            c.Write(synthesis.Material).Add(id, new Reservoir(biomass, 1, 1));
            c.Write(synthesis.Product).Add(id, new Reservoir(biomass, 1, 1));
            return id;
        });
        var machine = game.SpawnMachine(100, 30);
        string? Attach(EntityId id, DefinitionId<RecipeDefinition> with) => game.Execute(synthesis.Attach, new AttachSynthesizer(id, with)).Reason;

        var refusals = new[] { Attach(bare, recipe), Attach(wrong, recipe), Attach(wrong, foreign), Attach(machine, recipe) };
        var added = game.Probe(c => (c.Read(synthesis.Energy).Has(bare), c.Read(synthesis.Synthesizers).Has(bare), c.Read(synthesis.Synthesizers).Has(wrong)));
        var applicable = (game.Clock.Execute(synthesis.Applicable, machine), game.Clock.Execute(synthesis.Applicable, bare));
        game.Execute(synthesis.Start, machine);
        var whileBusy = game.Execute(synthesis.Detach, machine).Reason;
        var cancelled = game.Execute(synthesis.Cancel, machine);
        var idle = game.Execute(synthesis.Cancel, machine).Reason;
        var pending = game.Clock.Storage(synthesis.Completions).Pending;
        var last = game.Machine(machine).Last;
        var detached = game.Execute(synthesis.Detach, machine);
        var gone = game.Execute(synthesis.Start, machine).Reason;
        var again = game.Execute(synthesis.Attach, new AttachSynthesizer(machine, recipe));

        await Assert.That(refusals.SequenceEqual(
        [
            SynthesisRejection.MissingEnergy, QuantityRejection.Incompatible,
            SynthesisRejection.UnknownRecipe, SynthesisRejection.AlreadyAttached,
        ])).IsTrue();
        await Assert.That(added).IsEqualTo((false, false, false));
        await Assert.That(applicable).IsEqualTo((true, false));
        // Applicable is structural; whether it can happen now is feasibility.
        await Assert.That((game.Clock.Execute(synthesis.HoldsQuantity, machine), game.Clock.Execute(synthesis.HoldsQuantity, bare))).IsEqualTo((true, false));
        await Assert.That((game.Clock.Execute(synthesis.Transferable, (machine, bare)), game.Clock.Execute(synthesis.Restockable, (machine, game.SpawnMachine(0, 0))))).IsEqualTo((false, true));
        await Assert.That((whileBusy, cancelled.IsCommitted, idle, pending, last))
            .IsEqualTo((SynthesisRejection.Busy, true, SynthesisRejection.Idle, 0, SynthesisOutcome.Cancelled));
        await Assert.That((detached.IsCommitted, gone, again.IsCommitted)).IsEqualTo((true, SynthesisRejection.NoSynthesizer, true));
        // Spent at start: cancelling returns nothing.
        await Assert.That(game.Stock(machine)).IsEqualTo((60L, 20L, 0L));
    }

    [Test]
    public async Task StaleCompletionsHaveNoEffect()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var replaced = game.SpawnMachine(100, 30);
        var destroyed = game.SpawnMachine(100, 30);
        game.Execute(synthesis.Start, replaced);
        game.Execute(synthesis.Start, destroyed);

        game.Clock.AdvanceBy(Seconds(1));
        // Trusted low level removal of a busy machine, then the capability again on the same live entity.
        game.Probe(c => c.Write(synthesis.Synthesizers).Remove(replaced));
        game.Execute(synthesis.Attach, new AttachSynthesizer(replaced, synthesis.Recipes.IdOf("fertilizer")));
        game.Execute(synthesis.Start, replaced);
        game.Probe(c => c.DestroyEntity(destroyed));
        var reused = game.SpawnMachine(100, 30);
        var direct = game.Execute(synthesis.Complete, reused).Reason;
        var old = game.Clock.AdvanceBy(Seconds(2));
        var midway = (game.Machine(replaced).IsBusy, game.Stock(replaced).Product, game.Machine(reused).Last, game.Stock(reused).Product);
        var current = game.Clock.AdvanceBy(Seconds(1));
        var done = game.Machine(replaced);

        await Assert.That(reused.Index).IsEqualTo(destroyed.Index);
        await Assert.That(direct).IsEqualTo(SynthesisRejection.Stale);
        await Assert.That((old.Dispatched, old.Rejected, old.Faulted)).IsEqualTo((4, 2, 0));
        await Assert.That(midway).IsEqualTo((true, 0L, SynthesisOutcome.None, 0L));
        await Assert.That((current.Dispatched, current.Rejected, done.Completed, game.Stock(replaced).Product)).IsEqualTo((2, 0, 1L, 5L));
    }
}
