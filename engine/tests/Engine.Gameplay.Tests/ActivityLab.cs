using Engine.Gameplay.Activities;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

/// <summary>What the lab actor did. <c>Trail</c> records releases as decimal digits, oldest first.</summary>
internal readonly record struct Tally(long Value, long Holds, long Trail);

/// <summary>A gate the lab actor waits on, and the switches that make steps misbehave.</summary>
internal readonly record struct Gate(bool Open, bool RefuseRelease, bool Explode, ActivityWaiter Listener);

internal readonly record struct LabJob(EntityId Gate, int Count, int Limit, long Seen, SimulationDuration Time);

internal readonly record struct Held(EntityId Actor, EntityId Gate, int Digit);

/// <summary>
/// A tiny domain with real operations for the behaviour no reference activity should have: late refusals,
/// faults, refused releases and hand made notifications.
/// </summary>
internal sealed class ActivityLab
{
    public const string Late = "lab.late";
    public const string Refused = "lab.release-refused";

    public ActivityLab(Func<ActivityLab, ActivityDefinition<LabJob>> definition, int transitionLimit = 32)
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        Tallies = world.RegisterComponent<Tally>("tally");
        Gates = world.RegisterComponent<Gate>("gate");
        Runtime = new ActivityRuntime(Clock, transitionLimit);
        Group = Runtime.AddGroup("lab");

        var tally = AccessSet.Of(Access.Write(Tallies));
        var gates = AccessSet.Of(Access.Write(Gates));
        var both = AccessSet.Union(tally, gates);
        Bump = Composed.Atomic<EntityId>("lab.bump", tally, (context, actor) => Add(context, actor, 1));
        Poison = Composed.Atomic<EntityId>("lab.poison", tally, (context, actor) =>
        {
            Add(context, actor, 100);
            return Decision.Reject(Late);
        });
        Explode = Composed.Atomic<(EntityId Actor, EntityId Gate)>("lab.explode", both, (context, args) =>
        {
            Add(context, args.Actor, 10);
            return context.Read(Gates).Get(args.Gate).Explode ? throw new InvalidOperationException("lab fault") : Decision.Commit;
        });
        Value = Operation.Define<EntityId, long>(
            "lab.value", AccessSet.Of(Access.Read(Tallies)), (context, actor) => context.Read(Tallies).Get(actor).Value);
        Hold = Composed.Atomic<Held>("lab.hold", tally, (context, held) =>
        {
            var tallies = context.Write(Tallies);
            var state = tallies.Get(held.Actor);
            tallies.Set(held.Actor, state with { Holds = state.Holds + 1 });
            return Decision.Commit;
        });
        Drop = Composed.Atomic<Held>("lab.drop", both, (context, held) =>
        {
            var gate = context.Read(Gates).Get(held.Gate);
            if (gate.Explode)
            {
                throw new InvalidOperationException("lab fault");
            }

            if (gate.RefuseRelease)
            {
                return Decision.Reject(Refused);
            }

            var tallies = context.Write(Tallies);
            var state = tallies.Get(held.Actor);
            tallies.Set(held.Actor, state with { Holds = state.Holds - 1, Trail = (state.Trail * 10) + held.Digit });
            return Decision.Commit;
        });
        IsOpen = Operation.Define<EntityId, bool>(
            "lab.is-open",
            AccessSet.Of(Access.Read(Gates)),
            (context, gate) => context.Read(Gates).Get(gate) is { Explode: false } state
                ? state.Open
                : throw new InvalidOperationException("lab fault"));
        Listen = Composed.Atomic<Watch<EntityId>>("lab.listen", gates, (context, watch) =>
        {
            var store = context.Write(Gates);
            store.Set(watch.Args, store.Get(watch.Args) with { Listener = watch.Waiter });
            return Decision.Commit;
        });
        Unlisten = Composed.Atomic<Watch<EntityId>>("lab.unlisten", gates, (context, watch) =>
        {
            var store = context.Write(Gates);
            var gate = store.Get(watch.Args);
            if (gate.Listener == watch.Waiter)
            {
                store.Set(watch.Args, gate with { Listener = default });
            }

            return Decision.Commit;
        });
        var notify = AccessSet.Union(gates, Group.Notifier.Access);
        Open = Composed.Atomic<EntityId>("lab.open", notify, (context, gate) =>
        {
            var store = context.Write(Gates);
            var state = store.Get(gate) with { Open = true };
            store.Set(gate, state);
            Group.Notifier.Notify(context, state.Listener);
            return Decision.Commit;
        });
        Nudge = Composed.Atomic<ActivityWaiter>("lab.nudge", Group.Notifier.Access, (context, waiter) =>
        {
            Group.Notifier.Notify(context, waiter);
            return Decision.Commit;
        });

