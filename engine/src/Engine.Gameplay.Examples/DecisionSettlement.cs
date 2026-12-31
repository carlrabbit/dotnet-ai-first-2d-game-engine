using Engine.Planning;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>
/// One feasible layout and one amount of stock for controlled comparisons: a kitchen, a grain store, a well and a
/// larder of ready meals, clones that coordinate if the options say so, survivors that never do, and zombies.
/// Only the options differ between matched cases.
/// </summary>
public sealed class DecisionSettlement
{
    private static readonly string[] Goods =
        [DecisionContent.Grain, DecisionContent.Flour, DecisionContent.Water, DecisionContent.Meal];

    private readonly long[] _stocked = new long[4];
    private readonly EntityId _settlement;

    public DecisionSettlement(
        DecisionOptions options, int clones = 8, int survivors = 3, int zombies = 2,
        long grain = 24, long water = 12, long meals = 6)
    {
        World = new DecisionWorld(options);
        var settlement = World.SpawnSettlement();
        Kitchen = World.SpawnPlace(3000, 3000, kitchen: true);
        var places = new[] { World.SpawnPlace(3800, 3000), World.SpawnPlace(3000, 3800), World.SpawnPlace(2200, 3000) };
        Places = [Kitchen, .. places];
        _settlement = settlement;
        Stock(settlement, places[0], 0, grain);
        Stock(settlement, places[1], 2, water);
        Stock(settlement, places[2], 3, meals);
        for (var i = 0; i < clones; i++)
        {
            World.SpawnClone(2400 + (i % 8 * 120), 2400 - (i / 8 * 120), settlement, Kitchen, hunger: 30);
        }

        // Survivors stand where they see the larder.
        for (var i = 0; i < survivors; i++)
        {
            World.SpawnSurvivor(1900, 2800 + (i * 150), hunger: 30);
        }

        for (var i = 0; i < zombies; i++)
        {
            World.SpawnZombie(3400 + (i * 120), 2500);
        }
    }

    public DecisionWorld World { get; }

    public EntityId Kitchen { get; }

    public IReadOnlyList<EntityId> Places { get; }

    /// <summary>Per good, what is there less what stocking, cooking and eating say should be; all zero.</summary>
    public long[] Unaccounted() => [.. Goods.Select((good, i) =>
    {
        var (consumed, produced) = World.Tallied(good);
        var eaten = good == DecisionContent.Meal ? World.Counters.Meals : 0;
        var there = Places.Concat(World.Actors).Sum(holder => World.Amount(holder, good));
        return there - (_stocked[i] - consumed + produced - eaten);
    })];

    /// <summary>Everything claimed of anything here.</summary>
    public long Claimed() =>
        World.StovesClaimed(Kitchen) + Places.Sum(place => Goods.Sum(good => World.Claimed(place, good)));

    /// <summary>Claims that nothing real covers.</summary>
    public long Shortfall() => Places.Sum(place => Goods.Sum(good => World.Shortfall(place, good)));

    public int Planning() => World.Actors.Count(actor => World.Plan(actor).Status == PlanStatus.Active);

    /// <summary>Puts more into the store, the well and the larder and tells the settlement what is there now.</summary>
    public void Restock(long grain, long water, long meals)
    {
        foreach (var (place, good, amount) in ((int, int, long)[])[(1, 0, grain), (2, 2, water), (3, 3, meals)])
        {
            World.Put(Places[place], Goods[good], amount);
            _stocked[good] += amount;
            World.Report(_settlement, Places[place], Goods[good], World.Amount(Places[place], Goods[good]));
        }
    }

    private void Stock(EntityId settlement, EntityId place, int good, long amount)
    {
        if (amount > 0)
        {
            World.Put(place, Goods[good], amount);
        }

        World.Report(settlement, place, Goods[good], amount);
        _stocked[good] += amount;
    }
}
