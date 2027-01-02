# Coordination claims (M069-F4/F5)

`Engine.Gameplay.Coordination.ClaimDomain<TPool>` records who has promised themselves how much of which pool. Claiming is voluntary and vetoes nothing: inventory, spatial and activity operations are unchanged, a non-claimant may use the real thing, and `Shortfall` then reports it. What to do about it is the game's decision.

```csharp
var fires = new ClaimDomain<EntityId>(world, coordinator, "fire-spots", AccessSet.Of(Access.Read(spots)),
    (context, fire) => context.Read(spots).TryGet(fire, out var n) ? PoolAvailability.Known(n) : PoolAvailability.Invalid);
```

One instance is one kind of claim; instances are independent. `exclusive: true` allows one claim of one per pool. Amounts are positive integers in whatever unit the pool is authored in. An `EntityId` pool is a live endpoint; a composite key (a place and a good) is a domain value whose remover calls `Invalidate` in the same scope.

Destroying an entity, by any path, removes in the same atomic scope the claims on it as an `EntityId` pool, with their scheduled expiries, and the scheduled expiries of the claims it held; a rollback keeps them all. The domain does this through `SimulationWorld.BeforeEntityRemoval`, and visits only the claims of that entity. A composite key naming a destroyed entity still needs `Invalidate`.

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

After a [load](persistence.md) claims, their counts and their scheduled expiries are what they were, so each claim expires or is released once; a load checks that the counts match the claims.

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

`Engine.Gameplay.Projections.ClaimBaseline<TPool>` holds what an evaluating actor knows (believed availability, others' claims, its own and what the replaced scope holds) and judges `TryReplace` per branch slice with the same `ClaimRules` as live admission. It reads nothing live; unlisted pools are unknown. Commitment validates again against live state.

`TryReduce` lets go of part of a claim (used stock) and is never refused.

## The settlement example

`DecisionWorld` composes all of it optionally: `DecisionOptions.Claims`, `Stoves`, `Collisions`, `Locomotion`, `PointTargets` (diagnostic). With claims a clone's plan claims the stock of its takes and a kitchen stove; a take redeems that part of the claim in its own scope; the cooking activity holds the stove. Survivors claim nothing and take what they see, so a shortfall can appear; zombies only perceive and move. `DecisionSettlement` is the matched layout used by `DecisionSettlementTests` and:

```
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- coordination [--out <path>]
```

It reads no journey quality from congestion, plans do not wait for claims, and a plan refused by admission is simply asked again later. The projection judges a replacement as net of what the replaced revision holds (`TryKnow(..., replaceable:)`), as live admission does: under shortfall the holdings may be kept or reduced, not grown.

Results of one run (8 clones, 3 survivors, 2 zombies, 150 s; counts repeat exactly, goods conserved in every case):

| Case | Meals | Plans accepted / refused / invalidated | Plans still active |
|---|---|---|---|
| free, passing | 11 | 16 / 0 / 0 | 0 |
| claims, passing | 11 | 14 / 0 / 0 | 0 |
| free, solid, direct | 5 | 95 / 0 / 84 | 6 |
| claims, solid, direct | 5 | 38 / 0 / 31 | 2 |
| claims, solid, sampling or searching | 11 | 14 / 0 / 0 | 0 |
| diagnostic: solid, one shared point | 1 | 151 / 0 / 140 | 10 |
| free, scarce | 5 | 25 / 0 / 1 | 0 |
| claims, scarce | 5 | 8 / 0 / 0 | 0 |
| claims, staged (4 evaluators), solid, searching | 11 | 14 / 9 / 0 | 0 |

100 clones over 600 s: free 207 meals in 19,060 evaluations, claims (4 stoves) 159 meals in 32,366. Plans hold a stove from commitment, including the walk there, which lowers its use; that is the authored policy, not an engine rule. Direct movement among solid actors blocks, fails after the 10 s tolerance and replans; that is expected of it.

Allocation over the whole run, decisions included: 160 to 460 bytes per movement period, no gen 0 collection. Churn (12 restocks of one world, 500 s each): 2.70 MB allocated per cycle once warm, retained heap 1.42 to 1.43 MB with no growth beyond the harness's own list, no claim left between cycles.

## Measurements

Windows 11, .NET 10, Release, shared host, BenchmarkDotNet short job (diagnostic), all 0 B warmed. Fan in is the number of other holders of the first pool.

| Fan in | `Claimed` | Replace 1 / 16 pools | Acquire with expiry and release |
|---|---|---|---|
| 1 | 0.2 us | 1.0 / 11 us | 1.1 us |
| 100 | 3 us | 2.3 / 11 us | 4 us |
| 500 | 12 us | 9 / 16 us | 14 us |