        Activity = Group.Add(definition(this));
        Runtime.Seal();
    }

    public SimulationCoordinator Clock { get; }

    public ActivityRuntime Runtime { get; }

    public ActivityGroup Group { get; }

    public Activity<LabJob> Activity { get; }

    public ComponentStore<Tally> Tallies { get; }

    public ComponentStore<Gate> Gates { get; }

    public Operation<EntityId, CommitResult> Bump { get; }

    public Operation<EntityId, CommitResult> Poison { get; }

    public Operation<(EntityId Actor, EntityId Gate), CommitResult> Explode { get; }

    public Operation<EntityId, long> Value { get; }

    public Operation<Held, CommitResult> Hold { get; }

    public Operation<Held, CommitResult> Drop { get; }

    public Operation<EntityId, bool> IsOpen { get; }

    public Operation<Watch<EntityId>, CommitResult> Listen { get; }

    public Operation<Watch<EntityId>, CommitResult> Unlisten { get; }

    public Operation<EntityId, CommitResult> Open { get; }

    public Operation<ActivityWaiter, CommitResult> Nudge { get; }

    public ActivityCondition<LabJob> GateOpen(SimulationDuration? fallback = null) => ActivityCondition.Notified(
        IsOpen,
        static (EntityId _, LabJob job) => job.Gate,
        Listen,
        Unlisten,
        static (EntityId _, LabJob job) => job.Gate,
        fallback);

    public EntityId Actor() => Clock.Setup(context =>
    {
        var actor = context.CreateEntity();
        context.Write(Tallies).Add(actor, default);
        return actor;
    });

    public EntityId NewGate(bool open = false) => Clock.Setup(context =>
    {
        var gate = context.CreateEntity();
        context.Write(Gates).Add(gate, new Gate(open, false, false, default));
        return gate;
    });

    public void Change(EntityId gate, Func<Gate, Gate> change) => Clock.Setup(context =>
    {
        context.Write(Gates).Set(gate, change(context.Read(Gates).Get(gate)));
        return 0;
    });

    public Tally Of(EntityId actor) => Clock.Setup(context => context.Read(Tallies).Get(actor));

    public Gate State(EntityId gate) => Clock.Setup(context => context.Read(Gates).Get(gate));

    public CommitResult Start(EntityId actor, EntityId gate, int limit = 3, long seconds = 1) => Clock.Execute(
        Activity.Start, new ActivityStart<LabJob>(actor, new LabJob(gate, 0, limit, 0, Seconds(seconds))));

    public CommitResult Do(Operation<EntityId, CommitResult> operation, EntityId actor) => Clock.Execute(operation, actor);

    public ActivityStatus Status(EntityId actor) => Clock.Execute(Runtime.Status, actor);

    public ActivitySnapshot? Inspect(EntityId actor) => Clock.Execute(Runtime.Inspect, actor);

    public AdvanceResult Run(long microseconds = 0) => Clock.AdvanceBy(SimulationDuration.FromMicroseconds(microseconds));

    public AdvanceResult RunSeconds(long seconds) => Clock.AdvanceBy(Seconds(seconds));

    private Decision Add(SimContext context, EntityId actor, long amount)
    {
        var tallies = context.Write(Tallies);
        var state = tallies.Get(actor);
        tallies.Set(actor, state with { Value = state.Value + amount });
        return Decision.Commit;
    }
}
