using Engine.Gameplay.Coordination;
using Engine.Simulation;

namespace Engine.Gameplay.Tests;

public class ClaimTests
{
    private static readonly ClaimOwner Plan = new(1, 7, 1);
    private static readonly ClaimOwner Work = new(2, 9);

    public readonly record struct Shelf(EntityId Place, int Good);

    private sealed class Lab
    {
        private readonly ComponentStore<long> _stock;
        private readonly Operation<Func<SimContext, string?>, CommitResult> _do;
        private readonly Operation<Func<SimContext, long>, long> _ask;

        public Lab(bool exclusive = false)
        {
            World = new SimulationWorld();
            Clock = World.Coordinate();
            _stock = World.RegisterComponent<long>("stock");
            var reads = AccessSet.Of(Access.Read(_stock));
            Things = new ClaimDomain<EntityId>(World, Clock, "things", reads, (context, pool) =>
                !context.Read(_stock).TryGet(pool, out var n) ? PoolAvailability.Invalid
                : n < 0 ? PoolAvailability.Unknown
                : PoolAvailability.Known(n), exclusive);
            Shelves = new ClaimDomain<Shelf>(World, Clock, "shelves", reads, (context, pool) =>
                context.Read(_stock).TryGet(pool.Place, out var n) ? PoolAvailability.Known(n) : PoolAvailability.Invalid);
            var access = AccessSet.Union(Things.WriteAccess, Shelves.WriteAccess, AccessSet.Of(Access.Structure(_stock)));

            // The body runs inside one atomic scope; a returned reason rejects all of it.
            _do = Composed.Atomic<Func<SimContext, string?>>("test.do", access, static (context, body) =>
                body(context) is { } reason ? Decision.Reject(reason) : Decision.Commit);
            _ask = Operation.Define<Func<SimContext, long>, long>("test.ask", access, static (context, body) => body(context));
        }

        public SimulationWorld World { get; }

        public SimulationCoordinator Clock { get; }

        public ClaimDomain<EntityId> Things { get; }

        public ClaimDomain<Shelf> Shelves { get; }

        public EntityId Entity(long? stock = null) => Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            if (stock is { } n)
            {
                context.Write(_stock).Add(id, n);
            }

