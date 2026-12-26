using static Engine.Simulation.Tests.Time;

namespace Engine.Simulation.Tests;

/// <summary>Scheduling as part of gameplay transactions: the farm workshop.</summary>
public sealed class TemporalFarmTests
{
    [Test]
    public async Task ProductionStartsAtomicallyAndCompletesExactlyOnceWhenDue()
    {
        var farm = new Farm();
        using var evidence = farm.World.Subscribe(new MutationFilter());
        farm.Clock.AdvanceTo(AtSeconds(2));

        var start = farm.Clock.Execute(farm.Start, (false, 0), correlation: 77);
        var records = evidence.Drain();
        var started = farm.State;
        var early = farm.Clock.AdvanceTo(At(6_999_999));
        var producing = farm.State;
        var due = farm.Clock.AdvanceTo(AtSeconds(7));
        var done = farm.State;
        var completion = evidence.Drain();
        var after = farm.Clock.AdvanceTo(AtSeconds(60));

        await Assert.That(start.IsCommitted).IsTrue();
        await Assert.That((started.Ingredients, started.Products, started.Busy)).IsEqualTo((7, 0, true));
        await Assert.That(farm.StagedDue).IsEqualTo(AtSeconds(7));
        await Assert.That((early.Dispatched, producing.Products, due.Dispatched, after.Dispatched)).IsEqualTo((0, 0, 1, 0));
        await Assert.That((done.Ingredients, done.Products, done.Busy)).IsEqualTo((7, 1, false));

        // One commit holds the scheduled request and the gameplay change, with one stamp.
        var scheduled = records.Where(r => r.Kind == MutationKind.RequestScheduled).ToArray();
        await Assert.That(records.Select(r => (r.CommitId, r.At, r.Correlation, r.Origin)).Distinct().Single())
            .IsEqualTo((start.CommitId, AtSeconds(2), 77L, "start"));
        await Assert.That(scheduled.All(r => r.Request == started.Completion && r.Store == farm.Completions)).IsTrue();
        await Assert.That(scheduled.Single(r => r.Field!.Name == "Due").After<SimulationInstant>()).IsEqualTo(AtSeconds(7));
        await Assert.That(scheduled.Single(r => r.Field!.Name == "Args").After<EntityId>()).IsEqualTo(farm.Id);
        await Assert.That(records.Any(r => r.Store == farm.Workshops && r.Field!.Name == "Ingredients")).IsTrue();

        var outcome = completion.Single(r => r.Kind == MutationKind.RequestCompleted);
        await Assert.That((outcome.Request, outcome.At, outcome.Origin, outcome.Correlation)).IsEqualTo((started.Completion, AtSeconds(7), "complete", 77L));
        await Assert.That(farm.Clock.Storage(farm.Completions).Pending).IsEqualTo(0);
    }

    [Test]
    [Arguments("rejected")]
    [Arguments("invariant")]
    public async Task ARefusedStartLeavesNeitherStateNorRequestNorEvidence(string how)
    {
        var farm = new Farm();
        using var evidence = farm.World.Subscribe(new MutationFilter { Outcomes = true });

        var result = farm.Clock.Execute(farm.Start, how == "rejected" ? (true, 0) : (false, -1));
        var state = farm.State;
        var records = evidence.Drain();
        var run = farm.Clock.AdvanceTo(AtSeconds(30));

        await Assert.That(result.Status).IsEqualTo(CommitStatus.Rejected);
        await Assert.That((state.Ingredients, state.Busy, state.Completion.IsNone)).IsEqualTo((10, false, true));
        await Assert.That(records.Single().Kind).IsEqualTo(MutationKind.Rejected);
        await Assert.That((run.Dispatched, farm.Clock.Storage(farm.Completions).Pending)).IsEqualTo((0, 0));
    }

