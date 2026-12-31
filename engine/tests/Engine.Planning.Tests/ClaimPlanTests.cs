using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Gameplay.Coordination;
using Engine.Gameplay.Projections;
using Engine.Search;
using Engine.Simulation;

namespace Engine.Planning.Tests;

public class ClaimPlanTests
{
    private const string NoStart = "bench.jammed";

    internal readonly record struct Use(EntityId Bench, int Units, int Seconds, bool Jammed = false);

    internal readonly record struct Working(Use Use, ClaimToken<EntityId> Token, ClaimOwner From);

    /// <summary>Plans claim bench units; the activity of an action adopts the plan's claim while it works.</summary>
    private sealed class Benches : IPlanExecutor<Use>
    {
        private readonly ComponentStore<int> _units;
        private readonly Activity<Working> _work;
        private readonly DeferredActivation<Working> _deferred;
        private readonly Operation<Func<SimContext, long>, long> _do;

        public Benches()
        {
            var world = new SimulationWorld();
            Clock = world.Coordinate();
            _units = world.RegisterComponent<int>("units");
            Claims = new ClaimDomain<EntityId>(
                world, Clock, "benches", AccessSet.Of(Engine.Simulation.Access.Read(_units)),
                (context, bench) => context.Read(_units).TryGet(bench, out var n)
                    ? PoolAvailability.Known(n)
                    : PoolAvailability.Invalid);
            Obligations = new PlanClaims<Use, EntityId>(Claims, 1, static (_, _, actions, into) =>
            {
                foreach (ref readonly var action in actions)
                {
                    into.Add(new(action.Bench, action.Units));
                }
            });
            Runtime = new ActivityRuntime(Clock);
            var group = Runtime.AddGroup("work");
            _work = group.Add(Activity.Define<Working>("work", body => body.Holding(
                Claims.Adopt,
                static (_, s) => new ClaimAdoption<EntityId>(s.Token, s.From),
                Claims.ReleaseScope,
                static (actor, s) => new ClaimScope(actor, ClaimOwner.Adopted(s.Token)),
                held => held.Wait(static (_, s) => SimulationDuration.FromSeconds(s.Use.Seconds)))));
            _deferred = Runtime.Deferrable(_work);
            Plans = new PlanStore<Use>(world, "uses", Obligations);
            group.Observe(() => Commitment!.OnNotice);
            Commitment = new PlanCommitment<Use>(Plans, Runtime, this);
            Runtime.Seal();
            _do = Operation.Define<Func<SimContext, long>, long>(
                "test.do", AccessSet.Union(Plans.WriteAccess, Claims.WriteAccess),
                static (context, body) =>
                {
                    var result = 0L;
                    context.Atomic(body, (scope, f) =>
                    {
                        result = f(scope);
                        return Decision.Commit;
                    });
                    return result;
                });
        }

        public SimulationCoordinator Clock { get; }

        public ActivityRuntime Runtime { get; }

        public ClaimDomain<EntityId> Claims { get; }

        public PlanClaims<Use, EntityId> Obligations { get; }

        public PlanStore<Use> Plans { get; }

        public PlanCommitment<Use> Commitment { get; }

        public AccessSet Access => AccessSet.Union(Claims.ReadAccess, Plans.ReadAccess);

        public EntityId Actor() => Clock.Setup(context => context.CreateEntity());

