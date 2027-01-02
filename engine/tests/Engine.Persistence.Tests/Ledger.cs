using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Stored ids, plain values and requests: enough to leave a pass open and then to spoil it.</summary>
internal sealed class Ledger : IPersistentGame
{
    public const int Count = 4_000;

    private readonly ComponentStore<EntityId> _friends;
    private readonly ComponentStore<long> _values;
    private readonly RequestQueue<int> _work;

    public Ledger()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _friends = world.RegisterComponent<EntityId>("friends");
        _values = world.RegisterComponent<long>("values");
        _work = Clock.RegisterRequests<int>("work");
        Clock.Handle(_work, Operation.Define<int, CommitResult>(
            "work.do",
            AccessSet.Of(),
            static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit)));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_friends);
        save.Saved(_values);
        save.Saved(_work);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Ledger Populate()
    {
        Clock.Setup(context =>
        {
            for (var i = 0; i < Count; i++)
            {
                var id = context.CreateEntity();
                context.Write(_friends).Add(id, id);
                context.Write(_values).Add(id, i);
            }

            return 0;
        });
        return this;
    }

    /// <summary>A request that is due now: the instant is not settled until the clock has advanced.</summary>
    public void Unsettle() => Clock.Schedule(_work, Clock.Now, 0);

    public void Befriend(int entity, EntityId? friend) => Clock.Setup(context =>
    {
        var id = At(context, entity);
        context.Write(_friends).Set(id, friend ?? id);
        return 0;
    });

    public void Change(int from, long value) => Clock.Setup(context =>
    {
        var values = context.Write(_values);
        for (var i = from; i < Count; i += 500)
        {
            values.Set(At(context, i), value + i);
        }

        return 0;
    });

    public void ChangeOne(int entity, long value) => Clock.Setup(context =>
    {
        context.Write(_values).Set(At(context, entity), value);
        return 0;
    });

    public long Value(int entity) => Clock.Setup(context => context.Read(_values).Get(At(context, entity)));

    private EntityId At(SimContext context, int position)
    {
        var at = 0;
        foreach (var id in context.Read(_values))
        {
            if (at++ == position)
            {
                return id;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(position));
    }
}

