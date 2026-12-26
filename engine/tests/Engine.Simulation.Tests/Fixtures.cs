namespace Engine.Simulation.Tests;

// Gameplay-shaped test fixtures. They are not engine subsystems.
internal readonly record struct Inventory(int Apples, int Credits);

internal readonly record struct TradeStats(int Count);

internal readonly record struct Position(float X, float Y);

internal readonly record struct Body(Position At, double Energy, byte Mood);

internal readonly record struct Trade(EntityId Seller, EntityId Buyer, int Apples, int Credits);

internal sealed class TradeWorld
{
    public TradeWorld(int sellerApples = 10, int sellerCredits = 0, int buyerApples = 0, int buyerCredits = 8)
    {
        Inventories = World.RegisterComponent<Inventory>("inventory");
        Stats = World.RegisterComponent<TradeStats>("stats");
        (Seller, Buyer) = World.Setup(setup =>
        {
            var seller = setup.CreateEntity();
            var buyer = setup.CreateEntity();
            var inventories = setup.Write(Inventories);
            inventories.Add(seller, new Inventory(sellerApples, sellerCredits));
            inventories.Add(buyer, new Inventory(buyerApples, buyerCredits));
            setup.Write(Stats).Add(seller, new TradeStats(0));
            return (seller, buyer);
        });
        Exchange = Operation.Define<Trade, CommitResult>(
            "exchange",
            AccessSet.Of(Access.Write(Inventories), Access.Write(Stats)),
            (context, trade) => context.Atomic(trade, ExchangeBody));
    }

    public SimulationWorld World { get; } = new();

    public ComponentStore<Inventory> Inventories { get; }

    public ComponentStore<TradeStats> Stats { get; }

    public EntityId Seller { get; }

    public EntityId Buyer { get; }

    public Operation<Trade, CommitResult> Exchange { get; }

    /// <summary>Runs between the two inventory writes of a trade.</summary>
    public Action? BetweenWrites { get; set; }

    public Trade ThreeApplesForTwoCredits => new(Seller, Buyer, 3, 2);

    public (Inventory Seller, Inventory Buyer, int Count) Read() => World.Execute(
        Operation.Define<Unit, (Inventory, Inventory, int)>(
            "read",
            AccessSet.Of(Access.Read(Inventories), Access.Read(Stats)),
            (context, _) =>
            {
                var inventories = context.Read(Inventories);
                return (inventories.Get(Seller), inventories.Get(Buyer), context.Read(Stats).Get(Seller).Count);
            }),
        default);

    private Decision ExchangeBody(SimContext context, Trade trade)
    {
        var inventories = context.Write(Inventories);
        var seller = inventories.Get(trade.Seller);
        if (seller.Apples < trade.Apples)
        {
            return Decision.Reject("insufficient stock");
        }

        inventories.Set(trade.Seller, new Inventory(seller.Apples - trade.Apples, seller.Credits + trade.Credits));
        BetweenWrites?.Invoke();

        // Reads inside the scope see the scope's own writes.
        var buyer = inventories.Get(trade.Buyer);
        inventories.Set(trade.Buyer, new Inventory(buyer.Apples + trade.Apples, buyer.Credits - trade.Credits));
        var stats = context.Write(Stats);
        stats.Set(trade.Seller, new TradeStats(stats.Get(trade.Seller).Count + 1));
        return Decision.Commit;
    }
}

internal static class Wait
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    public static void For(ManualResetEventSlim signal)
    {
        if (!signal.Wait(Limit))
        {
            throw new TimeoutException("Expected signal did not arrive.");
        }
    }

    public static void For(Barrier barrier)
    {
        if (!barrier.SignalAndWait(Limit))
        {
            throw new TimeoutException("Participants did not overlap.");
        }
    }

    public static void Until(Func<bool> condition)
    {
        if (!SpinWait.SpinUntil(condition, Limit))
        {
            throw new TimeoutException("Expected state did not arrive.");
        }
    }

    public static void For(Task task)
    {
        if (!task.Wait(Limit))
        {
            throw new TimeoutException("Task did not finish.");
        }
    }

    /// <summary>A dedicated thread, so that blocked callers never depend on thread pool growth.</summary>
    public static Task Start(Action action) => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    public static string CodeOf(Action action)
    {
        try
        {
            action();
        }
        catch (SimulationException exception)
        {
            return exception.Code;
        }

        return "none";
    }
}