        public EntityId Bench(int units) => Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_units).Add(id, units);
            return id;
        });

        public string? Validate(SimContext context, EntityId actor, in Use action) => null;

        public CommitResult Start(SimContext context, EntityId actor, in Use action) =>
            action.Jammed ? new(CommitStatus.Rejected, 0, NoStart) : _work.Start.Invoke(context, new(actor, Job(context, actor, action)));

        public CommitResult Defer(SimContext context, EntityId actor, in Use action, long correlation) =>
            action.Jammed ? new(CommitStatus.Rejected, 0, NoStart) : _deferred.Reserve.Invoke(context, new(actor, Job(context, actor, action), correlation, false));

        public PlanHeader Header(EntityId actor) => Clock.Setup(context =>
        {
            Plans.TryRead(context, actor, out var header);
            return header;
        });

        public CommitmentResult Propose(EntityId actor, params Use[] uses) =>
            Clock.Execute(Commitment.Commit, new(actor, Header(actor).Stamp, 1, uses));

        public long Do(Func<SimContext, long> body) => Clock.Execute(_do, body);

        public string? Change(Func<SimContext, string?> body)
        {
            string? reason = null;
            Do(context =>
            {
                reason = body(context);
                return 0;
            });
            return reason;
        }

        /// <summary>Claimed in all, and the part the actor's current revision still holds.</summary>
        public (long All, long Planned) Claimed(EntityId actor, EntityId bench)
        {
            var owner = Obligations.Owner(Header(actor).Revision);
            return (Do(c => Claims.Claimed(c, bench)), Do(c => Claims.Held(c, actor, bench, owner)));
        }

        public void Run(double seconds) => Clock.AdvanceBy(SimulationDuration.FromMicroseconds((long)(seconds * 1e6)));

        private Working Job(SimContext context, EntityId actor, Use use)
        {
            Plans.TryRead(context, actor, out var header);
            var owner = Obligations.Owner(header.Revision);
            var claims = context.Read(Claims.Claims);
            for (var i = 0; claims.Has(actor) && claims.TryGet(actor, i, out var claim); i++)
            {
                if (claim.Owner == owner && claim.Pool == use.Bench)
                {
                    return new(use, Claims.Token(actor, claim), owner);
                }
            }

            return new(use, default, owner);
        }
    }

    [Test]
    public async Task Commitment_admits_with_the_plan_and_the_activity_adopts_and_releases()
    {
        var world = new Benches();
        var (bench, a, b) = (world.Bench(2), world.Actor(), world.Actor());
        await Assert.That(world.Propose(a, new Use(bench, 2, 3)).Outcome).IsEqualTo(CommitmentOutcome.Accepted);
        world.Run(0);

        // The activity took the claim over in the same scope: one claim, no longer the plan's.
        await Assert.That(world.Claimed(a, bench)).IsEqualTo((2, 0));
        var refused = world.Propose(b, new Use(bench, 1, 1));
        await Assert.That((refused.Outcome, refused.Reason)).IsEqualTo((CommitmentOutcome.Refused, ClaimRejection.Refused));
        await Assert.That(world.Header(b).Status).IsEqualTo(PlanStatus.None);
        world.Run(5);
        await Assert.That(world.Header(a).Status).IsEqualTo(PlanStatus.Completed);
        await Assert.That(world.Claimed(a, bench)).IsEqualTo((0, 0));
        await Assert.That(world.Propose(b, new Use(bench, 2, 1)).Outcome).IsEqualTo(CommitmentOutcome.Accepted);
    }

    [Test]
    public async Task A_replacement_nets_against_its_predecessor_and_a_refused_start_restores_it()
    {
        var world = new Benches();
        var (near, far, a, b) = (world.Bench(1), world.Bench(3), world.Actor(), world.Actor());

        // Only the first action runs now; the second stays promised by the plan.
        await Assert.That(world.Propose(a, new Use(near, 1, 5), new Use(far, 3, 1)).Outcome).IsEqualTo(CommitmentOutcome.Accepted);
        world.Run(0);
        await Assert.That(world.Claimed(a, far)).IsEqualTo((3, 3));
        await Assert.That(world.Propose(b, new Use(far, 1, 1)).Reason).IsEqualTo(ClaimRejection.Refused);

        var before = world.Header(a);
        var jammed = world.Propose(a, new Use(far, 2, 1, Jammed: true));
        await Assert.That((jammed.Outcome, jammed.Reason)).IsEqualTo((CommitmentOutcome.Refused, NoStart));
        await Assert.That(world.Header(a)).IsEqualTo(before);
        await Assert.That((world.Claimed(a, far), world.Claimed(a, near).All)).IsEqualTo(((3L, 3L), 1L));

        // All three units are its own already, so wanting them again is no new demand.
        // The running activity has to clean up first, so the new plan is deferred and holds its claim meanwhile.
        await Assert.That(world.Propose(a, new Use(far, 3, 2)).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        world.Run(0.1);
        await Assert.That(world.Claimed(a, far).All).IsEqualTo(3);
        await Assert.That(world.Claimed(a, near).All).IsEqualTo(0);
        world.Run(5);
        await Assert.That(world.Claimed(a, far).All).IsEqualTo(0);
    }

    [Test]
    [Arguments("publish")]
    [Arguments("invalidate")]
    [Arguments("finish")]
    [Arguments("clear")]
    [Arguments("advance")]
    public async Task Every_end_of_a_revision_retires_what_it_still_promises(string path)
    {
        var world = new Benches();
        var (first, later, a) = (world.Bench(1), world.Bench(1), world.Actor());
        world.Propose(a, new Use(first, 1, 60), new Use(later, 1, 1));
        world.Run(0);
        await Assert.That(world.Claimed(a, later)).IsEqualTo((1, 1));
        var header = world.Header(a);
        if (path == "advance")
        {
            // Not the last: kept. Then past the last.
            await Assert.That(world.Change(c => world.Plans.Advance(c, a, header.Stamp))).IsNull();
            await Assert.That(world.Claimed(a, later)).IsEqualTo((1, 1));
            header = world.Header(a);
        }

        var reason = world.Change(c => path switch
        {
            "publish" => world.Plans.Publish(c, a, header.Stamp, [new Use(first, 0, 1)]),
            "invalidate" => world.Plans.Invalidate(c, a, header.Stamp),
            "finish" => world.Plans.Finish(c, a, header.Stamp, pastCurrent: false),
            "clear" => world.Plans.Clear(c, a, header.Stamp),
            _ => world.Plans.Advance(c, a, header.Stamp),
        });
        await Assert.That(reason).IsNull();
        await Assert.That(world.Do(c => world.Claims.Claimed(c, later))).IsEqualTo(0);

        // What the running activity adopted is its own until it ends.
        await Assert.That(world.Do(c => world.Claims.Claimed(c, first))).IsEqualTo(1);
        world.Clock.Execute(world.Runtime.Cancel, a);
        world.Run(1);
        await Assert.That(world.Do(c => world.Claims.Claimed(c, first))).IsEqualTo(0);
    }

    [Test]
    public async Task A_retained_plan_keeps_its_promises_and_a_destroyed_actor_leaves_none()
    {
        var world = new Benches();
        var (first, later, a) = (world.Bench(1), world.Bench(1), world.Actor());
        world.Propose(a, new Use(first, 1, 60), new Use(later, 1, 1));
        world.Run(0);
        var stamp = world.Header(a).Stamp;
        await Assert.That(world.Change(c => world.Plans.Retain(c, a, stamp))).IsNull();
        world.Clock.Execute(world.Runtime.Cancel, a);
        world.Run(1);
        await Assert.That((world.Header(a).Status, world.Do(c => world.Claims.Claimed(c, later))))
            .IsEqualTo((PlanStatus.Retained, 1L));
        await Assert.That(world.Do(c => world.Claims.Claimed(c, first))).IsEqualTo(0);
        world.Clock.Setup(c => c.DestroyEntity(a));
        await Assert.That(world.Do(c => world.Claims.Claimed(c, later))).IsEqualTo(0);
    }

    [Test]
    public async Task A_following_action_that_cannot_start_withdraws_the_plan_and_its_promises()
    {
        var world = new Benches();
        var (first, later, a) = (world.Bench(1), world.Bench(1), world.Actor());
        world.Propose(a, new Use(first, 1, 1), new Use(later, 1, 1, Jammed: true));
        world.Run(0);
        await Assert.That(world.Do(c => world.Claims.Claimed(c, later))).IsEqualTo(1);
        world.Run(3);
        await Assert.That(world.Header(a).Status).IsEqualTo(PlanStatus.Invalidated);
        await Assert.That(world.Do(c => world.Claims.Claimed(c, first) + world.Claims.Claimed(c, later))).IsEqualTo(0);
    }

    [Test]
    [Arguments(long.MaxValue, long.MaxValue, 0L, 0L)]
    [Arguments(long.MaxValue, long.MaxValue, long.MaxValue, 0L)]
    [Arguments(10L, long.MaxValue, long.MaxValue, 0L)]
    [Arguments(long.MaxValue, 0L, long.MaxValue, 0L)]
    [Arguments(long.MaxValue, 1L, 0L, long.MaxValue - 1)]
    [Arguments(10L, 4L, 6L, 0L)]
    [Arguments(10L, 4L, 2L, 4L)]
    [Arguments(10L, 12L, 0L, 0L)]
    [Arguments(0L, 0L, 0L, 0L)]
    [Arguments(-5L, long.MaxValue, 0L, 0L)]
    public async Task Free_quantity_never_wraps_and_never_goes_below_nothing(long amount, long others, long held, long free)
    {
        var pool = new SimulationWorld().Setup(static context => context.CreateEntity());
        var baseline = new ClaimBaseline<EntityId>(1);
        await Assert.That(baseline.TryKnow(pool, PoolAvailability.Known(amount), others, held)).IsTrue();
        var deltas = new BranchSlices<ClaimDelta>(2, 1);
        deltas.Initialize(0);

        await Assert.That(baseline.TryFree(deltas, 0, pool, out var found)).IsTrue();
        await Assert.That(found).IsEqualTo(free);
        deltas.Copy(0, 1);
        if (free > 0)
        {
            await Assert.That(baseline.TryAdd(deltas, 1, pool, free)).IsNull();
        }

        await Assert.That(baseline.TryAdd(deltas, 1, pool, 1)).IsNotNull();
        await Assert.That(baseline.TryFree(deltas, 1, pool, out var left)).IsTrue();
        await Assert.That(left).IsEqualTo(0);
    }

    [Test]
    public async Task Exclusive_unknown_and_unmentioned_pools_report_no_free_quantity_they_do_not_have()
    {
        var world = new SimulationWorld();
        var (open, taken, unknown, mine) = world.Setup(static context =>
            (context.CreateEntity(), context.CreateEntity(), context.CreateEntity(), context.CreateEntity()));
        var baseline = new ClaimBaseline<EntityId>(4, exclusive: true);
        baseline.TryKnow(open, PoolAvailability.Known(long.MaxValue), 0);
        baseline.TryKnow(taken, PoolAvailability.Known(long.MaxValue), long.MaxValue);
        baseline.TryKnow(unknown, PoolAvailability.Unknown, 0);
        baseline.TryKnow(mine, PoolAvailability.Known(0), 0, replaceable: 1);
        var deltas = new BranchSlices<ClaimDelta>(1, 4);
        deltas.Initialize(0);

        long? Free(EntityId pool) => baseline.TryFree(deltas, 0, pool, out var free) ? free : null;
        await Assert.That((Free(open), Free(taken), Free(mine), Free(default))).IsEqualTo((1L, 0L, 1L, (long?)null));
        await Assert.That(Free(unknown) ?? 0).IsEqualTo(0);
    }

    [Test]
    public async Task A_branch_judges_replacements_as_live_admission_does()
    {
        var (near, far, hidden) = (Pool(1), Pool(2), Pool(3));
        var baseline = new ClaimBaseline<EntityId>(2);
        await Assert.That(baseline.TryKnow(near, PoolAvailability.Known(3), others: 1, held: 2)).IsTrue();
        await Assert.That(baseline.TryKnow(far, PoolAvailability.Unknown, others: 0, held: 1)).IsTrue();
        await Assert.That(baseline.TryKnow(hidden, PoolAvailability.Known(9), 0)).IsFalse();
        var deltas = new BranchSlices<ClaimDelta>(3, 2);
        deltas.Initialize(0);

        await Assert.That(baseline.TryReplace(deltas, 0, [new(hidden, 1)])).IsEqualTo(ProjectionRejection.Unknown);
        await Assert.That(baseline.TryReplace(deltas, 0, [new(near, 2), new(far, 2)])).IsEqualTo(ClaimRejection.UnknownAvailability);
        await Assert.That(baseline.TryReplace(deltas, 0, [new(near, 3)])).IsEqualTo(ClaimRejection.Refused);
        await Assert.That(deltas.Count(0)).IsEqualTo(0);

        // Keeping what is held passes without knowing; the unmentioned is let go.
        await Assert.That(baseline.TryReplace(deltas, 0, [new(near, 1), new(near, 1)])).IsNull();
        deltas.Copy(0, 1);
        await Assert.That(baseline.TryReplace(deltas, 1, [new(near, 1)])).IsNull();
        await Assert.That(Held(deltas, 0, near) * 10 + Held(deltas, 0, far)).IsEqualTo(20);
        await Assert.That(Held(deltas, 1, near)).IsEqualTo(1);

        var narrow = new BranchSlices<ClaimDelta>(1, 1);
        narrow.Initialize(0);
        await Assert.That(baseline.TryReplace(narrow, 0, [])).IsEqualTo(ProjectionRejection.Scratch);
        await Assert.That(narrow.Count(0)).IsEqualTo(0);

        long Held(BranchSlices<ClaimDelta> from, int slot, EntityId pool)
        {
            baseline.TryHeld(from, slot, pool, out var held);
            return held;
        }

        static EntityId Pool(int n)
        {
            var world = new SimulationWorld();
            return world.Setup(context =>
            {
                var id = context.CreateEntity();
                for (var i = 1; i < n; i++)
                {
                    id = context.CreateEntity();
                }

                return id;
            });
        }
    }
}
