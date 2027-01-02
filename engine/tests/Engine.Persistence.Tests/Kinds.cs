using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>One store of every kind and the changes that reach records by different paths.</summary>
internal sealed class Kinds : IPersistentGame
{
    public const int Steps = 13;

    private readonly ComponentStore<long> _values;
    private readonly DenseStore<CellAddress, int> _cells;
    private readonly SequenceStore<long> _lists;
    private readonly RelationshipStore<EntityId, EntityId, long> _pairs;
    private readonly RequestQueue<long> _work;
    private readonly Operation<long, CommitResult> _write;
    private readonly Operation<long, CommitResult> _rejected;
    private readonly List<EntityId> _ids = [];
    private readonly List<RequestHandle> _requests = [];

    public Kinds()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _values = world.RegisterComponent<long>("values");
        _cells = world.RegisterStore<CellAddress, int>("cells", new GridLayout(100, 50));
        _lists = world.RegisterSequence<long>("lists");
        _pairs = world.RegisterRelationship<EntityId, EntityId, long>("pairs", EndpointPolicy.Historical, EndpointPolicy.Historical);
        _work = Clock.RegisterRequests<long>("work");
        Clock.Handle(_work, Operation.Define<long, CommitResult>(
            "work.do",
            AccessSet.Of(),
            static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit)));
        _write = Writing("write", Decision.Commit);
        _rejected = Writing("rejected", Decision.Reject("rejected"));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_values);
        save.Saved(_cells);
        save.Saved(_lists);
        save.Saved(_pairs);
        save.Saved(_work);
    }

    public void AfterLoad(SimContext context)
    {
    }

    private Operation<long, CommitResult> Writing(string name, Decision decision) => Operation.Define<long, CommitResult>(
        name,
        AccessSet.Of(Access.Structure(_values), Access.Structure(_lists), Access.Structure(_pairs), Access.Write(_cells)),
        (context, round) => context.Atomic((this, round, decision), static (scope, s) =>
        {
            var (game, round, decision) = s;
            var values = scope.Write(game._values);
            var lists = scope.Write(game._lists);
            var cells = scope.Write(game._cells);
            var pairs = scope.Write(game._pairs);
            var id = game._ids[0];
            values.Set(id, round);
            cells.Set(new(11, 0), (int)round);
            lists.Append(id, round);
            if (pairs.Contains(id, game._ids[1]))
            {
                pairs.Remove(id, game._ids[1]);
            }
            else
            {
                pairs.Add(id, game._ids[1], round);
            }

            return decision;
        }));

    private void Parallel()
    {
        using var batch = new ExecutionBatch();
        foreach (var range in KeyRange.Partition(3_000, 4))
        {
            batch.Add(
                Operation.Define<Unit, int>("age", AccessSet.Of(Access.Write(_values, range)), (context, _) =>
                    context.Write(_values).Update(1_000L, static (EntityId _, ref long value, long by) => value += by)),
                default);
        }

        Clock.Run(batch).ThrowIfFailed();
    }

    private void Setup(Action<SimContext> body) => Clock.Setup(context =>
    {
        body(context);
        return 0;
    });

    public void Step(int step)
    {
        switch (step)
        {
            // Stores that were empty grow.
            case 0:
                Setup(context =>
                {
                    for (var i = 0; i < 3_000; i++)
                    {
                        var id = context.CreateEntity();
                        _ids.Add(id);
                        context.Write(_values).Add(id, i);
                        context.Write(_lists).Attach(id, 2);
                    }

                    for (var i = 2; i < 500; i++)
                    {
                        context.Write(_pairs).Add(_ids[i], _ids[i - 1], i);
                    }
                });
                break;
            case 1:
                Setup(context =>
                {
                    var cells = context.Write(_cells);
                    for (var i = 0; i < 5_000; i += 7)
                    {
                        cells.Set(new(i % 100, i / 100), -i);
                    }
                });
                break;

            // Capacity alone changes, a long sequence, and one emptied.
            case 2:
                Setup(context =>
                {
                    var lists = context.Write(_lists);
                    lists.Reserve(_ids[4], 100);
                    for (var i = 0; i < 40_000; i++)
                    {
                        lists.Append(_ids[5], i);
                    }

                    lists.Append(_ids[6], 1);
                    lists.Clear(_ids[6]);
                });
                break;
            case 3:
                Clock.Execute(_write, 7);
                break;

            // A rejected scope restores values, and records what it touched.
            case 4:
                Clock.Execute(_rejected, 8);
                break;

            // Removal and the reuse of slots and indices.
            case 5:
                Setup(context =>
                {
                    var pairs = context.Write(_pairs);
                    pairs.Remove(_ids[2], _ids[1]);
                    pairs.Add(_ids[2], _ids[900], -1);
                    context.DestroyEntity(_ids[10]);
                    context.DestroyEntity(_ids[2_999]);
                    var again = context.CreateEntity();
                    context.Write(_values).Add(again, -5);
                });
                break;

            // Ids issued by a scope that is rolled back stay issued.
            case 6:
                EntityId escaped = default;
                try
                {
                    Setup(context =>
                    {
                        escaped = context.CreateEntity();
                        throw new InvalidOperationException("abandoned");
                    });
                }
                catch (InvalidOperationException)
                {
                }

                Setup(context => context.Write(_values).Set(_ids[0], escaped.Index));
                break;
            case 7:
                for (var i = 0; i < 20; i++)
                {
                    _requests.Add(Clock.Schedule(_work, Clock.Now + SimulationDuration.FromSeconds(10 + i), i));
                }

                break;
            case 8:
                Clock.Cancel(_work, _requests[3]);
                Clock.Reschedule(_work, _requests[4], Clock.Now + SimulationDuration.FromSeconds(50));
                break;

            // Delivery retires requests; only the clock and the queue change.
            case 9:
                Clock.AdvanceBy(SimulationDuration.FromSeconds(13));
                break;
            case 10:
                _requests.Add(Clock.Schedule(_work, Clock.Now + SimulationDuration.FromSeconds(100), -1));
                break;
            // Parallel writers of separate partitions.
            case 11:
                Parallel();
                break;
            default:
                Setup(context =>
                {
                    var lists = context.Write(_lists);
                    lists.Remove(_ids[5]);
                    context.Write(_values).Remove(_ids[0]);
                });
                break;
        }
    }
}
