namespace Engine.Gameplay.Tests;

public sealed class QuantityTests
{
    [Test]
    public async Task QuantitiesAreConservedAndBounded()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var from = game.SpawnMachine(100, 0, capacity: long.MaxValue);
        var to = game.SpawnMachine(1, 0, capacity: long.MaxValue);
        var small = game.SpawnMachine(0, 0, capacity: 10);
        var charge = game.Resources.IdOf("charge");
        string? Move(EntityId source, EntityId target, long amount) =>
            game.Execute(synthesis.TransferEnergy, new QuantityTransfer(source, target, amount)).Reason;

        var refused = new[]
        {
            Move(from, to, -1),
            Move(from, to, 101),
            Move(from, to, long.MaxValue),
            Move(from, small, 11),
            Move(from, game.SpawnCharacter(), 1),
            game.Execute(synthesis.ConsumeEnergy, new QuantityChange(from, game.Resources.IdOf("biomass"), 1)).Reason,
        };
        var overflow = game.Execute(synthesis.ProduceProduct, new QuantityChange(to, game.Resources.IdOf("fertilizer"), long.MaxValue));
        var full = game.Execute(synthesis.ProduceProduct, new QuantityChange(to, game.Resources.IdOf("fertilizer"), 1));
        var itself = game.Execute(synthesis.TransferEnergy, new QuantityTransfer(from, from, 100));
        var nothing = game.Execute(synthesis.TransferEnergy, new QuantityTransfer(from, to, 0));
        var moved = game.Execute(synthesis.TransferEnergy, new QuantityTransfer(from, to, 40));
        var taken = game.Execute(synthesis.ConsumeEnergy, new QuantityChange(from, charge, 60));
        // The store refuses a low level write outside the bounds as well.
        var forced = game.Clock.Execute(
            Operation.Define<Unit, WriteStatus>("force", AccessSet.Of(Access.Write(synthesis.Energy)), (context, _) =>
                context.Write(synthesis.Energy).Set(from, new Reservoir(charge, -1, 10))),
            default);

        await Assert.That(refused.SequenceEqual(
        [
            QuantityRejection.Negative, QuantityRejection.Insufficient, QuantityRejection.Insufficient,
            QuantityRejection.Capacity, QuantityRejection.Missing, QuantityRejection.Incompatible,
        ])).IsTrue();
        await Assert.That((overflow.Status, full.Reason)).IsEqualTo((CommitStatus.Committed, QuantityRejection.Capacity));
        await Assert.That((itself.Status, nothing.Status, moved.Status, taken.Status))
            .IsEqualTo((CommitStatus.NoChange, CommitStatus.NoChange, CommitStatus.Committed, CommitStatus.Committed));
        await Assert.That(forced).IsEqualTo(WriteStatus.Rejected);
        await Assert.That((game.Stock(from).Energy, game.Stock(to).Energy, game.Stock(small).Energy)).IsEqualTo((0L, 41L, 0L));
    }

    [Test]
    public async Task ALateRefusalUndoesTheStagedTransfer()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var depot = game.SpawnMachine(100, 5);
        var machine = game.SpawnMachine(0, 0);
        using var evidence = game.Clock.World.Subscribe(new MutationFilter { Outcomes = true });
        CommitResult staged = default;
        var stubborn = Operation.Define<Unit, CommitResult>("stubborn", synthesis.Restocking.Access, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                staged = synthesis.TransferEnergy.Invoke(scope, new QuantityTransfer(depot, machine, 10));
                synthesis.TransferMaterial.Invoke(scope, new QuantityTransfer(depot, machine, 6));
                return Decision.Commit;
            }));

        var late = game.Execute(synthesis.Restocking, new Restock(depot, machine, 10, 6));
        var ignored = game.Clock.Execute(stubborn, default);
        var refusals = evidence.Drain();
        var untouched = (game.Stock(depot), game.Stock(machine));
        evidence.Drain(); // The probes above are outcomes of their own.
        var good = game.Execute(synthesis.Restocking, new Restock(depot, machine, 10, 5));
        var records = evidence.Drain();

        await Assert.That((late.Status, late.Reason)).IsEqualTo((CommitStatus.Rejected, QuantityRejection.Insufficient));
        await Assert.That((staged.Status, staged.CommitId, ignored.Status, ignored.Reason))
            .IsEqualTo((CommitStatus.Staged, 0L, CommitStatus.Rejected, QuantityRejection.Insufficient));
        await Assert.That(refusals.Select(r => r.Kind).SequenceEqual([MutationKind.Rejected, MutationKind.Rejected])).IsTrue();
        await Assert.That(untouched).IsEqualTo(((100L, 5L, 0L), (0L, 0L, 0L)));
        await Assert.That(good.IsCommitted).IsTrue();
        await Assert.That(records.Select(r => (r.CommitId, r.Origin)).Distinct().Single()).IsEqualTo((good.CommitId, "synthesis.restock"));
        await Assert.That(records.Select(r => (r.Store!.Name, r.Subject.Index, r.Field!.Name)).Order().SequenceEqual(new[]
        {
            ("energy", depot.Index, "Amount"), ("energy", machine.Index, "Amount"),
            ("material", depot.Index, "Amount"), ("material", machine.Index, "Amount"),
        }.Order())).IsTrue();
    }

    [Test]
    public async Task AComposedCallNeedsTheAccessOfItsParts()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var depot = game.SpawnMachine(100, 5);
        var machine = game.SpawnMachine(0, 0);
        string? code = null;
        var underclaimed = Operation.Define<Unit, CommitResult>("underclaimed", synthesis.TransferEnergy.Access, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                try
                {
                    synthesis.Restocking.Invoke(scope, new Restock(depot, machine, 10, 5));
                }
                catch (SimulationException exception)
                {
                    code = exception.Code;
                }

                return Decision.Commit;
            }));

        var result = game.Clock.Execute(underclaimed, default);

        await Assert.That((code, result.Status)).IsEqualTo(("access.undeclared", CommitStatus.Rejected));
        await Assert.That(game.Stock(machine)).IsEqualTo((0L, 0L, 0L));
    }

    [Test]
    public async Task CompetingTransfersNeverOverdraw()
    {
        var game = new ReferenceGame();
        var synthesis = game.Synthesis;
        var depot = game.SpawnMachine(100, 100);
        var machines = Enumerable.Range(0, 8).Select(_ => game.SpawnMachine(0, 0)).ToArray();
        using var batch = new ExecutionBatch();
        var energy = machines.Select(m => batch.Add(synthesis.TransferEnergy, new QuantityTransfer(depot, m, 30))).ToArray();
        var material = machines.Select(m => batch.Add(synthesis.TransferMaterial, new QuantityTransfer(depot, m, 10))).ToArray();

        game.Clock.Run(batch).ThrowIfFailed();

        await Assert.That(synthesis.TransferEnergy.Access.ConflictsWith(synthesis.TransferMaterial.Access)).IsFalse();
        await Assert.That(energy.Count(n => n.Result.IsCommitted)).IsEqualTo(3);
        await Assert.That(material.Count(n => n.Result.IsCommitted)).IsEqualTo(8);
        await Assert.That((game.Stock(depot).Energy, machines.Sum(m => game.Stock(m).Energy))).IsEqualTo((10L, 90L));
        await Assert.That((game.Stock(depot).Material, machines.Sum(m => game.Stock(m).Material))).IsEqualTo((20L, 80L));
    }
}
