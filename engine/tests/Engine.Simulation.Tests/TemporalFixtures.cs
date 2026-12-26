namespace Engine.Simulation.Tests;

// Gameplay-shaped temporal fixtures: a farm workshop and small helpers. They are not engine subsystems.
internal readonly record struct Workshop(int Ingredients, int Products, bool Busy, RequestHandle Completion);

internal static class Time
{
    public static SimulationDuration Seconds(long seconds) => SimulationDuration.FromSeconds(seconds);

    public static SimulationDuration Ms(long milliseconds) => SimulationDuration.FromMilliseconds(milliseconds);

    public static SimulationInstant At(long microseconds) => new(microseconds);

    public static SimulationInstant AtSeconds(long seconds) => SimulationInstant.Zero + Seconds(seconds);

    public static SimulationInstant AtMs(long milliseconds) => SimulationInstant.Zero + Ms(milliseconds);
}

/// <summary>Starting production takes ingredients now and schedules the completion, in one atomic change.</summary>
internal sealed class Farm
{
    public Farm(int ingredients = 10)
    {
        Workshops = World.RegisterComponent<Workshop>("workshop");
        Ledger = World.RegisterStore("ledger", new LedgerLayout(1, 1), 0);
        Clock = World.Coordinate();
        Completions = Clock.RegisterRequests<EntityId>("completion");
        Id = Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(Workshops).Add(id, new Workshop(ingredients, 0, false, default));
            return id;
        });

        Complete = Operation.Define<EntityId, CommitResult>(
            "complete",
            AccessSet.Of(Access.Write(Workshops)),
            (context, id) =>
            {
                var workshops = context.Write(Workshops);
                var workshop = workshops.Get(id);
                workshops.Set(id, workshop with { Products = workshop.Products + 1, Busy = false, Completion = default });
                return default;
            });
        Clock.Handle(Completions, Complete);

        // The ledger entry is written after the request was scheduled, so its invariant can fail the whole start.
        Start = Operation.Define<(bool Refuse, int Debit), CommitResult>(
            "start",
            AccessSet.Of(Access.Write(Workshops), Access.Write(Ledger), Access.Structure(Completions)),
            (context, args) => context.Atomic(args, (scope, a) =>
            {
                var workshops = scope.Write(Workshops);
                var workshop = workshops.Get(Id);
                if (workshop.Busy || workshop.Ingredients < 3)
                {
                    return Decision.Reject("cannot start");
                }

                var queue = scope.Write(Completions);
                var handle = queue.ScheduleAfter(Time.Seconds(5), Id);
                StagedDue = queue.TryGet(handle, out var staged) ? staged.Request.Due : null;
                workshops.Set(Id, workshop with { Ingredients = workshop.Ingredients - 3, Busy = true, Completion = handle });
                scope.Write(Ledger).Set(new StockAddress(0, 0), a.Debit);
                return a.Refuse ? Decision.Reject("refused after scheduling") : Decision.Commit;
            }));
        Ledger.Require("no debt", static (in int value) => value >= 0);
    }

    public SimulationWorld World { get; } = new();

    public SimulationCoordinator Clock { get; }

    public ComponentStore<Workshop> Workshops { get; }

    public DenseStore<StockAddress, int> Ledger { get; }

    public RequestQueue<EntityId> Completions { get; }

    public Operation<EntityId, CommitResult> Complete { get; }

    public Operation<(bool Refuse, int Debit), CommitResult> Start { get; }

    public EntityId Id { get; }

    /// <summary>What the latest start saw of its own request before committing.</summary>
    public SimulationInstant? StagedDue { get; private set; }

    public Workshop State => Clock.Execute(
        Operation.Define<Unit, Workshop>("peek", AccessSet.Of(Access.Read(Workshops)), (context, _) => context.Read(Workshops).Get(Id)),
        default);
}
