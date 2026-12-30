using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Farm-Punk reference activity over the synthesis capability: supply a machine, start it, fetch more
// material while it runs, and collect the output of exactly that run. Illustrative numbers only.

/// <summary>Carry material from one holder to another.</summary>
public readonly record struct FetchJob(EntityId From, EntityId To, long Amount, SimulationDuration Walk);

public readonly record struct FertilizeJob(
    EntityId Machine,
    EntityId Depot,
    long Supply,
    long Extra,
    SimulationDuration Walk,
    RequestHandle Process,
    SynthesisOutcome Outcome);

public readonly record struct OwnedMachine(EntityId Machine, EntityId Owner);

public readonly record struct MachineProcess(EntityId Machine, RequestHandle Process);

public readonly record struct Collection(EntityId Machine, EntityId Collector, long Amount);

public static class FertilizingRejection
{
    public const string Watched = "synthesis.watched";
    public const string NotProduced = "synthesis.not-produced";
    public const string NoReceipt = "synthesis.no-receipt";
}

public sealed class Fertilizing
{
    /// <summary>How long a lost notification can delay the activity.</summary>
    public static SimulationDuration Fallback { get; } = SimulationDuration.FromSeconds(30);

    private readonly FarmSynthesis _synthesis;
    private readonly SynthesisReceipts _receipts;

    public Fertilizing(FarmSynthesis synthesis, SynthesisReceipts receipts, long batch = 5)
    {
        ArgumentNullException.ThrowIfNull(synthesis);
        ArgumentNullException.ThrowIfNull(receipts);
        _synthesis = synthesis;
        _receipts = receipts;
        var store = receipts.Store;
        var read = AccessSet.Of(Access.Read(store));

        StartWatched = Composed.Atomic<OwnedMachine>(
            "synthesis.start-watched",
            AccessSet.Union(synthesis.Start.Access, AccessSet.Of(Access.Structure(store))),
            StartBody);
        Forget = Composed.Atomic<OwnedMachine>("synthesis.forget", AccessSet.Of(Access.Structure(store)), ForgetBody);
        Process = Operation.Define<EntityId, RequestHandle>(
            "synthesis.watched-process",
            read,
            (context, machine) => context.Read(store).TryGet(machine, out var receipt) ? receipt.Process : default);
        // A receipt that is gone or names another run has nothing left to wait for.
        Finished = Operation.Define<MachineProcess, bool>(
            "synthesis.finished",
            read,
            (context, of) => !context.Read(store).TryGet(of.Machine, out var receipt) ||
                receipt.Process != of.Process || receipt.Outcome != SynthesisOutcome.Running);
        Outcome = Operation.Define<MachineProcess, SynthesisOutcome>(
            "synthesis.outcome",
            read,
            (context, of) => context.Read(store).TryGet(of.Machine, out var receipt) && receipt.Process == of.Process
                ? receipt.Outcome
                : SynthesisOutcome.None);
        Watching = Composed.Atomic<Watch<MachineProcess>>("synthesis.watch", AccessSet.Of(Access.Write(store)), WatchBody);
        Unwatching = Composed.Atomic<Watch<MachineProcess>>("synthesis.unwatch", AccessSet.Of(Access.Write(store)), UnwatchBody);

        TransferProduct = Quantities.Transfer("product.transfer", synthesis.Product, synthesis.Product);
        Collect = Operation.Define<Collection, CommitResult>(
            "synthesis.collect",
            TransferProduct.Access,
            (context, args) => TransferProduct.Invoke(context, new QuantityTransfer(args.Machine, args.Collector, args.Amount)));

        Fetch = Activity.Define<FetchJob>("farm.fetch-material", fetch => fetch
            .Wait(static (_, job) => job.Walk, cue: "material.picked-up")
            .Command(synthesis.TransferMaterial, static (_, job) => new QuantityTransfer(job.From, job.To, job.Amount)));

        var finished = ActivityCondition.Notified(
            Finished,
            static (EntityId _, FertilizeJob job) => new MachineProcess(job.Machine, job.Process),
            Watching,
            Unwatching,
            static (EntityId _, FertilizeJob job) => new MachineProcess(job.Machine, job.Process),
            Fallback);

        Definition = Activity.Define<FertilizeJob>("farm.fertilize", activity => activity
            .Call(Fetch, static (_, job) => new FetchJob(job.Depot, job.Machine, job.Supply, job.Walk))
            .Holding(StartWatched, Owned, Forget, Owned, run => run
                .Query(Process, static (_, job) => job.Machine, static (job, process) => job with { Process = process })
                .Fork(
                    machine => machine
                        .WaitFor(finished, cue: "synthesis.finished")
                        .Query(
                            Outcome,
                            static (_, job) => new MachineProcess(job.Machine, job.Process),
                            static (job, outcome) => job with { Outcome = outcome })
                        .Require(static job => job.Outcome == SynthesisOutcome.Completed, FertilizingRejection.NotProduced),
                    prepare => prepare
                        .Call(Fetch, static (actor, job) => new FetchJob(job.Depot, actor, job.Extra, job.Walk)))
                .Command(Collect, (actor, job) => new Collection(job.Machine, actor, batch))));

        static OwnedMachine Owned(EntityId actor, FertilizeJob job) => new(job.Machine, actor);
    }

