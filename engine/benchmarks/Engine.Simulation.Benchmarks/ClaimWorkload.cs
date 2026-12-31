using Engine.Gameplay;
using Engine.Gameplay.Coordination;

namespace Engine.Simulation.Benchmarks;

/// <summary>Claim reads, admissions and releases with other actors already claiming the first pool.</summary>
internal sealed class ClaimWorkload
{
    private readonly Operation<int, long> _claimed;
    private readonly Operation<int, CommitResult> _replace;
    private readonly Operation<int, CommitResult> _churn;
    private readonly ClaimProposal<EntityId>[] _wanted;

    public ClaimWorkload(int fanIn, int pools)
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        Domain = new ClaimDomain<EntityId>(
            world, Clock, "bench", AccessSet.None, static (_, _) => PoolAvailability.Known(long.MaxValue / 2));
        var entities = Clock.Setup(context =>
        {
            var made = new EntityId[pools + fanIn + 1];
            for (var i = 0; i < made.Length; i++)
            {
                made[i] = context.CreateEntity();
            }

            return made;
        });
        var shared = entities[..pools];
        var actor = entities[pools];
        _wanted = [.. shared.Select(static pool => new ClaimProposal<EntityId>(pool, 1))];
        _claimed = Operation.Define<int, long>("bench.claimed", Domain.ReadAccess, (context, _) => Domain.Claimed(context, shared[0]));
        _replace = Composed.Atomic<int>("bench.replace", Domain.WriteAccess, (context, amount) =>
        {
            for (var i = 0; i < _wanted.Length; i++)
            {
                _wanted[i] = _wanted[i] with { Amount = amount };
            }

            return Domain.Replace(context, new ClaimScope(actor, new ClaimOwner(1, 1)), _wanted) is { } reason
                ? Decision.Reject(reason)
                : Decision.Commit;
        });

        // Acquire with a deadline and release it again: index, sequence and scheduled request churn.
        _churn = Composed.Atomic<int>("bench.churn", Domain.WriteAccess, (context, _) =>
        {
            Domain.TryAcquire(context, new ClaimScope(actor, new ClaimOwner(2, 2)),
                new(shared[0], 1, context.Now + SimulationDuration.FromSeconds(60)), out var token);
            Domain.TryRelease(context, token);
            return Decision.Commit;
        });
        foreach (var other in entities[(pools + 1)..])
        {
            Clock.Execute(Domain.Acquire, (new ClaimScope(other, new ClaimOwner(1, 1)), new ClaimProposal<EntityId>(shared[0], 1)));
        }
    }

    public SimulationCoordinator Clock { get; }

    public ClaimDomain<EntityId> Domain { get; }

    public long Claimed() => Clock.Execute(_claimed, 0);

    public CommitResult Replace(int amount) => Clock.Execute(_replace, amount);

    public CommitResult Churn() => Clock.Execute(_churn, 0);
}
