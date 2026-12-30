using BenchmarkDotNet.Attributes;
using Engine.Gameplay;
using Engine.Gameplay.Examples;
using Engine.Gameplay.Projections;
using Engine.Search;

namespace Engine.Simulation.Benchmarks;

/// <summary>One case per shape of deciding; see the decision command for populations and counts.</summary>
[MemoryDiagnoser]
public class DecisionBenchmarks
{
    private readonly StockBaseline<GoodsDefinition> _stock = new(32);
    private readonly BranchSlices<StockDelta> _deltas = new(2, 32);
    private readonly int[] _candidates = [.. Enumerable.Range(0, 32)];
    private DecisionWorld _world = null!;
    private DecisionWorld _beam = null!;
    private EntityId _actor;
    private EntityId _beamActor;
    private EntityId _idle;
    private Operation<int, CommitResult> _replace = null!;
    private Operation<int, CommitResult> _ask = null!;
    private Operation<int, bool> _hand = null!;
    private int _round;

    private readonly struct Smallest : IRank<int>
    {
        public int Compare(in int left, in int right) => (left * 37 % 101).CompareTo(right * 37 % 101);
    }

    [GlobalSetup]
    public void Setup()
    {
        (_world, var actors) = DecisionWorkload.Clones(1);
        _actor = actors[0];
        (_beam, var others) = DecisionWorkload.Clones(1, new DecisionOptions(SearchStrategy.Beam));
        _beamActor = others[0];
        _idle = _world.SpawnSurvivor(100, 100, hunger: 40);

        var holder = _actor;
        _stock.TryKnow(holder, _world.Good("grain"), 1_000);
        _deltas.Initialize(0);

        var sequences = _world.Clock.World.RegisterSequence<long>("bench.sequence");
        var owner = _world.Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(sequences).Attach(id, 8);
            return id;
        });
        var values = new long[8];
        _replace = Composed.Atomic<int>("bench.replace", AccessSet.Of(Access.Structure(sequences)), (context, count) =>
        {
            context.Write(sequences).Replace(owner, values.AsSpan(0, count));
            return Decision.Commit;
        });

        var channel = _world.Reconsider;
        _ask = Composed.Atomic<int>(
            "bench.ask", AccessSet.Union(channel.RequestAccess, channel.TakeAccess), (context, _) =>
            {
                channel.Request(context, owner, 1, context.Now + SimulationDuration.FromSeconds(1));
                channel.Cancel(context, owner);
                return Decision.Commit;
            });

        var pipeline = new HandoffPipeline<long, long>(_world.Clock.World, 64, 8);
        var taken = new long[8];
        _hand = Operation.Define<int, bool>("bench.hand", AccessSet.None, (context, _) =>
        {
            if (!pipeline.TryBegin(context, out var batch) || !pipeline.TryAssign(batch, out var ticket))
            {
                return false;
            }

            pipeline.TryPublish(context, ticket, 1, values);
            pipeline.TryTake(context, ticket, out var proposal, taken, out var count);
            return true;
        });
    }

    [Benchmark]
    public int DefinitionLookupProjectionAndSelection()
    {
        var recipes = _world.ByOutput[_world.Good("meal")].Length;
        _deltas.Initialize(0);
        _stock.TryChange(_deltas, 0, _actor, _world.Good("grain"), -2);
        Selection.TryBest<int, Always<int>, Smallest>(_candidates, default, default, out var best);
        return recipes + best;
    }

    [Benchmark]
    public int GatherAndBestFirst() => _world.Consider(_actor).Actions.Length;

    [Benchmark]
    public int GatherAndBeam() => _beam.Consider(_beamActor).Actions.Length;

    [Benchmark]
    public bool GatherWithNothingToDo() => _world.Consider(_idle).Result.Found;

    [Benchmark]
    public CommitResult SequenceReplaceWithinCapacity() => _world.Clock.Execute(_replace, 1 + (_round++ & 7));

    [Benchmark]
    public CommitResult CoalescedAskAndCancel() => _world.Clock.Execute(_ask, 0);

    [Benchmark]
    public bool HandoffPublishAndTake() => _world.Clock.Execute(_hand, 0);
}
