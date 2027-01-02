using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

// Zombie Survival reference activity: building a barricade. Progress belongs to the site, so it survives
// every interruption. Illustrative policy: two work positions, a suspended builder keeps its position.

/// <summary>Domain state of one barricade under construction.</summary>
public readonly record struct BarricadeSite(int Required, int Progress, EntityId First, EntityId Second)
{
    public bool IsBuilt => Progress >= Required;
}

public readonly record struct WorkPosition(EntityId Site, EntityId Worker);

public readonly record struct BarricadeJob(EntityId Site, SimulationDuration StrikeTime, bool Built);

public static class ConstructionRejection
{
    public const string NoSite = "construction.no-site";
    public const string NoPosition = "construction.no-position";
    public const string NoClaim = "construction.no-claim";
}

public sealed class Construction
{
    public Construction(SimulationWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        Sites = world.RegisterComponent<BarricadeSite>("barricade-site");
        var write = AccessSet.Of(Access.Write(Sites));
        Claim = Composed.Atomic<WorkPosition>("construction.claim", write, ClaimBody);
        Release = Composed.Atomic<WorkPosition>("construction.release", write, ReleaseBody);
        Strike = Composed.Atomic<WorkPosition>("construction.strike", write, StrikeBody);
        IsBuilt = Operation.Define<EntityId, bool>(
            "construction.is-built",
            AccessSet.Of(Access.Read(Sites)),
            (context, site) => context.Read(Sites).TryGet(site, out var state) && state.IsBuilt);

        Definition = Activity.Define<BarricadeJob>("zombie.build-barricade", activity => activity
            .Holding(Claim, Position, Release, Position, held => held
                .Query(IsBuilt, static (_, job) => job.Site, static (job, built) => job with { Built = built })
                .While(static job => !job.Built, strike => strike
                    .Wait(static (_, job) => job.StrikeTime, cue: "barricade.strike")
                    .Command(Strike, Position)
                    .Query(IsBuilt, static (_, job) => job.Site, static (job, built) => job with { Built = built }))));

        static WorkPosition Position(EntityId actor, BarricadeJob job) => new(job.Site, actor);
    }

    public ComponentStore<BarricadeSite> Sites { get; }

    public Operation<WorkPosition, CommitResult> Claim { get; }

    public Operation<WorkPosition, CommitResult> Release { get; }

    public Operation<WorkPosition, CommitResult> Strike { get; }

    public Operation<EntityId, bool> IsBuilt { get; }

    public ActivityDefinition<BarricadeJob> Definition { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Sites);
    }

    private static bool Free(SimContext context, EntityId holder) => holder.IsNone || !context.IsAlive(holder);

    private Decision ClaimBody(SimContext context, WorkPosition position)
    {
        var sites = context.Write(Sites);
        if (!sites.TryGet(position.Site, out var site))
        {
            return Decision.Reject(ConstructionRejection.NoSite);
        }

        if (site.First == position.Worker || site.Second == position.Worker)
        {
            return Decision.Commit;
        }

        // A position held by a removed actor is free; a reused slot is a different generation.
        if (Free(context, site.First))
        {
            sites.Set(position.Site, site with { First = position.Worker });
        }
        else if (Free(context, site.Second))
        {
            sites.Set(position.Site, site with { Second = position.Worker });
        }
        else
        {
            return Decision.Reject(ConstructionRejection.NoPosition);
        }

        return Decision.Commit;
    }

    private Decision ReleaseBody(SimContext context, WorkPosition position)
    {
        var sites = context.Write(Sites);
        if (sites.TryGet(position.Site, out var site))
        {
            sites.Set(position.Site, site with
            {
                First = site.First == position.Worker ? default : site.First,
                Second = site.Second == position.Worker ? default : site.Second,
            });
        }

        return Decision.Commit;
    }

    private Decision StrikeBody(SimContext context, WorkPosition position)
    {
        var sites = context.Write(Sites);
        if (!sites.TryGet(position.Site, out var site))
        {
            return Decision.Reject(ConstructionRejection.NoSite);
        }

        // Somebody else may have finished it: nothing left to do is not a refusal.
        if (site.IsBuilt)
        {
            return Decision.Commit;
        }

        if (site.First != position.Worker && site.Second != position.Worker)
        {
            return Decision.Reject(ConstructionRejection.NoClaim);
        }

        sites.Set(position.Site, site with { Progress = site.Progress + 1 });
        return Decision.Commit;
    }
}
