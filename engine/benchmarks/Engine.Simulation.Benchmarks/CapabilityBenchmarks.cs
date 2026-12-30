using BenchmarkDotNet.Attributes;
using Engine.Gameplay.Examples;

namespace Engine.Simulation.Benchmarks;

/// <summary>Typed definition lookup by the ids 10 000 synthesizers hold. Op = one lookup.</summary>
[MemoryDiagnoser]
public class CapabilityLookupBenchmarks
{
    private const int Population = 10_000;

    private ReferenceGame _game = null!;
    private Engine.Gameplay.DefinitionId<RecipeDefinition>[] _ids = null!;

    [GlobalSetup]
    public void Setup()
    {
        var workload = new CapabilityWorkload(Population);
        _game = workload.Game;
        _ids = _game.Clock.Setup(context =>
        {
            var synthesizers = context.Read(_game.Synthesis.Synthesizers);
            var ids = new Engine.Gameplay.DefinitionId<RecipeDefinition>[Population];
            for (var i = 0; i < Population; i++)
            {
                ids[i] = synthesizers.Get(workload.Machines[i]).Recipe;
            }

            return ids;
        });
    }

    [Benchmark(OperationsPerInvoke = Population)]
    public long Lookup()
    {
        var recipes = _game.Synthesis.Recipes;
        var sum = 0L;
        foreach (var id in _ids)
        {
            sum += recipes[id].ProductAmount;
        }

        Workload.Verify(sum == Population * 5L, "every id resolved");
        return sum;
    }
}

/// <summary>
/// A composed, unobserved semantic command (two nested transfers) through real admission and one commit, over
/// 10 000 synthesizers. Pairs move there and back, so amounts stay put. Op = one committed restock.
/// </summary>
[MemoryDiagnoser]
public class CapabilityRestockBenchmarks
{
    private const int Population = 10_000;
    private const int Pairs = 500;

    private CapabilityWorkload _workload = null!;
    private int _next;

    [GlobalSetup]
    public void Setup() => _workload = new CapabilityWorkload(Population);

    [Benchmark(OperationsPerInvoke = Pairs * 2)]
    public int Restock()
    {
        var clock = _workload.Game.Clock;
        var restock = _workload.Game.Synthesis.Restocking;
        var machines = _workload.Machines;
        var committed = 0;
        for (var i = 0; i < Pairs; i++)
        {
            var from = machines[_next];
            var to = machines[_next + 1];
            _next = (_next + 2) % Population;
            committed += clock.Execute(restock, new Restock(from, to, 10, 1)).IsCommitted ? 1 : 0;
            committed += clock.Execute(restock, new Restock(to, from, 10, 1)).IsCommitted ? 1 : 0;
        }

        Workload.Verify(committed == Pairs * 2, "every restock committed");
        return committed;
    }
}
