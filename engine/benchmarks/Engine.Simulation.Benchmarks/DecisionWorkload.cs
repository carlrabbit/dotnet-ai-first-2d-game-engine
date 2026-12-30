using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Simulation.Benchmarks;

/// <summary>Populations of the decision composition, stocked so that nothing runs out during a measurement.</summary>
internal static class DecisionWorkload
{
    public static (DecisionWorld World, EntityId[] Actors) Clones(int count, DecisionOptions? options = null)
    {
        var world = new DecisionWorld((options ?? new DecisionOptions()) with { Triggers = false });
        var settlement = world.SpawnSettlement();
        var kitchen = world.SpawnPlace(3000, 3000, kitchen: true, energy: 1_000_000);
        Stock(world, settlement, world.SpawnPlace(3600, 3000), "grain", 100_000);
        Stock(world, settlement, world.SpawnPlace(3000, 3600), "water", 100_000);
        Stock(world, settlement, world.SpawnPlace(2400, 3000), "flour", 100_000);
        var actors = new EntityId[count];
        for (var i = 0; i < count; i++)
        {
            actors[i] = world.SpawnClone(2500 + (i % 25 * 40), 2500 + (i / 25 * 40), settlement, kitchen, hunger: 40);
        }

        return (world, actors);
    }

    /// <summary>Survivors know only what they see: a food place near every group of them.</summary>
    public static (DecisionWorld World, EntityId[] Actors) Survivors(int count)
    {
        var world = new DecisionWorld(new DecisionOptions { Triggers = false });
        for (var i = 0; i < 9; i++)
        {
            var place = world.SpawnPlace(1000 + (i % 3 * 1500), 1000 + (i / 3 * 1500));
            world.Put(place, "meal", 100_000);
        }

        var actors = new EntityId[count];
        for (var i = 0; i < count; i++)
        {
            actors[i] = world.SpawnSurvivor(800 + (i % 10 * 340), 800 + (i / 10 * 340), hunger: 40);
        }

        world.Run(0.6);
        return (world, actors);
    }

    /// <summary>A horde among a hundred survivors, which it perceives and walks to.</summary>
    public static DecisionWorld Horde(int zombies)
    {
        var (world, _) = Survivors(100);
        for (var i = 0; i < zombies; i++)
        {
            world.SpawnZombie(600 + (i % 40 * 100), 600 + (i / 40 * 100));
        }

        world.Run(1);
        return world;
    }

    private static void Stock(DecisionWorld world, EntityId settlement, EntityId place, string good, long amount)
    {
        world.Put(place, good, amount);
        world.Report(settlement, place, good, amount);
    }
}
