using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Planning.Tests;

internal readonly record struct Job(int Tool, int Seconds);

internal readonly record struct Shop(int ForbiddenTool, bool RefuseRelease, int Held, int Noted);

/// <summary>One activity that holds a tool while it works: enough to have cleanup that can be refused.</summary>
internal class Workshop : IPlanExecutor<Job>
{
    public const string Forbidden = "shop.forbidden";

    private readonly Activity<Job> _work;
    private readonly DeferredActivation<Job> _deferred;

    /// <param name="populate">False composes only, as a load needs it.</param>
    public Workshop(bool populate = true)
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        Shops = world.RegisterComponent<Shop>("shop");
        Runtime = new ActivityRuntime(Clock);
        Group = Runtime.AddGroup("work");
        var shops = AccessSet.Of(Engine.Simulation.Access.Write(Shops));
        var take = Composed.Atomic<EntityId>("shop.take", shops, (context, actor) =>
        {
            var store = context.Write(Shops);
            var shop = store.Get(actor);
            store.Set(actor, shop with { Held = shop.Held + 1 });
            return Decision.Commit;
        });
        var give = Composed.Atomic<EntityId>("shop.give", shops, (context, actor) =>
        {
            var store = context.Write(Shops);
            var shop = store.Get(actor);
            if (shop.RefuseRelease)
            {
                return Decision.Reject("shop.stuck");
            }

            store.Set(actor, shop with { Held = shop.Held - 1 });
            return Decision.Commit;
        });
        _work = Group.Add(Activity.Define<Job>("work", body => body.Holding(
            take, static (actor, _) => actor, give, static (actor, _) => actor,
            held => held.Wait(static (_, job) => SimulationDuration.FromSeconds(job.Seconds)))));
        _deferred = Runtime.Deferrable(_work);
        Plans = new PlanStore<Job>(world, "jobs");
        Group.Observe(() => Commitment!.OnNotice);
        Commitment = new PlanCommitment<Job>(Plans, Runtime, this);
        Runtime.Seal();
        if (!populate)
        {
            return;
        }

        Actor = Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(Shops).Add(id, default);
            return id;
        });
    }

    public SimulationCoordinator Clock { get; }

    public ActivityRuntime Runtime { get; }

    public ActivityGroup Group { get; }

    public ComponentStore<Shop> Shops { get; }

    public PlanStore<Job> Plans { get; }

    public PlanCommitment<Job> Commitment { get; }

    public EntityId Actor { get; protected set; }

    public AccessSet Access => AccessSet.Of(Engine.Simulation.Access.Write(Shops));

    public Activity<Job> Work => _work;

    public string? Validate(SimContext context, EntityId actor, in Job action) =>
        context.Read(Shops).Get(actor).ForbiddenTool == action.Tool ? Forbidden : null;

    public CommitResult Start(SimContext context, EntityId actor, in Job action) =>
        _work.Start.Invoke(context, new(actor, action));

    public CommitResult Defer(SimContext context, EntityId actor, in Job action, long correlation) =>
        _deferred.Reserve.Invoke(context, new(actor, action, correlation, false));

    public void Change(Func<Shop, Shop> change) => Clock.Setup(context =>
    {
        var store = context.Write(Shops);
        store.Set(Actor, change(store.Get(Actor)));
        return true;
    });

    public CommitmentResult Propose(params Job[] jobs)
    {
        var header = Header;
        return Clock.Execute(Commitment.Commit, new(Actor, header.Stamp, 1, jobs));
    }

    public PlanHeader Header => Clock.Setup(context =>
    {
        Plans.TryRead(context, Actor, out var header);
        return header;
    });

    public PendingActivation Pending => Clock.Setup(context =>
    {
        Runtime.TryReadPending(context, Actor, out var pending);
        return pending;
    });

    public ActivityStatus Status => Clock.Execute(Runtime.Status, Actor);

    public int Held => Clock.Setup(context => context.Read(Shops).Get(Actor).Held);

    public AdvanceResult Run(double seconds) =>
        Clock.AdvanceBy(SimulationDuration.FromMicroseconds((long)(seconds * 1e6)));
}