    public Operation<OwnedMachine, CommitResult> StartWatched { get; }

    public Operation<OwnedMachine, CommitResult> Forget { get; }

    public Operation<EntityId, RequestHandle> Process { get; }

    public Operation<MachineProcess, bool> Finished { get; }

    public Operation<MachineProcess, SynthesisOutcome> Outcome { get; }

    public Operation<Watch<MachineProcess>, CommitResult> Watching { get; }

    public Operation<Watch<MachineProcess>, CommitResult> Unwatching { get; }

    public Operation<QuantityTransfer, CommitResult> TransferProduct { get; }

    public Operation<Collection, CommitResult> Collect { get; }

    public ActivityDefinition<FetchJob> Fetch { get; }

    public ActivityDefinition<FertilizeJob> Definition { get; }

    private Decision StartBody(SimContext context, OwnedMachine args)
    {
        var receipts = context.Write(_receipts.Store);
        var watched = receipts.TryGet(args.Machine, out var existing);
        if (watched && existing.Owner != args.Owner && context.IsAlive(existing.Owner))
        {
            return Decision.Reject(FertilizingRejection.Watched);
        }

        var started = _synthesis.Start.Invoke(context, args.Machine);
        if (!started.Succeeded())
        {
            return Decision.Reject(started.Reason!);
        }

        var process = context.Read(_synthesis.Synthesizers).Get(args.Machine).Pending;
        var receipt = new SynthesisReceipt(args.Owner, process, SynthesisOutcome.Running, default);
        if (watched)
        {
            receipts.Set(args.Machine, receipt);
        }
        else
        {
            receipts.Add(args.Machine, receipt);
        }

        return Decision.Commit;
    }

    private Decision ForgetBody(SimContext context, OwnedMachine args)
    {
        var receipts = context.Write(_receipts.Store);
        if (receipts.TryGet(args.Machine, out var receipt) && receipt.Owner == args.Owner)
        {
            receipts.Remove(args.Machine);
        }

        return Decision.Commit;
    }

    private Decision WatchBody(SimContext context, Watch<MachineProcess> watch)
    {
        var receipts = context.Write(_receipts.Store);
        if (!receipts.TryGet(watch.Args.Machine, out var receipt) || receipt.Process != watch.Args.Process)
        {
            return Decision.Reject(FertilizingRejection.NoReceipt);
        }

        receipts.Set(watch.Args.Machine, receipt with { Waiter = watch.Waiter });
        return Decision.Commit;
    }

    private Decision UnwatchBody(SimContext context, Watch<MachineProcess> watch)
    {
        var receipts = context.Write(_receipts.Store);
        if (receipts.TryGet(watch.Args.Machine, out var receipt) && receipt.Waiter == watch.Waiter)
        {
            receipts.Set(watch.Args.Machine, receipt with { Waiter = default });
        }

        return Decision.Commit;
    }
}