    [Test]
    [Arguments("cancel", "reject")]
    [Arguments("cancel", "throw")]
    [Arguments("reschedule", "reject")]
    [Arguments("reschedule", "throw")]
    public async Task ARolledBackCancelOrRescheduleKeepsTheRequestAsItWas(string change, string ending)
    {
        var farm = new Farm();
        farm.Clock.Execute(farm.Start, (false, 0));
        var handle = farm.State.Completion;
        farm.Clock.Schedule(farm.Completions, AtSeconds(5), farm.Id);
        using var evidence = farm.World.Subscribe(new MutationFilter());
        var alter = Operation.Define<Unit, CommitResult>("alter", AccessSet.Of(Access.Structure(farm.Completions)), (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                var queue = scope.Write(farm.Completions);
                var changed = change == "cancel" ? queue.Cancel(handle) : queue.Reschedule(handle, AtSeconds(1), order: -5);
                var visible = queue.TryGet(handle, out var staged);
                if (!changed || visible != (change == "reschedule") || (visible && staged.Request.Due != AtSeconds(1)))
                {
                    throw new InvalidOperationException("The scope does not read its own writes.");
                }

                return ending == "throw" ? throw new InvalidDataException("abort") : Decision.Reject("no");
            }));

        try
        {
            farm.Clock.Execute(alter, default);
        }
        catch (InvalidDataException)
        {
        }

        var found = farm.Clock.TryGet(farm.Completions, handle, out var request);

