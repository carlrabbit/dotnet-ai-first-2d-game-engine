namespace Engine.Simulation.Benchmarks;

// Minimal gameplay-shaped state for measurement; not a game subsystem.
internal readonly record struct Metabolism(float Energy, float Hunger, int Ticks);

internal readonly record struct Wound(int Severity);

internal readonly record struct Purse(int Apples, int Credits);

internal readonly record struct Ledger(long Trades);

internal enum Observation
{
    None,
    OneSubject,
    EveryEnergyChange,
}

internal static class Workload
{
    public const int WoundedEvery = 16;

    public static (ComponentStore<Metabolism> Store, EntityId[] Ids) Populate(SimulationWorld world, int entities)
    {
        var store = world.RegisterComponent<Metabolism>("metabolism");
        var ids = world.Setup(context =>
        {
            var created = new EntityId[entities];
            for (var i = 0; i < entities; i++)
            {
                created[i] = context.CreateEntity();
                context.Write(store).Add(created[i], new Metabolism(100, 0, 0));
            }

            return created;
        });
        return (store, ids);
    }

    /// <summary>One tick over the claimed range. <c>effort</c> adds arithmetic per entity.</summary>
    public static Operation<int, int> Metabolize(ComponentStore<Metabolism> store, KeyRange range) =>
        Operation.Define<int, int>("metabolize", AccessSet.Of(Access.Write(store, range)), (context, effort) =>
            context.Write(store).Update(effort, static (EntityId _, ref Metabolism value, int work) =>
            {
                var hunger = value.Hunger;
                for (var i = 0; i < work; i++)
                {
                    hunger = MathF.Sqrt((hunger * hunger) + 0.5f);
                }

                value = new Metabolism(value.Energy - 0.001f, hunger + 0.01f, value.Ticks + 1);
            }));

    public static MutationSubscription? Observe(SimulationWorld world, ComponentStore<Metabolism> store, EntityId[] ids, Observation observation) =>
        observation switch
        {
            Observation.None => null,
            Observation.OneSubject => world.Subscribe(new MutationFilter { Fields = [store.Field("Energy")], Subjects = [ids[ids.Length / 2]] }),
            _ => world.Subscribe(new MutationFilter { Fields = [store.Field("Energy")] }),
        };

    public static int TicksOf(SimulationWorld world, ComponentStore<Metabolism> store, EntityId id) =>
        world.Setup(context => context.Read(store).Get(id).Ticks);

    public static void Verify(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"The measured work did not happen as expected: {what}.");
        }
    }
}

/// <summary>Cross-entity, cross-store exchanges between neighbouring actors.</summary>
internal sealed class Market
{
    private readonly AtomicBody<int> _trade; // Cached: a method group would allocate a delegate per trade.

    public Market(SimulationWorld world, int actors)
    {
        _trade = Trade;
        Purses = world.RegisterComponent<Purse>("purse");
        Ledgers = world.RegisterComponent<Ledger>("ledger");
        Purses.Require("no overdraft", static (in Purse p) => p.Apples >= 0 && p.Credits >= 0);
        Actors = world.Setup(context =>
        {
            var created = new EntityId[actors];
            for (var i = 0; i < actors; i++)
            {
                created[i] = context.CreateEntity();
                context.Write(Purses).Add(created[i], new Purse(1_000_000, 1_000_000));
                context.Write(Ledgers).Add(created[i], default);
            }

            return created;
        });
        var access = AccessSet.Of(Access.Write(Purses), Access.Write(Ledgers));
        ManyScopes = Operation.Define<int, int>("trades", access, (context, count) =>
        {
            var committed = 0;
            for (var i = 0; i < count; i++)
            {
                committed += context.Atomic(i, _trade).IsCommitted ? 1 : 0;
            }

            return committed;
        });
        One = Operation.Define<int, int>("trade", access, (context, i) => context.Atomic(i, _trade).IsCommitted ? 1 : 0);
    }

    public ComponentStore<Purse> Purses { get; }

    public ComponentStore<Ledger> Ledgers { get; }

    public EntityId[] Actors { get; }

    /// <summary>One operation, one atomic scope per trade.</summary>
    public Operation<int, int> ManyScopes { get; }

    /// <summary>One admitted operation per trade.</summary>
    public Operation<int, int> One { get; }

    private Decision Trade(SimContext context, int i)
    {
        var from = Actors[i % Actors.Length];
        var to = Actors[(i + 1) % Actors.Length];
        var purses = context.Write(Purses);
        var seller = purses.Get(from);
        var buyer = purses.Get(to);

        // Goods flow from the richer side, so balances stay bounded however long the run is.
        var sign = seller.Apples >= buyer.Apples ? 1 : -1;
        purses.Set(from, new Purse(seller.Apples - (3 * sign), seller.Credits + (2 * sign)));
        purses.Set(to, new Purse(buyer.Apples + (3 * sign), buyer.Credits - (2 * sign)));
        var ledgers = context.Write(Ledgers);
        ledgers.Set(from, new Ledger(ledgers.Get(from).Trades + 1));
        return Decision.Commit;
    }
}
