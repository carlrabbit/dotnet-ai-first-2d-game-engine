using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Simulation;

namespace Engine.Gameplay.Coordination;

/// <summary>
/// Which of an actor's undertakings a claim belongs to, named by the game: a plan revision, an activity run or
/// anything else with a stable identity. Claims of different owners of one actor stay independent.
/// </summary>
public readonly record struct ClaimOwner(int Kind, long Key, long Revision = 0)
{
    /// <summary>Kinds below this are the engine's; a game numbers its own from here.</summary>
    public const int FirstGameKind = 16;

    private const int PlanKind = 1;
    private const int AdoptedKind = 2;

    /// <summary>One published revision of the plan kept under <paramref name="store"/>.</summary>
    public static ClaimOwner Plan(long store, long revision) => new(PlanKind, store, revision);

    /// <summary>
    /// Who holds a claim adopted from <paramref name="source"/>. It follows from the source token alone, so an
    /// obligation can name it before the adoption happens.
    /// </summary>
    public static ClaimOwner Adopted<TPool>(ClaimToken<TPool> source)
        where TPool : unmanaged, IEquatable<TPool> => new(AdoptedKind, source.Number, source.Domain);
}

/// <summary>A claim an activity takes over: the token and the owner the caller expects it to have.</summary>
public readonly record struct ClaimAdoption<TPool>(ClaimToken<TPool> Token, ClaimOwner From)
    where TPool : unmanaged, IEquatable<TPool>;

/// <summary>The one admission arithmetic of claims, for live and detached state alike.</summary>
public static class ClaimRules
{
    /// <summary>
    /// Whether an owner may go from holding <paramref name="had"/> to <paramref name="next"/> of a pool that others
    /// hold <paramref name="others"/> of. Not growing always passes, on a pool that exists.
    /// </summary>
    public static string? Judge(PoolAvailability available, bool exclusive, long others, long had, long next)
    {
        if (next < 0 || (exclusive && next > 1))
        {
            return ClaimRejection.Amount;
        }

        if (next <= had)
        {
            return next > 0 && available.Status == PoolStatus.Invalid ? ClaimRejection.InvalidPool : null;
        }

        return available.Status switch
        {
            PoolStatus.Invalid => ClaimRejection.InvalidPool,
            PoolStatus.Unknown => ClaimRejection.UnknownAvailability,
            _ when exclusive && others > 0 => ClaimRejection.Refused,
            _ when next > available.Amount || others > available.Amount - next => ClaimRejection.Refused,
            _ => null,
        };
    }
}

/// <summary>What a replacement replaces: every claim of one owner of one actor.</summary>
public readonly record struct ClaimScope(EntityId Actor, ClaimOwner Owner);

/// <summary>A wanted quantity of one pool. <see cref="Until"/> left default does not expire.</summary>
public readonly record struct ClaimProposal<TPool>(TPool Pool, long Amount, SimulationInstant Until = default)
    where TPool : unmanaged, IEquatable<TPool>;

/// <summary>
/// The exact identity of one claim. A number is never given twice to one actor, and a renewal or transfer gives a
/// new one, so an old token never releases a later claim.
/// </summary>
public readonly record struct ClaimToken<TPool>(EntityId Actor, TPool Pool, long Number, int Domain)
    where TPool : unmanaged, IEquatable<TPool>;

/// <summary>One claim as it is kept. It counts while <see cref="IsActive"/>.</summary>
public readonly record struct Claim<TPool>(
    TPool Pool, ClaimOwner Owner, long Number, long Amount, SimulationInstant Until, RequestHandle Expiry)
    where TPool : unmanaged, IEquatable<TPool>
{
    public bool IsActive(SimulationInstant now) => Until == default || now < Until;
}

/// <summary>The relationship value of an actor that holds claims of a pool.</summary>
public readonly record struct ClaimMember(int Claims);

/// <summary>A scheduled end of one claim.</summary>
public readonly record struct ClaimExpiry<TPool>(ClaimToken<TPool> Token)
    where TPool : unmanaged, IEquatable<TPool>;

public enum PoolStatus : byte
{
    /// <summary>No such pool now.</summary>
    Invalid,

    /// <summary>The pool exists, what it has is not known to whoever asks.</summary>
    Unknown,

    Known,
}

