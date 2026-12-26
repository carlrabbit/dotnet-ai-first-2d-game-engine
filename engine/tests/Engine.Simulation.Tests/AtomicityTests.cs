namespace Engine.Simulation.Tests;

public sealed class AtomicityTests
{
    [Test]
    public async Task ExchangeChangesExactlyTheCalculatedQuantities()
    {
        var t = new TradeWorld();
        using var evidence = t.World.Subscribe(new MutationFilter());

        var result = t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits, ExecutionStamp.AtTick(12, 99));

        await Assert.That(result.Status).IsEqualTo(CommitStatus.Committed);
        await Assert.That(t.Read()).IsEqualTo((new Inventory(7, 2), new Inventory(3, 6), 1));
        var records = evidence.Drain();
        var changes = records.Select(r => (r.Store!.Name, r.Subject, r.Field!.Name, r.Before<int>(), r.After<int>())).ToArray();
        await Assert.That(changes).IsEquivalentTo(
        [
            ("inventory", t.Seller, "Apples", 10, 7),
            ("inventory", t.Seller, "Credits", 0, 2),
            ("inventory", t.Buyer, "Apples", 0, 3),
            ("inventory", t.Buyer, "Credits", 8, 6),
            ("stats", t.Seller, "Count", 0, 1),
        ]);
        await Assert.That(records.All(r => r.Kind == MutationKind.Changed && r.CommitId == result.CommitId && r.Origin == "exchange" &&
            r.At.Ticks == 12 && r.Correlation == 99 && r.StreamRevision == 2)).IsTrue(); // Setup was revision 1.
    }

    [Test]
    public async Task InsufficientStockChangesNothing()
    {
        var t = new TradeWorld(sellerApples: 2);
        using var evidence = t.World.Subscribe(new MutationFilter { Outcomes = true });

        var result = t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);

        await Assert.That((result.Status, result.CommitId, result.Reason)).IsEqualTo((CommitStatus.Rejected, 0L, "insufficient stock"));
        await Assert.That(t.Read()).IsEqualTo((new Inventory(2, 0), new Inventory(0, 8), 0));
        var record = evidence.Drain().Single();
        await Assert.That((record.Kind, record.Reason, record.CommitId)).IsEqualTo((MutationKind.Rejected, "insufficient stock", 0L));
    }

    [Test]
    public async Task RejectionWhilePreparingTheSecondStoreLeavesAllFiveValues()
    {
        var t = new TradeWorld();

        // Inventory changes are prepared first and pass; the statistics store then refuses.
        var inventoryPrepared = 0;
        t.Inventories.Require("counted", (in Inventory _) =>
        {
            inventoryPrepared++;
            return true;
        });
        t.Stats.Require("no trading allowed", static (in TradeStats s) => s.Count == 0);
        inventoryPrepared = 0;
        using var evidence = t.World.Subscribe(new MutationFilter());

        var result = t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits);

        await Assert.That(inventoryPrepared).IsEqualTo(2);
        await Assert.That((result.Status, result.Reason)).IsEqualTo((CommitStatus.Rejected, "stats: no trading allowed"));
        await Assert.That(t.Read()).IsEqualTo((new Inventory(10, 0), new Inventory(0, 8), 0));
        await Assert.That(evidence.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ExceptionsDuringStagingOrValidationRollBackAndTheWorldStaysUsable()
    {
        var t = new TradeWorld();
        using var evidence = t.World.Subscribe(new MutationFilter { Outcomes = true });
        t.BetweenWrites = static () => throw new InvalidDataException("boom");

        await Assert.That(() => t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits)).Throws<InvalidDataException>();
        await Assert.That(t.Read()).IsEqualTo((new Inventory(10, 0), new Inventory(0, 8), 0));
        await Assert.That(evidence.Drain().Single().Kind).IsEqualTo(MutationKind.Aborted);

        t.BetweenWrites = null;
        var fail = true;
        t.Stats.Require("validator", (in TradeStats _) => fail && _.Count > 0 ? throw new InvalidDataException("late") : true);
        await Assert.That(() => t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits)).Throws<InvalidDataException>();
        await Assert.That(t.Read()).IsEqualTo((new Inventory(10, 0), new Inventory(0, 8), 0));

        fail = false;
        evidence.Clear();
        await Assert.That(t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits).IsCommitted).IsTrue();
        await Assert.That(t.Read()).IsEqualTo((new Inventory(7, 2), new Inventory(3, 6), 1));
        await Assert.That(evidence.Count).IsEqualTo(5);
    }

    [Test]
    public async Task AConflictingReaderSeesOnlyBeforeOrAfter()
    {
        var t = new TradeWorld();
        using var betweenWrites = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        t.BetweenWrites = () =>
        {
            betweenWrites.Set();
            Wait.For(release);
        };
        var trade = Wait.Start(() => t.World.Execute(t.Exchange, t.ThreeApplesForTwoCredits));
        Wait.For(betweenWrites);

        (Inventory, Inventory, int) seen = default;
        var reader = Wait.Start(() => seen = t.Read());
        Wait.Until(() => t.World.Admission.Waiting == 1);
        await Assert.That(t.World.Admission.Running).IsEqualTo(1);
        await Assert.That(reader.IsCompleted).IsFalse();

        release.Set();
        Wait.For(trade);
        Wait.For(reader);
        await Assert.That(seen).IsEqualTo((new Inventory(7, 2), new Inventory(3, 6), 1));
    }

    [Test]
    public async Task CompetingWithdrawalsNeverOverdraw()
    {
        foreach (var mode in new[] { ExecutionMode.Serial, ExecutionMode.Parallel })
        {
            var t = new TradeWorld(buyerCredits: 100);
            using var batch = new ExecutionBatch();
            var nodes = Enumerable.Range(0, 12)
                .Select(_ => batch.Add(t.Exchange, t.ThreeApplesForTwoCredits))
                .ToArray();

            t.World.Run(batch, default, mode).ThrowIfFailed();

            await Assert.That(nodes.Count(n => n.Result.IsCommitted)).IsEqualTo(3);
            await Assert.That(nodes.Count(n => n.Result.Status == CommitStatus.Rejected)).IsEqualTo(9);
            await Assert.That(t.Read()).IsEqualTo((new Inventory(1, 6), new Inventory(9, 94), 3));
        }
    }

    [Test]
    public async Task IndependentThreadsCompetingForOneStockConserveIt()
    {
        var world = new SimulationWorld();
        var stock = world.RegisterStore("stock", new LedgerLayout(9, 1), 0);
        world.Setup(s => s.Write(stock).Set(new StockAddress(0, 0), 1000));
        var move = Operation.Define<int, bool>(
            "move",
            AccessSet.Of(Access.Write(stock)),
            (context, to) =>
            {
                var cells = context.Write(stock);
                var available = cells.Get(new StockAddress(0, 0));
                if (available < 3)
                {
                    return false;
                }

                // Unprotected read-modify-write: lost updates would show if admission let two run together.
                Thread.SpinWait(20);
                cells.Set(new StockAddress(0, 0), available - 3);
                cells.Set(new StockAddress(to, 0), cells.Get(new StockAddress(to, 0)) + 3);
                return true;
            });
        var successes = 0;
        var callers = Enumerable.Range(1, 8).Select(holder => Wait.Start(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                if (world.Execute(move, holder))
                {
                    Interlocked.Increment(ref successes);
                }
            }
        })).ToArray();
        foreach (var caller in callers)
        {
            Wait.For(caller);
        }

        var cells = world.Setup(s =>
        {
            var values = new int[9];
            for (var holder = 0; holder < values.Length; holder++)
            {
                values[holder] = s.Read(stock).Get(new StockAddress(holder, 0));
            }

            return values;
        });
        await Assert.That(successes).IsEqualTo(333);
        await Assert.That(cells[0]).IsEqualTo(1);
        await Assert.That(cells.Skip(1).Sum()).IsEqualTo(999);
    }

    [Test]
    public async Task NestedScopesAndComposedOperationsPublishOnce()
    {
        var t = new TradeWorld(buyerCredits: 4);
        using var evidence = t.World.Subscribe(new MutationFilter());
        var twice = Operation.Define<Trade, CommitResult>("twice", t.Exchange.Access, (context, trade) =>
            context.Atomic(trade, (tx, inner) =>
            {
                var first = t.Exchange.Invoke(tx, inner);
                var second = t.Exchange.Invoke(tx, inner);
                return first.Status == CommitStatus.Staged && second.Status == CommitStatus.Staged
                    ? Decision.Commit
                    : Decision.Reject("unexpected");
            }));

        var committed = t.World.Execute(twice, t.ThreeApplesForTwoCredits);
        var records = evidence.Drain();
        await Assert.That(records.Select(r => r.CommitId).Distinct()).IsEquivalentTo([committed.CommitId]);
        await Assert.That(records.Length).IsEqualTo(5);
        await Assert.That(records.All(r => r.Origin == "twice")).IsTrue();
        await Assert.That(t.Read()).IsEqualTo((new Inventory(4, 4), new Inventory(6, 0), 2));

        // The second nested exchange is refused (stock), so the first is withdrawn with it, even though
        // the parent ignores the nested result and asks to commit.
        var greedy = Operation.Define<Trade, CommitResult>("greedy", t.Exchange.Access, (context, trade) =>
            context.Atomic(trade, (tx, inner) =>
            {
                t.Exchange.Invoke(tx, inner);
                t.Exchange.Invoke(tx, inner);
                return Decision.Commit;
            }));
        var refused = t.World.Execute(greedy, t.ThreeApplesForTwoCredits);
        await Assert.That((refused.Status, refused.Reason)).IsEqualTo((CommitStatus.Rejected, "insufficient stock"));
        await Assert.That(t.Read()).IsEqualTo((new Inventory(4, 4), new Inventory(6, 0), 2));
        await Assert.That(evidence.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ASwallowedFailureCannotBeCommitted()
    {
        var t = new TradeWorld();
        var sloppy = Operation.Define<Unit, CommitResult>("sloppy", AccessSet.Of(Access.Write(t.Inventories)), (context, _) =>
            context.Atomic(0, (tx, _) =>
            {
                tx.Write(t.Inventories).Set(t.Seller, new Inventory(0, 0));
                try
                {
                    tx.Write(t.Stats);
                }
                catch (SimulationException)
                {
                }

                try
                {
                    tx.Atomic(0, (_, _) => throw new InvalidDataException());
                }
                catch (InvalidDataException)
                {
                }

                return Decision.Commit;
            }));

        var result = t.World.Execute(sloppy, default);

        await Assert.That(result.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That(t.Read()).IsEqualTo((new Inventory(10, 0), new Inventory(0, 8), 0));
    }

    [Test]
    public async Task ImmediateWritesStayFactualWhenTheOperationFailsLater()
    {
        var t = new TradeWorld();
        using var evidence = t.World.Subscribe(new MutationFilter());
        var partial = Operation.Define<Unit, Unit>("partial", AccessSet.Of(Access.Write(t.Inventories)), (context, _) =>
        {
            context.Write(t.Inventories).Set(t.Seller, new Inventory(9, 0));
            throw new InvalidDataException("after a commit");
        });

        await Assert.That(() => t.World.Execute(partial, default)).Throws<InvalidDataException>();
        await Assert.That(t.Read().Seller).IsEqualTo(new Inventory(9, 0));
        await Assert.That(evidence.Drain().Single().After<int>()).IsEqualTo(9);
        await Assert.That(t.World.Admission).IsEqualTo((0, 0));
    }
}