            return id;
        });

        public CommitResult Do(Func<SimContext, string?> body) => Clock.Execute(_do, body);

        public void Destroy(EntityId id) => Clock.Setup(context => context.DestroyEntity(id));

        public void Stock(EntityId id, long amount) => Do(context =>
        {
            context.Write(_stock).Set(id, amount);
            return null;
        });

        public long Ask(Func<SimContext, long> body) => Clock.Execute(_ask, body);

        public long Claimed(EntityId pool) => Ask(c => Things.Claimed(c, pool));

        public long Held(EntityId actor, EntityId pool, ClaimOwner? owner = null) => Ask(c => Things.Held(c, actor, pool, owner));

        public (string? Reason, ClaimToken<EntityId> Token) Take(
            EntityId actor, EntityId pool, long amount, ClaimOwner? owner = null, SimulationInstant until = default)
        {
            ClaimToken<EntityId> token = default;
            var result = Do(c => Things.TryAcquire(c, new(actor, owner ?? Plan), new(pool, amount, until), out token));
            return (result.Reason, result.IsCommitted ? token : default);
        }

        public bool Release(ClaimToken<EntityId> token)
        {
            var released = false;
            Do(context =>
            {
                released = Things.TryRelease(context, token);
                return null;
            });
            return released;
        }

        public void Run(double seconds) => Clock.AdvanceBy(SimulationDuration.FromMicroseconds((long)(seconds * 1e6)));

        public SimulationInstant In(double seconds) => Clock.Now + SimulationDuration.FromMicroseconds((long)(seconds * 1e6));
    }

    [Test]
    public async Task Claims_fit_what_the_pool_has_and_independent_owners_add_up()
    {
        var lab = new Lab();
        var (pool, a, b) = (lab.Entity(10), lab.Entity(), lab.Entity());
        var (_, first) = lab.Take(a, pool, 4);
        await Assert.That(lab.Take(a, pool, 3, Work).Reason).IsNull();
        await Assert.That(lab.Take(b, pool, 4).Reason).IsEqualTo(ClaimRejection.Refused);
        await Assert.That(lab.Take(b, pool, long.MaxValue).Reason).IsEqualTo(ClaimRejection.Refused);
        await Assert.That(lab.Take(b, pool, 3).Reason).IsNull();
        await Assert.That((lab.Claimed(pool), lab.Held(a, pool), lab.Held(a, pool, Work))).IsEqualTo((10, 7, 3));

        await Assert.That(lab.Release(first)).IsTrue();
        await Assert.That(lab.Release(first)).IsFalse();
        await Assert.That((lab.Claimed(pool), lab.Held(a, pool))).IsEqualTo((6, 3));
        await Assert.That(lab.Take(a, lab.Entity(), 1).Reason).IsEqualTo(ClaimRejection.InvalidPool);
        await Assert.That(lab.Take(a, lab.Entity(-1), 1).Reason).IsEqualTo(ClaimRejection.UnknownAvailability);
        await Assert.That(lab.Take(a, pool, 0).Reason).IsEqualTo(ClaimRejection.Amount);
    }

    [Test]
    public async Task An_exclusive_domain_has_one_claim_of_one()
    {
        var lab = new Lab(exclusive: true);
        var (spot, a, b) = (lab.Entity(5), lab.Entity(), lab.Entity());
        await Assert.That(lab.Take(a, spot, 2).Reason).IsEqualTo(ClaimRejection.Amount);
        await Assert.That(lab.Take(a, spot, 1).Reason).IsNull();
        await Assert.That(lab.Take(b, spot, 1).Reason).IsEqualTo(ClaimRejection.Refused);
        await Assert.That(lab.Take(a, spot, 1, Work).Reason).IsEqualTo(ClaimRejection.Refused);
    }

    [Test]
    public async Task A_replacement_is_net_compound_and_all_or_nothing()
    {
        var lab = new Lab();
        var (grain, water, a, b) = (lab.Entity(10), lab.Entity(5), lab.Entity(), lab.Entity());
        var scope = new ClaimScope(a, Plan);
        lab.Take(a, grain, 2, Work);
        await Assert.That(lab.Do(c => lab.Things.Replace(c, scope, [new(grain, 3), new(grain, 3), new(water, 5)])).IsCommitted).IsTrue();
        await Assert.That((lab.Held(a, grain), lab.Held(a, grain, Plan), lab.Held(a, water))).IsEqualTo((8, 6, 5));

        // The second requirement does not fit: the first keeps its old claim too.
        var refused = lab.Do(c => lab.Things.Replace(c, scope, [new(grain, 1), new(water, 6)]));
        await Assert.That(refused.Reason).IsEqualTo(ClaimRejection.Refused);
        await Assert.That((lab.Held(a, grain, Plan), lab.Held(a, water))).IsEqualTo((6, 5));

        // Under shortage a reduction and an unchanged total still pass; growth does not.
        lab.Stock(grain, 1);
        await Assert.That(lab.Ask(c => lab.Things.Shortfall(c, grain)!.Value)).IsEqualTo(7);
        await Assert.That(lab.Do(c => lab.Things.Replace(c, scope, [new(grain, 6), new(water, 5)])).IsCommitted).IsTrue();
        await Assert.That(lab.Do(c => lab.Things.Replace(c, scope, [new(grain, 4)])).IsCommitted).IsTrue();
        await Assert.That(lab.Do(c => lab.Things.Replace(c, scope, [new(grain, 5)])).Reason).IsEqualTo(ClaimRejection.Refused);
        await Assert.That((lab.Held(a, grain), lab.Held(a, water))).IsEqualTo((6, 0));

        // A later rejection in the same scope takes the claims back with it.
        var late = lab.Do(c => lab.Things.Replace(c, scope, []) ?? "test.later");
        await Assert.That(late.Reason).IsEqualTo("test.later");
        await Assert.That(lab.Held(a, grain)).IsEqualTo(6);
        await Assert.That(lab.Clock.Execute(lab.Things.ReleaseScope, scope).IsCommitted).IsTrue();
        await Assert.That(lab.Held(a, grain)).IsEqualTo(2);
        await Assert.That(lab.Take(b, water, 5).Reason).IsNull();
    }

    [Test]
    public async Task Transfer_and_renewal_give_a_new_identity_without_admitting_again()
    {
        var lab = new Lab();
        var (pool, a) = (lab.Entity(5), lab.Entity());
        var (_, planned) = lab.Take(a, pool, 5, until: lab.In(2));
        lab.Stock(pool, 0);

        ClaimToken<EntityId> working = default;
        await Assert.That(lab.Do(c => lab.Things.Transfer(c, planned, Work, out working)).IsCommitted).IsTrue();
        await Assert.That(lab.Release(planned)).IsFalse();
        await Assert.That((lab.Held(a, pool, Plan), lab.Held(a, pool, Work))).IsEqualTo((0, 5));

        ClaimToken<EntityId> renewed = default;
        await Assert.That(lab.Do(c => lab.Things.Renew(c, working, lab.In(10), out renewed)).IsCommitted).IsTrue();
        await Assert.That(lab.Do(c => lab.Things.Renew(c, working, lab.In(20), out _)).Reason).IsEqualTo(ClaimRejection.Stale);
        lab.Run(5);
        await Assert.That(lab.Held(a, pool)).IsEqualTo(5);
        lab.Run(6);
        await Assert.That(lab.Held(a, pool)).IsEqualTo(0);
        await Assert.That(lab.Release(renewed)).IsFalse();
    }

    [Test]
    public async Task An_expired_claim_counts_for_nothing_at_its_instant_and_is_then_removed()
    {
        var lab = new Lab();
        var (pool, a, b) = (lab.Entity(3), lab.Entity(), lab.Entity());
        var until = lab.In(1);
        lab.Take(a, pool, 3, until: until);
        lab.Run(0.9);
        await Assert.That(lab.Take(b, pool, 1).Reason).IsEqualTo(ClaimRejection.Refused);

        // Dispatch at the instant removes it; a query at the instant never counts it, whoever runs first.
        lab.Run(0.1);
        await Assert.That(lab.Claimed(pool)).IsEqualTo(0);
        await Assert.That(lab.Take(b, pool, 3).Reason).IsNull();
        await Assert.That(lab.Ask(c => c.Read(lab.Things.Members).Contains(a, pool) ? 1 : 0)).IsEqualTo(0);
    }

    [Test]
    public async Task Destroyed_actors_and_pools_leave_nothing_that_counts_or_answers_an_old_token()
    {
        var lab = new Lab();
        var (pool, other, a) = (lab.Entity(5), lab.Entity(5), lab.Entity());
        var (_, token) = lab.Take(a, pool, 5, until: lab.In(3));
        lab.Destroy(a);
        await Assert.That(lab.Claimed(pool)).IsEqualTo(0);
        var next = lab.Entity();
        await Assert.That(next.Index).IsEqualTo(a.Index);
        lab.Take(next, pool, 5);
        await Assert.That(lab.Release(token)).IsFalse();
        lab.Run(5);
        await Assert.That(lab.Held(next, pool)).IsEqualTo(5);

        // A raw destruction of the pool hides its claims; the actor's next change drops them.
        lab.Take(next, other, 1);
        lab.Destroy(pool);
        await Assert.That(lab.Held(next, pool)).IsEqualTo(0);
        lab.Take(next, other, 1, Work);
        await Assert.That(lab.Ask(c => c.Read(lab.Things.Claims).Count(next))).IsEqualTo(2);
    }

    [Test]
    public async Task A_composite_pool_is_invalidated_by_whoever_removes_it()
    {
        var lab = new Lab();
        var (place, a, b) = (lab.Entity(4), lab.Entity(), lab.Entity());
        var (wheat, oats) = (new Shelf(place, 1), new Shelf(place, 2));
        lab.Do(c => lab.Shelves.TryAcquire(c, new(a, Plan), new(wheat, 4), out _));
        lab.Do(c => lab.Shelves.TryAcquire(c, new(b, Plan), new(oats, 4), out _));
        lab.Do(c => lab.Shelves.TryAcquire(c, new(a, Plan), new(oats, 0), out _));
        await Assert.That(lab.Ask(c => lab.Shelves.Claimed(c, wheat))).IsEqualTo(4);
        await Assert.That(lab.Clock.Execute(lab.Shelves.Invalidate, wheat).IsCommitted).IsTrue();
        await Assert.That(lab.Ask(c => lab.Shelves.Claimed(c, wheat) + c.Read(lab.Shelves.Claims).Count(a))).IsEqualTo(0);
        await Assert.That(lab.Ask(c => lab.Shelves.Claimed(c, oats))).IsEqualTo(4);
    }
}
