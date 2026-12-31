using System.Runtime.InteropServices;
using Engine.Gameplay.Coordination;
using Engine.Simulation;

namespace Engine.Planning;

/// <summary>
/// What a plan revision promises besides its actions. Composed into a <see cref="PlanStore{TAction}"/>: the
/// commitment admits a new revision's obligations in the scope that publishes it, and every change after which a
/// revision is no longer intended retires what that revision still owns.
/// </summary>
public interface IPlanObligations<TAction>
    where TAction : unmanaged
{
    /// <summary>What both members read and write.</summary>
    AccessSet Access { get; }

    /// <summary>
    /// Admits what <paramref name="actions"/> need as revision <paramref name="revision"/>, net of what
    /// <paramref name="previous"/> holds, which it takes over. Returns a reason having written nothing.
    /// </summary>
    string? Admit(SimContext context, EntityId actor, long previous, long revision, ReadOnlySpan<TAction> actions);

    /// <summary>Drops what the revision still owns. Nothing left is no failure.</summary>
    string? Retire(SimContext context, EntityId actor, long revision);
}

/// <summary>What a revision's actions need of one claim domain.</summary>
public delegate void PlanRequirements<TAction, TPool>(
    SimContext context, EntityId actor, ReadOnlySpan<TAction> actions, List<ClaimProposal<TPool>> into)
    where TAction : unmanaged
    where TPool : unmanaged, IEquatable<TPool>;

/// <summary>Plan obligations that are claims of one domain, owned by the revision.</summary>
public sealed class PlanClaims<TAction, TPool> : IPlanObligations<TAction>
    where TAction : unmanaged
    where TPool : unmanaged, IEquatable<TPool>
{
    private readonly ClaimDomain<TPool> _claims;
    private readonly PlanRequirements<TAction, TPool> _requirements;

    // Only used while writing, under the domain's exclusive access.
    private readonly List<ClaimProposal<TPool>> _wanted = [];

    /// <param name="plan">Tells apart the plan stores that claim of one domain.</param>
    /// <param name="reads">What <paramref name="requirements"/> reads.</param>
    public PlanClaims(
        ClaimDomain<TPool> claims, long plan, PlanRequirements<TAction, TPool> requirements, AccessSet? reads = null)
    {
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(requirements);
        _claims = claims;
        _requirements = requirements;
        Plan = plan;
        Access = reads is null ? claims.WriteAccess : AccessSet.Union(claims.WriteAccess, reads);
    }

    public long Plan { get; }

    public AccessSet Access { get; }

    /// <summary>The owner of a revision's claims, for queries and for adoption by an activity.</summary>
    public ClaimOwner Owner(long revision) => ClaimOwner.Plan(Plan, revision);

    public string? Admit(SimContext context, EntityId actor, long previous, long revision, ReadOnlySpan<TAction> actions)
    {
        _wanted.Clear();
        _requirements(context, actor, actions, _wanted);
        return _claims.Replace(
            context, new ClaimScope(actor, Owner(revision)), CollectionsMarshal.AsSpan(_wanted), superseding: Owner(previous));
    }

    public string? Retire(SimContext context, EntityId actor, long revision) =>
        _claims.Replace(context, new ClaimScope(actor, Owner(revision)), default);
}