        await Assert.That(found).IsTrue();
        await Assert.That((request.Request.Due, request.Request.Order, request.IsDispatched)).IsEqualTo((AtSeconds(5), 0, false));
        await Assert.That(evidence.Count).IsEqualTo(0);
        await Assert.That(farm.Clock.AdvanceTo(At(4_999_999)).Dispatched).IsEqualTo(0);
    }

    [Test]
    public async Task CancellingAndReschedulingPreventTheOldExecutionAndStaleHandlesStayDead()
    {
        var farm = new Farm();
        farm.Clock.Execute(farm.Start, (false, 0));
        var first = farm.State.Completion;
        using var evidence = farm.World.Subscribe(new MutationFilter { Stores = [farm.Completions] });

        var moved = farm.Clock.Reschedule(farm.Completions, first, AtSeconds(8));
        var same = farm.Clock.Reschedule(farm.Completions, first, AtSeconds(8));
        var rescheduled = evidence.Drain();
        var atOld = farm.Clock.AdvanceTo(AtSeconds(5)).Dispatched;
        var cancelled = farm.Clock.Cancel(farm.Completions, first);
        var cancellation = evidence.Drain();
        var second = farm.Clock.Schedule(farm.Completions, AtSeconds(8), farm.Id);
        var stale = (farm.Clock.Cancel(farm.Completions, first), farm.Clock.Reschedule(farm.Completions, first, AtSeconds(9)), farm.Clock.TryGet(farm.Completions, first, out _));
        var atNew = farm.Clock.AdvanceTo(AtSeconds(8)).Dispatched;
        var finished = farm.Clock.Cancel(farm.Completions, second);

        await Assert.That((moved, same, atOld, cancelled, atNew, finished)).IsEqualTo((true, true, 0, true, 1, false));
        await Assert.That(stale).IsEqualTo((false, false, false));
        await Assert.That(second).IsNotEqualTo(first);
        await Assert.That(rescheduled.Single().Kind).IsEqualTo(MutationKind.RequestRescheduled);
        await Assert.That((rescheduled[0].Before<SimulationInstant>(), rescheduled[0].After<SimulationInstant>())).IsEqualTo((AtSeconds(5), AtSeconds(8)));
        await Assert.That(cancellation.All(r => r.Kind == MutationKind.RequestCancelled && r.Request == first)).IsTrue();
        await Assert.That(farm.Clock.Storage(farm.Completions).Slots).IsEqualTo(1);
    }

    [Test]
    public async Task CreateAndCancelInOneScopeIsNoChangeAndTheHandleNeverReturns()
    {
        var farm = new Farm();
        using var evidence = farm.World.Subscribe(new MutationFilter { Outcomes = true });
        var handles = new List<RequestHandle>();
        var operation = Operation.Define<bool, CommitResult>("churn", AccessSet.Of(Access.Structure(farm.Completions)), (context, reject) =>
            context.Atomic(reject, (scope, refuse) =>
            {
                var queue = scope.Write(farm.Completions);
                var handle = queue.ScheduleAfter(Seconds(1), farm.Id);
                handles.Add(handle);
                if (!refuse)
                {
                    queue.Cancel(handle);
                }

                return refuse ? Decision.Reject("no") : Decision.Commit;
            }));

        var nothing = farm.Clock.Execute(operation, false);
        var rejected = farm.Clock.Execute(operation, true);
        var kept = farm.Clock.Schedule(farm.Completions, AtSeconds(1), farm.Id);
        var dead = handles.Count(h => farm.Clock.TryGet(farm.Completions, h, out _));

        await Assert.That((nothing.Status, nothing.CommitId, rejected.Status)).IsEqualTo((CommitStatus.NoChange, 0L, CommitStatus.Rejected));
        await Assert.That(handles.Append(kept).Distinct().Count()).IsEqualTo(3);
        await Assert.That(dead).IsEqualTo(0);
        await Assert.That(evidence.Snapshot().Where(r => r.CommitId != 0).All(r => r.Request == kept)).IsTrue();
        await Assert.That(farm.Clock.Storage(farm.Completions)).IsEqualTo(new RequestStorage(1, 1, 16));
    }

    [Test]
    public async Task ForeignHandlesAndUndeclaredSchedulingFailAndPoisonTheScope()
    {
        var farm = new Farm();
        var other = new Farm();
        other.Clock.Execute(other.Start, (false, 0));
        var foreign = other.State.Completion;
        var attempts = new List<string>();
        CommitResult Try(AccessSet access, Action<SimContext> act) => farm.Clock.Execute(
            Operation.Define<Unit, CommitResult>("try", access, (context, _) => context.Atomic(0, (scope, _) =>
            {
                scope.Write(farm.Ledger).Set(new StockAddress(0, 0), 5);
                try
                {
                    act(scope);
                }
                catch (SimulationException exception)
                {
                    attempts.Add(exception.Code);
                }

                return Decision.Commit;
            })),
            default);
        var ledger = Access.Write(farm.Ledger);

        var results = new[]
        {
            Try(AccessSet.Of(ledger), s => s.Write(farm.Completions)),
            Try(AccessSet.Of(ledger), s => _ = s.Read(farm.Completions).Count),
            Try(AccessSet.Of(ledger, Access.Write(farm.Completions)), s => s.Write(farm.Completions).ScheduleAfter(Seconds(1), farm.Id)),
            Try(AccessSet.Of(ledger, Access.Structure(farm.Completions)), s => s.Write(farm.Completions).Cancel(foreign)),
        };

        await Assert.That(results.All(r => r.Status == CommitStatus.Rejected)).IsTrue();
        await Assert.That(attempts.SequenceEqual(["access.undeclared", "access.undeclared", "access.structure", "request.foreign"])).IsTrue();
        await Assert.That(Wait.CodeOf(() => AccessSet.Of(Access.Write(farm.Completions, new KeyRange(0, 1))))).IsEqualTo("access.keys");
        await Assert.That(Wait.CodeOf(() => other.Clock.Schedule(farm.Completions, AtSeconds(1), default))).IsEqualTo("world.mismatch");
        await Assert.That(farm.Clock.Storage(farm.Completions).Pending).IsEqualTo(0);
        await Assert.That(other.Clock.Storage(other.Completions).Pending).IsEqualTo(1);
    }

    [Test]
    public async Task InspectionWaitsForTheScopeAndSeesOnlyWhatItCommitted()
    {
        var farm = new Farm();
        using var scheduled = new ManualResetEventSlim();
        using var independent = new ManualResetEventSlim();
        var seen = -1;
        var write = Operation.Define<Unit, CommitResult>("write", AccessSet.Of(Access.Structure(farm.Completions)), (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                scope.Write(farm.Completions).ScheduleAfter(Seconds(1), farm.Id);
                scheduled.Set();
                Wait.For(independent);
                Wait.Until(() => farm.World.Admission.Waiting == 1);
                return Decision.Reject("never committed");
            }));
        var read = Operation.Define<Unit, int>("read", AccessSet.Of(Access.Read(farm.Completions)), (context, _) =>
            seen = context.Read(farm.Completions).Count);
        var unrelated = Operation.Define<Unit, Unit>("unrelated", AccessSet.Of(Access.Write(farm.Workshops)), (_, _) =>
        {
            Wait.For(scheduled);
            independent.Set();
            return default;
        });
        using var batch = new ExecutionBatch();
        batch.Add(write, default);
        batch.Add(read, default);
        batch.Add(unrelated, default);

        farm.Clock.Run(batch).ThrowIfFailed();

        await Assert.That(seen).IsEqualTo(0);
    }
}
