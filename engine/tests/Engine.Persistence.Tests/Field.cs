using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>A world whose size and activity are chosen apart: many values lie still, some change.</summary>
internal sealed class Field : IPersistentGame
{
    private readonly ComponentStore<long> _values;
    private readonly SequenceStore<long> _lists;
    private readonly List<EntityId> _ids = [];

    public Field()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _values = world.RegisterComponent<long>("values");
        _lists = world.RegisterSequence<long>("lists");
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_values);
        save.Saved(_lists);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Field Add(int count)
    {
        Clock.Setup(context =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = context.CreateEntity();
                context.Write(_values).Add(id, i);
                _ids.Add(id);
            }

            return 0;
        });
        return this;
    }

    public void Change(int entity, long value) => Clock.Setup(context =>
    {
        context.Write(_values).Set(_ids[entity], value);
        return 0;
    });

    public void Destroy(int entity) => Clock.Setup(context => context.DestroyEntity(_ids[entity]));

    public void AppendMany(int entity, int count) => Clock.Setup(context =>
    {
        var lists = context.Write(_lists);
        if (!lists.Has(_ids[entity]))
        {
            lists.Attach(_ids[entity], count);
        }

        for (var i = 0; i < count; i++)
        {
            lists.Append(_ids[entity], i);
        }

        return 0;
    });

    public void Append(int entity, long value, int reserve = 0) => Clock.Setup(context =>
    {
        var lists = context.Write(_lists);
        if (!lists.Has(_ids[entity]))
        {
            lists.Attach(_ids[entity], reserve);
        }
        else if (reserve > 0)
        {
            lists.Reserve(_ids[entity], reserve);
        }

        lists.Append(_ids[entity], value);
        return 0;
    });
}