public readonly record struct PoolAvailability(PoolStatus Status, long Amount)
{
    public static PoolAvailability Invalid => default;

    public static PoolAvailability Unknown => new(PoolStatus.Unknown, 0);

    public static PoolAvailability Known(long amount) => new(PoolStatus.Known, amount);
}

/// <summary>How much of a pool there is now, in the pool's own units. Read only.</summary>
public delegate PoolAvailability ClaimAvailability<in TPool>(SimContext context, TPool pool);

public static class ClaimRejection
{
    public const string InvalidPool = "claim.invalid-pool";
    public const string UnknownAvailability = "claim.unknown-availability";
    public const string Refused = "claim.refused";
    public const string Stale = "claim.stale";
    public const string Amount = "claim.amount";
}

/// <summary>
/// One game authored kind of claim: who has promised themselves how much of which pool. Claiming is voluntary: it
/// moves nothing and keeps nobody from using the real thing. An increase is admitted only when the active claims
/// of everybody else plus this one fit what the pool has; reductions and releases always pass.
/// <para>
/// An admitting method either writes everything or returns a <see cref="ClaimRejection"/> having written nothing,
/// and needs an atomic scope, so it composes with whatever else that scope does.
/// </para>
/// </summary>
public sealed class ClaimDomain<TPool>
    where TPool : unmanaged, IEquatable<TPool>
{
    private readonly ClaimAvailability<TPool> _availability;
    private readonly RequestQueue<ClaimExpiry<TPool>> _expiries;
    private readonly ComponentStore<long> _numbers;

    // Used only by writing methods, which hold the domain's stores exclusively.
    private readonly List<Claim<TPool>> _claims = [];
    private readonly List<ClaimProposal<TPool>> _wanted = [];
    private readonly List<(EntityId Actor, TPool Pool)> _gathered = [];

    /// <param name="reads">What <paramref name="availability"/> reads.</param>
    /// <param name="exclusive">A pool has at most one claim, of quantity one, whatever it has.</param>
    public ClaimDomain(
        SimulationWorld world, SimulationCoordinator coordinator, string name, AccessSet reads,
        ClaimAvailability<TPool> availability, bool exclusive = false)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(availability);
        _availability = availability;
        Name = name;
        Exclusive = exclusive;
        Claims = world.RegisterSequence<Claim<TPool>>($"{name}.claims");
        Members = world.RegisterRelationship<EntityId, TPool, ClaimMember>(
            $"{name}.members", EndpointPolicy.Live, typeof(TPool) == typeof(EntityId) ? EndpointPolicy.Live : EndpointPolicy.Domain);
        _numbers = world.RegisterComponent<long>($"{name}.numbers");
        _expiries = coordinator.RegisterRequests<ClaimExpiry<TPool>>($"{name}.expiry");
        // Stable across runs: tokens are state.
        Id = unchecked((int)name.Aggregate(2166136261u, static (hash, c) => (hash ^ c) * 16777619u));

        ReadAccess = AccessSet.Union(AccessSet.Of(Access.Read(Claims), Access.Read(Members)), reads);
        WriteAccess = AccessSet.Union(
            AccessSet.Of(Access.Structure(Claims), Access.Structure(Members), Access.Structure(_numbers), Access.Structure(_expiries)),
            reads);

        Acquire = Composed.Atomic<(ClaimScope Scope, ClaimProposal<TPool> Claim)>($"{name}.acquire", WriteAccess, (context, args) =>
            Decide(TryAcquire(context, args.Scope, args.Claim, out _)));
        Release = Composed.Atomic<ClaimToken<TPool>>($"{name}.release", WriteAccess, (context, token) =>
        {
            TryRelease(context, token);
            return Decision.Commit;
        });
        ReleaseScope = Composed.Atomic<ClaimScope>($"{name}.release-scope", WriteAccess, (context, scope) =>
        {
            Replace(context, scope, default);
            return Decision.Commit;
        });
        Invalidate = Composed.Atomic<TPool>($"{name}.invalidate", WriteAccess, (context, pool) =>
        {
            Remove(context, pool);
            return Decision.Commit;
        });
        Adopt = Composed.Atomic<ClaimAdoption<TPool>>($"{name}.adopt", WriteAccess, (context, adoption) =>
            Decide(TryAdopt(context, adoption, out _)));
        var expire = Composed.Atomic<ClaimExpiry<TPool>>($"{name}.expire", WriteAccess, (context, expiry) =>
        {
            if (TryGet(context, expiry.Token, out var claim) && !claim.IsActive(context.Now))
            {
                TryRelease(context, expiry.Token);
            }

            return Decision.Commit;
        });
        coordinator.Handle(_expiries, expire);
        world.BeforeEntityRemoval(Removing);
    }

    // Destruction ends what it was promised from and what it promised: no claim outlives either.
    private void Removing(SimContext context, EntityId id)
    {
        if (typeof(TPool) == typeof(EntityId))
        {
            var pool = Unsafe.As<EntityId, TPool>(ref id);
            var holders = context.Read(Members).To(pool).GetEnumerator();
            if (holders.MoveNext())
            {
                Remove(context, pool);
            }
        }

        // The sequence and memberships of an actor go with it; its scheduled ends would otherwise wait until due.
        var claims = context.Read(Claims);
        for (var i = 0; claims.Has(id) && claims.TryGet(id, i, out var claim); i++)
        {
            if (!claim.Expiry.IsNone)
            {
                context.Write(_expiries).Cancel(claim.Expiry);
            }
        }
    }

    public string Name { get; }

    public bool Exclusive { get; }

    /// <summary>Declares the claims, their index and numbering and their scheduled ends.</summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Claims);
        save.Saved(Members);
        save.Saved(_numbers);
        save.Saved(_expiries);
        save.Check(Miscounted);
    }

    // The index says how many claims each actor holds of each pool.
    private IEnumerable<string> Miscounted(SimContext context)
    {
        var findings = new List<string>();
        var claims = context.Read(Claims);
        foreach (var member in context.Read(Members))
        {
            var count = 0;
            for (var i = 0; claims.Has(member.Source) && claims.TryGet(member.Source, i, out var claim); i++)
            {
                count += claim.Pool.Equals(member.Target) ? 1 : 0;
            }

            if (count != member.Value.Claims)
            {
                findings.Add($"{Name}: {member.Source} is counted with {member.Value.Claims} claims of a pool and holds {count}.");
            }
        }

        return findings;
    }

    /// <summary>What tells this domain's tokens from another's.</summary>
    public int Id { get; }

    public SequenceStore<Claim<TPool>> Claims { get; }

    internal RequestQueue<ClaimExpiry<TPool>> Expiries => _expiries;

    public RelationshipStore<EntityId, TPool, ClaimMember> Members { get; }

    public AccessSet ReadAccess { get; }

    public AccessSet WriteAccess { get; }

    public Operation<(ClaimScope Scope, ClaimProposal<TPool> Claim), CommitResult> Acquire { get; }

    public Operation<ClaimToken<TPool>, CommitResult> Release { get; }

    public Operation<ClaimScope, CommitResult> ReleaseScope { get; }

    /// <summary>
    /// An activity's <c>Holding</c> acquire for a claim it already has under another owner. The release for the
    /// same obligation is <see cref="ReleaseScope"/> of <see cref="ClaimOwner.Adopted{TPool}"/>.
    /// </summary>
    public Operation<ClaimAdoption<TPool>, CommitResult> Adopt { get; }

    /// <summary>
    /// Drops every claim of a pool. Destroying an entity pool does this by itself; call it in the scope that removes a
    /// composite pool.
    /// </summary>
    public Operation<TPool, CommitResult> Invalidate { get; }

    public PoolAvailability Availability(SimContext context, TPool pool) =>
        typeof(TPool) == typeof(EntityId) && !context.IsAlive(Unsafe.As<TPool, EntityId>(ref pool))
            ? PoolAvailability.Invalid
            : _availability(context, pool);

    /// <summary>The active claims of a pool, all of them or all but one actor owner's.</summary>
    public long Claimed(SimContext context, TPool pool, ClaimScope? except = null)
    {
        var total = 0L;
        var claims = context.Read(Claims);
        foreach (var member in context.Read(Members).To(pool))
        {
            var actor = member.Source;
            for (var i = 0; claims.TryGet(actor, i, out var claim); i++)
            {
                if (claim.Pool.Equals(pool) && claim.IsActive(context.Now) &&
                    !(except is { } scope && scope.Actor == actor && scope.Owner == claim.Owner))
                {
                    total = checked(total + claim.Amount);
                }
            }
        }

        return total;
    }

    /// <summary>The active claims an actor has on a pool, of one owner or of any.</summary>
    public long Held(SimContext context, EntityId actor, TPool pool, ClaimOwner? owner = null)
    {
        var total = 0L;
        if (!context.IsAlive(actor) || !context.Read(Members).Contains(actor, pool))
        {
            return total;
        }

        var claims = context.Read(Claims);
        for (var i = 0; claims.TryGet(actor, i, out var claim); i++)
        {
            if (claim.Pool.Equals(pool) && claim.IsActive(context.Now) && (owner is null || claim.Owner == owner))
            {
                total = checked(total + claim.Amount);
            }
        }

        return total;
    }

    /// <summary>By how much the active claims exceed what the pool has; null when that is not known.</summary>
    public long? Shortfall(SimContext context, TPool pool) =>
        Availability(context, pool) is { Status: PoolStatus.Known } available
            ? Math.Max(0, Claimed(context, pool) - available.Amount)
            : null;

    /// <summary>The claim a token names, also an expired one that is not removed yet.</summary>
    public bool TryGet(SimContext context, ClaimToken<TPool> token, out Claim<TPool> claim)
    {
        claim = default;
        if (token.Domain != Id || !context.IsAlive(token.Actor) || !context.Read(Members).Contains(token.Actor, token.Pool))
        {
            return false;
        }

        var claims = context.Read(Claims);
        for (var i = 0; claims.TryGet(token.Actor, i, out claim); i++)
        {
            if (claim.Number == token.Number && claim.Pool.Equals(token.Pool))
            {
                return true;
            }
        }

        claim = default;
        return false;
    }

    public ClaimToken<TPool> Token(EntityId actor, in Claim<TPool> claim) => new(actor, claim.Pool, claim.Number, Id);

    /// <summary>Adds a claim beside whatever the owner already has.</summary>
    public string? TryAcquire(SimContext context, ClaimScope scope, ClaimProposal<TPool> wanted, out ClaimToken<TPool> token)
    {
        token = default;
        RequireScope(context);
        if (wanted.Amount <= 0 || (Exclusive && wanted.Amount != 1) || (wanted.Until != default && wanted.Until <= context.Now))
        {
            return ClaimRejection.Amount;
        }

        if (ClaimRules.Judge(Availability(context, wanted.Pool), Exclusive, Claimed(context, wanted.Pool), 0, wanted.Amount) is { } refusal)
        {
            return refusal;
        }

        Load(context, scope.Actor);
        token = Add(context, scope, wanted);
        Store(context, scope.Actor);
        return null;
    }

    /// <summary>
    /// Makes the owner's claims exactly <paramref name="proposals"/>, taken together per pool; an empty list
    /// releases them. Judged as a whole: a pool whose total does not grow passes even under shortage, any growth
    /// needs what everybody else claims plus the new total to fit. <paramref name="tokens"/>, when long enough,
    /// receives the new claims' tokens in the order of the pools' first mention.
    /// <paramref name="superseding"/> names a second owner of the same actor whose claims are replaced too, as
    /// when one plan revision follows another.
    /// </summary>
    public string? Replace(
        SimContext context, ClaimScope scope, ReadOnlySpan<ClaimProposal<TPool>> proposals, Span<ClaimToken<TPool>> tokens = default,
        ClaimOwner? superseding = null)
    {
        RequireScope(context);
        _wanted.Clear();
        foreach (var proposal in proposals)
        {
            if (proposal.Amount < 0 || (proposal.Until != default && proposal.Until <= context.Now))
            {
                return ClaimRejection.Amount;
            }

            if (proposal.Amount == 0)
            {
                continue;
            }

            var at = 0;
            while (at < _wanted.Count && !_wanted[at].Pool.Equals(proposal.Pool))
            {
                at++;
            }

            if (at == _wanted.Count)
            {
                _wanted.Add(proposal);
                continue;
            }

            // One pool once: the amounts add, the earliest end holds.
            var kept = _wanted[at];
            if (long.MaxValue - kept.Amount < proposal.Amount)
            {
                return ClaimRejection.Amount;
            }

            var until = kept.Until == default || (proposal.Until != default && proposal.Until < kept.Until) ? proposal.Until : kept.Until;
            _wanted[at] = new(kept.Pool, kept.Amount + proposal.Amount, until);
        }

        var former = superseding == scope.Owner ? null : superseding;
        foreach (var wanted in _wanted)
        {
            var had = Held(context, scope.Actor, wanted.Pool, scope.Owner);
            var others = Claimed(context, wanted.Pool, scope);
            if (former is { } old)
            {
                var before = Held(context, scope.Actor, wanted.Pool, old);
                (had, others) = (checked(had + before), others - before);
            }

            if (ClaimRules.Judge(Availability(context, wanted.Pool), Exclusive, others, had, wanted.Amount) is { } refusal)
            {
                return refusal;
            }
        }

        if (!context.IsAlive(scope.Actor))
        {
            return _wanted.Count == 0 ? null : ClaimRejection.Stale;
        }

        Load(context, scope.Actor);
        var changed = false;
        for (var i = _claims.Count - 1; i >= 0; i--)
        {
            if (_claims[i].Owner == scope.Owner || _claims[i].Owner == former)
            {
                Drop(context, scope.Actor, i);
                changed = true;
            }
        }

        for (var i = 0; i < _wanted.Count; i++)
        {
            var token = Add(context, scope, _wanted[i]);
            if (i < tokens.Length)
            {
                tokens[i] = token;
            }

            changed = true;
        }

        if (changed)
        {
            Store(context, scope.Actor);
        }

        return null;
    }

    /// <summary>Releases exactly the claim the token names; false, without effect, when it is gone.</summary>
    public bool TryRelease(SimContext context, ClaimToken<TPool> token)
    {
        RequireScope(context);
        if (!TryGet(context, token, out _))
        {
            return false;
        }

        Load(context, token.Actor);
        var at = IndexOf(token.Number);
        Drop(context, token.Actor, at);
        Store(context, token.Actor);
        return true;
    }

    /// <summary>
    /// Lets go of part of a claim, as when part of what was promised has been used; the whole of it, when
    /// <paramref name="amount"/> reaches it. Never refused; false for a stale token or no amount.
    /// </summary>
    public bool TryReduce(SimContext context, ClaimToken<TPool> token, long amount)
    {
        RequireScope(context);
        if (amount <= 0 || !TryGet(context, token, out var claim))
        {
            return false;
        }

        if (amount >= claim.Amount)
        {
            return TryRelease(context, token);
        }

        Load(context, token.Actor);
        _claims[IndexOf(token.Number)] = claim with { Amount = claim.Amount - amount };
        Store(context, token.Actor);
        return true;
    }

    /// <summary>The token of what an owner holds of a pool, if it holds any.</summary>
    public bool TryFind(SimContext context, EntityId actor, TPool pool, ClaimOwner owner, out ClaimToken<TPool> token)
    {
        var claims = context.Read(Claims);
        for (var i = 0; claims.Has(actor) && claims.TryGet(actor, i, out var claim); i++)
        {
            if (claim.Owner == owner && claim.Pool.Equals(pool) && claim.IsActive(context.Now))
            {
                token = Token(actor, claim);
                return true;
            }
        }

        token = default;
        return false;
    }

    /// <summary>Gives an active claim a new end. Amount and owner stay; nothing is admitted again.</summary>
    public string? Renew(SimContext context, ClaimToken<TPool> token, SimulationInstant until, out ClaimToken<TPool> renewed) =>
        until != default && until <= context.Now
            ? Failed(out renewed, ClaimRejection.Amount)
            : Reissue(context, token, null, until, out renewed);

    /// <summary>Gives an active claim to another owner of the same actor. Amount and end stay.</summary>
    public string? Transfer(SimContext context, ClaimToken<TPool> token, ClaimOwner owner, out ClaimToken<TPool> transferred) =>
        Reissue(context, token, owner, null, out transferred);

    /// <summary>
    /// Moves a claim from the expected owner to the owner <see cref="ClaimOwner.Adopted{TPool}"/> names for it.
    /// </summary>
    public string? TryAdopt(SimContext context, ClaimAdoption<TPool> adoption, out ClaimToken<TPool> adopted)
    {
        adopted = default;
        return TryGet(context, adoption.Token, out var claim) && claim.Owner == adoption.From
            ? Transfer(context, adoption.Token, ClaimOwner.Adopted(adoption.Token), out adopted)
            : ClaimRejection.Stale;
    }

    private static string Failed(out ClaimToken<TPool> token, string reason)
    {
        token = default;
        return reason;
    }

    private static Decision Decide(string? refusal) => refusal is null ? Decision.Commit : Decision.Reject(refusal);

    private static void RequireScope(SimContext context)
    {
        if (!context.InAtomicScope)
        {
            throw new SimulationException("claim.scope", "Changing claims needs an atomic scope.");
        }
    }

    private string? Reissue(
        SimContext context, ClaimToken<TPool> token, ClaimOwner? owner, SimulationInstant? until, out ClaimToken<TPool> issued)
    {
        issued = default;
        RequireScope(context);
        if (!TryGet(context, token, out var claim) || !claim.IsActive(context.Now))
        {
            return ClaimRejection.Stale;
        }

        Load(context, token.Actor);
        Drop(context, token.Actor, IndexOf(token.Number));
        issued = Add(context, new ClaimScope(token.Actor, owner ?? claim.Owner), new(claim.Pool, claim.Amount, until ?? claim.Until));
        Store(context, token.Actor);
        return null;
    }

    /// <summary>Copies the actor's claims for change, leaving out those whose pool was destroyed under them.</summary>
    private void Load(SimContext context, EntityId actor)
    {
        _claims.Clear();
        var claims = context.Read(Claims);
        var members = context.Read(Members);
        for (var i = 0; claims.TryGet(actor, i, out var claim); i++)
        {
            if (members.Contains(actor, claim.Pool))
            {
                _claims.Add(claim);
            }
        }
    }

    private int IndexOf(long number)
    {
        var at = 0;
        while (_claims[at].Number != number)
        {
            at++;
        }

        return at;
    }

    private ClaimToken<TPool> Add(SimContext context, ClaimScope scope, in ClaimProposal<TPool> wanted)
    {
        var numbers = context.Write(_numbers);
        var number = (numbers.TryGet(scope.Actor, out var last) ? last : 0) + 1;
        if (number == 1)
        {
            numbers.Add(scope.Actor, number);
        }
        else
        {
            numbers.Set(scope.Actor, number);
        }

        var token = new ClaimToken<TPool>(scope.Actor, wanted.Pool, number, Id);
        var expiry = wanted.Until == default ? default : context.Write(_expiries).Schedule(wanted.Until, new ClaimExpiry<TPool>(token));
        _claims.Add(new(wanted.Pool, scope.Owner, number, wanted.Amount, wanted.Until, expiry));
        var members = context.Write(Members);
        if (members.TryGet(scope.Actor, wanted.Pool, out var member))
        {
            members.Set(scope.Actor, wanted.Pool, new(member.Claims + 1));
        }
        else
        {
            members.Add(scope.Actor, wanted.Pool, new(1));
        }

        return token;
    }

    private void Drop(SimContext context, EntityId actor, int at)
    {
        var claim = _claims[at];
        _claims.RemoveAt(at);
        if (!claim.Expiry.IsNone)
        {
            context.Write(_expiries).Cancel(claim.Expiry);
        }

        var members = context.Write(Members);
        if (members.TryGet(actor, claim.Pool, out var member))
        {
            if (member.Claims == 1)
            {
                members.Remove(actor, claim.Pool);
            }
            else
            {
                members.Set(actor, claim.Pool, new(member.Claims - 1));
            }
        }
    }

    private void Store(SimContext context, EntityId actor)
    {
        var claims = context.Write(Claims);
        if (!claims.Has(actor))
        {
            claims.Attach(actor, _claims.Count);
        }

        claims.Replace(actor, CollectionsMarshal.AsSpan(_claims));
    }

    private void Remove(SimContext context, TPool pool)
    {
        _gathered.Clear();
        foreach (var member in context.Read(Members).To(pool))
        {
            _gathered.Add((member.Source, pool));
        }

        foreach (var (actor, _) in _gathered)
        {
            Load(context, actor);
            for (var i = _claims.Count - 1; i >= 0; i--)
            {
                if (_claims[i].Pool.Equals(pool))
                {
                    Drop(context, actor, i);
                }
            }

            Store(context, actor);
        }
    }
}
