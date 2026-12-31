# Coordination claims (M069-F4/F5)

`Engine.Gameplay.Coordination.ClaimDomain<TPool>` records who has promised themselves how much of which pool. Claiming is voluntary and vetoes nothing: inventory, spatial and activity operations are unchanged, a non-claimant may use the real thing, and `Shortfall` then reports it. What to do about it is the game's decision.

```csharp
var fires = new ClaimDomain<EntityId>(world, coordinator, "fire-spots", AccessSet.Of(Access.Read(spots)),
    (context, fire) => context.Read(spots).TryGet(fire, out var n) ? PoolAvailability.Known(n) : PoolAvailability.Invalid);
```

One instance is one kind of claim; instances are independent. `exclusive: true` allows one claim of one per pool. Amounts are positive integers in whatever unit the pool is authored in. An `EntityId` pool is a live endpoint; a composite key (a place and a good) is a domain value whose remover calls `Invalidate` in the same scope. A pool entity destroyed without it hides its claims, and they are dropped at the holder's next change.

## State and identity

Per actor, a sequence of contributions `(pool, owner, number, amount, until, expiry request)`; per actor and pool, one live relationship, which is the incoming index. Both change in one scope and roll back together. Actor destruction removes them. A `ClaimOwner` keeps undertakings apart: `Plan(store, revision)`, `Adopted(token)` or a game's own kind (16 and up). A `ClaimToken` names domain, actor generation, pool and a number never reused for that actor.

## Operations

| Operation | Admission |
|---|---|
| `TryAcquire` / `Acquire` | adds a contribution; all active claims plus it must fit |
| `Replace` | net, per pool, over one owner (and optionally a superseded one): an unchanged or smaller total always passes on an existing pool; growth needs known availability and `others + new <= available`. All pools or none |
| `TryRelease` / `Release`, `ReleaseScope`, `Invalidate` | never refused; a stale token releases nothing |
| `Renew`, `Transfer`, `Adopt` | same amount, no new admission, new token; an expired or stale one is `claim.stale` |

The methods need an atomic scope and return a `ClaimRejection` having written nothing; reject the scope with it. Operations are the same wrapped in one. Do not probe by expecting a refusal inside a larger scope: nested scopes have no savepoints.

A claim with `until` counts only while `Now < until`, whether or not its scheduled removal has run.

`Claimed`, `Held` and `Shortfall` walk the pool's holders: cost grows with fan in and contributions per holder. There is no cached aggregate. Writes claim the whole domain, so writers of one domain do not run in parallel.

## Plans and activities

```csharp
var spots = new PlanClaims<Errand, EntityId>(fires, plan: 1, (context, actor, actions, into) => { /* proposals */ });
var plans = new PlanStore<Errand>(world, "errands", spots);
```

`PlanCommitment` admits a new revision's claims, net of the previous revision's, in the scope that publishes it and starts or defers its first action; any later refusal restores both. `PlanStore` retires a revision's remaining claims on `Publish` over it, the last `Advance`, `Finish`, `Invalidate` and `Clear`. `Retain` and resumption keep them. A direct `Publish` retires but admits nothing.

An activity takes a plan's claim into its own `Holding`, so that it lives as long as the run and its cleanup:

```csharp
body.Holding(fires.Adopt, (actor, s) => new ClaimAdoption<EntityId>(s.Token, s.PlanOwner),
             fires.ReleaseScope, (actor, s) => new ClaimScope(actor, ClaimOwner.Adopted(s.Token)), held => ...)
```

The release is named by the source token, known before the adoption. A deferred plan holds its claims before its first run. Adoption happens when the activity first runs, not inside the commitment.

## Detached decisions

`Engine.Gameplay.Projections.ClaimBaseline<TPool>` holds what an evaluating actor knows (believed availability, others' claims, its own) and judges `TryReplace` per branch slice with the same `ClaimRules` as live admission. It reads nothing live; unlisted pools are unknown. Commitment validates again against live state.

## Measurements

Windows 11, .NET 10, Release, shared host, BenchmarkDotNet short job (diagnostic), all 0 B warmed. Fan in is the number of other holders of the first pool.

| Fan in | `Claimed` | Replace 1 / 16 pools | Acquire with expiry and release |
|---|---|---|---|
| 1 | 0.2 us | 1.0 / 11 us | 1.1 us |
| 100 | 3 us | 2.3 / 11 us | 4 us |
| 500 | 12 us | 9 / 16 us | 14 us |
