using BenchmarkDotNet.Attributes;
using Engine.Gameplay.Examples;
using Engine.Gameplay.Needs;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The two need cases, over 10 000 characters through real admission. Evaluation: one admitted current
/// reading. Composed mutation: one committed meal, food consumption and hunger rebase together.
/// </summary>
[MemoryDiagnoser]
public class NeedOperationBenchmarks
{
    private const int Population = 10_000;
    private const int Operations = 1_000;

    private NeedWorkload _workload = null!;
    private EntityId[] _characters = null!;
    private int _next;

    [GlobalSetup]
    public void Setup()
    {
        _workload = new NeedWorkload(Population);
        var world = _workload.World;
        _characters = world.Clock.Setup(context =>
        {
            var found = new EntityId[Population];
            var i = 0;
            foreach (var id in context.Read(world.Hunger.Store))
            {
                found[i++] = id;
            }

            return found;
        });
        _workload.Advance(SimulationDuration.FromSeconds(60));
    }

    [Benchmark(OperationsPerInvoke = Operations)]
    public double Evaluate()
    {
        var clock = _workload.World.Clock;
        var read = _workload.World.Social.Read;
        var sum = 0d;
        for (var i = 0; i < Operations; i++)
        {
            sum += clock.Execute(read, new NeedQuery(Next())).Deprivation;
        }

        Workload.Verify(sum > 0, "every reading was available");
        return sum;
    }

    [Benchmark(OperationsPerInvoke = Operations)]
    public int ComposedMeal()
    {
        var clock = _workload.World.Clock;
        var eat = _workload.World.Eat;
        var committed = 0;
        for (var i = 0; i < Operations; i++)
        {
            var id = Next();
            committed += clock.Execute(eat, new Meal(id, id, 1)).IsCommitted ? 1 : 0;
        }

        // Time does not move inside an iteration; a meal that changes nothing would not be a mutation.
        _workload.Advance(SimulationDuration.FromSeconds(1));
        Workload.Verify(committed == Operations, "every meal committed");
        return committed;
    }

    private EntityId Next()
    {
        var id = _characters[_next];
        _next = (_next + 1) % Population;
        return id;
    }
}
