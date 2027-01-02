# Objectives and decision-making

Operative contract for `engine/` (M070; M069 claim and destination integration). The engine supplies mechanisms. A game owns its objectives (derived or persistent, individual or collective), what an actor knows, strategy, ranks and policies, cadence, interruption and execution. There is no objective lifecycle, utility model, planner clock, DSL or speculative world. Reactive actors need none of this.

Reference composition: `DecisionWorld` in `Engine.Gameplay.Examples` (settlement clones, survivors, zombies).

## Projects

| Project | References | Holds |
|---|---|---|
| `Engine.Search` | none | Candidate buffer, predicates and ranks, selection, branch workspace and leases, best-first and beam search, dependency traversal |
| `Engine.Planning` | Search, Gameplay, Simulation | `PlanStore`, `PlanCommitment` |

No existing project depends on either. Neither has a multimedia dependency.

## Gather, evaluate, commit

1. **Gather**, under read admission: copy what the actor knows (personal and shared, each with identity, age and unknown versus empty), own needs, plan identity and bounded route estimates into a detached view.
2. **Evaluate**: a pure function of that view. Search never receives a `SimContext`, a live view or live query scratch.
3. **Commit**, under write admission: revalidate actual prerequisites and change the world, one actor per atomic attempt.

A direct caller does all three in one operation. A staged caller uses separate producer and consumer operations and a `HandoffPipeline`. Do not wrap a cohort's commits in one atomic scope.

## Discovery

- `catalog.Identities` enumerates typed IDs without allocating.
- `DefinitionIndex<TDefinition, TKey>` maps one or many authored keys to IDs in authored order. A missing key is an empty span.
- Start from the unmet target, walk the output index and recipe inputs to the relevant goods, then search forward. `DependencyTraversal` supplies iterative dependency-first order with shared and cycle counts; a cycle on one branch proves nothing about feasibility.
- Bound what is gathered by known facts, and count facts, duplicates and overflows. The reference view holds 8 places, 32 stock entries and 32 opportunities, and asks for at most 8 routes.

## Projections

All refuse without changing their input, and distinguish unknown from zero.

| Projection | Use |
|---|---|
| `NeedProjector` | Capture, advance, evaluate, satisfy and change conditions on a detached need, with the calculations of the live need. Advancing moves the projection clock; rebasing happens only where the live need rebases. |
| `Reservoir` `TryTake` / `TryAccept` | Checked detached quantities. |
| `StockBaseline` | Bounded known holdings with sparse per-branch deltas; validates a whole transfer before exposing it. |
| `MassBaseline` | Bounded known ancestor chains; nets both legs by actual ancestor before checking `Carried`/`Limit`, sharing the live arithmetic. It does not project containment moves, destruction or new items. |
| `ClaimBaseline<TPool>` | Optional detached claim feasibility with known availability, others’ claims and holdings replaceable by the prior revision. Net replacement uses shared live admission arithmetic; an unlisted pool is unknown. See [coordination](coordination.md). |
| `MovementService.EstimateCoarse` / `EstimateRoute` | A `Journey` stating its basis. An unsupplied connection duration makes the time unknown. |

Estimates are conditional on unchanged assumptions. They neither authorize nor reserve anything.

## Branches and search

- A domain implements `ISearchDomain<TScalar, TAction, TScore, TKey>`: enumerate actions from a read-only state, apply each to a forked child, and report goal, rank, optional bound and optional exact key. An application is admitted, refused (not possible), overflowed (did not fit) or unknown (cannot be told). Anything but admission discards the child, so it cannot affect a sibling.
- Sparse per-branch data goes in `BranchSlices<T>`; a fork copies only the populated prefix. Handles die when the evaluation ends.
- `WorkspacePool<T>` holds one scratch object per concurrent evaluator and refuses when exhausted. It never grows.
- `Selection.TryBest` picks directly from a `CandidateBuffer<T>` without building a tree.
- `SearchEngine` runs best-first or beam over the same domain. `SearchCapacity` sizes storage; `SearchOptions` sets expansion, attempt and depth budgets, optional branch-and-bound, deduplication or authored dominance.
- An accepted goal ends its path unless the domain's `ContinuesPast` says something beyond it may be better; then it becomes the incumbent and is still expanded under the same budgets. `StopAtFirst` overrides this. The incumbent survives a depth cut, a full frontier or a beam eviction.
- `SearchResult` separates *found*, *complete* and *uncertain*. A budget, depth cut, beam eviction or lost key table makes it incomplete. An unknown successor, or the domain's `HasUnknowns` for facts missing from the gathered input, makes it uncertain. Only a `Conclusive` result (complete and not uncertain) proves optimality or infeasibility; a found plan is usable either way. The caller receives the action sequence in its own storage, or the required length.
- The domain decides which missing facts are relevant. The reference counts a relevant good at a known place with no belief, a way that could not be told, and gathered input that did not fit. It does not consider places nobody knows of. `Inconclusive` and `NoPlan` are counted separately.
- `SearchTrace` is optional caller-owned evidence (disabled, summary, detail) that reports truncation. Counters are always available.

## Sequences and plans

`SequenceStore<T>` is described in [simulation](simulation.md). `PlanStore<TAction>` keeps one action sequence and one `PlanHeader` per actor. Its stores are private; it offers reading, inspection, admission claims, `Prepare`, `Measure` and these mutations. Each names the stamp the caller saw and changes nothing when refused.

The header carries two numbers:

- `Revision` identifies the published action sequence. Only publication raises it; activity correlation and later commitment-scoped obligations use it.
- `Stamp` is the commitment stamp. Every change of the actor's plan raises it: publication, binding, progression, retention, completion, invalidation and clearing. No-ops, refusals and rolled-back scopes do not.

Both survive clearing while the actor lives (a reused entity index is a different actor), and overflow faults instead of wrapping.

| Status | Meaning | Allowed next |
|---|---|---|
| `None` | never had one, or cleared | publish |
| `Active` | being carried out; `Run` is zero while no activity carries the current action | advance, retain, finish, invalidate, clear, publish |
| `Retained` | still intended, idle | resume, finish, invalidate, clear, publish |
| `Completed` | finished, possibly early | clear, publish |
| `Invalidated` | withdrawn; actions kept for inspection | clear, publish |

Invalidating an invalidated or cleared plan, clearing a cleared one and retaining a retained one do nothing. `Cursor` counts the actions the plan has got past, so a plan finished early is `Completed` with a cursor below the count. Binding and resuming belong to the commitment.

## Commitment

`PlanCommitment<TAction>` takes a `Proposal` naming actor, the stamp seen while gathering (zero for no plan) and the actions. A proposal made before any later change of that plan is obsolete and has no effect, also at an unchanged revision and cursor. Outcomes are accepted, deferred, obsolete or refused; only accepted and deferred change anything. A new reconsideration request is not a withdrawal: a game that wants pending decisions dropped changes the plan (`Invalidate` on an active or retained one, `Clear` otherwise). An actor with no plan has nothing to withdraw.

The game implements `IPlanExecutor<TAction>`: `Validate`, `Start`, `Defer` and optionally `OnTerminal`. Route the activity group's lifecycle notices to `OnNotice`. Only the notice of the run bound to the current action reaches the policy; stale and repeated ones do nothing. Pending activation and notices are described in [activity execution](activity-execution.md).

`OnTerminal` sees the notice, header and action in the admitted scope and may read and write what the executor's `Access` names. The default advances on `Completed` and invalidates otherwise.

| Result | Effect |
|---|---|
| `Advance` | go past the action, validate and start the next |
| `Repeat` | validate and start a fresh run of the same action |
| `Finish` | complete the plan; the current action counts as past only if its run completed |
| `Retain` | keep it `Retained` until `Resume` or a replacement |
| `Invalidate` | withdraw it |

There is no separate reconsider result: a policy, or the game's notice handler, asks through `CoalescedRequests` and returns `Invalidate` (or `Retain` to keep the plan resumable). A run that ended in the instant it began is not repeated; the plan is retained, so no policy can loop within an instant. Retrying a failed action later is `Retain` followed by `Resume`. `Resume` takes the actor and stamp, validates and starts the current action, and leaves the plan retained when refused.

A policy that changes the plan itself supersedes its result. If the next start is refused, the whole attempt rolls back, including what the policy wrote, and the plan that made the attempt is then invalidated; an unrelated newer plan is left alone.

The reference policy repeats an eating action that did not satisfy while a meal is in hand, and finishes the plan once one does.

A validator sees authoritative state. It must not return facts the actor has not observed as privileged feedback.

## Cadence and staged work

Use `CoalescedRequests` for one outstanding reconsideration per actor and `HandoffPipeline` between evaluate and commit (both in [simulation](simulation.md)). The game chooses when to ask. The reference asks when idle, hungry, told to, or after a plan ends, at least 100 ms apart, and dispatches batches of 64.

No execution waits for an evaluator. The reference has one producer queue per evaluator, each claiming its own write access, so the coordinator admits at most that many producers together; one consumer then commits in dispatch order. A slot that offers nothing (fault or no lease) leaves its actor wanting for a later dispatch period, never the same instant. A result removes only the ask it read, so an ask made meanwhile is served later. Dispatch resumes after the last actor served. `DecisionOptions.Probe` injects slow or failing work for verification.

## Commands

From `engine/`:

```
dotnet test -c Release --project tests/Engine.Search.Tests/Engine.Search.Tests.csproj
dotnet test -c Release --project tests/Engine.Planning.Tests/Engine.Planning.Tests.csproj
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Decision*' --job short
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- decision [--out <path>]
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- decision plans [--out <path>]
```

## Measurements

Windows 11, .NET SDK 10.0.404, shared development machine. Times are diagnostic and varied by about 2x between runs.

BenchmarkDotNet short job:

| Case | Time | Allocated |
|---|---|---|
| Definition lookup, projection, selection | 198 ns | 0 |
| Gather and best-first | 131-258 us | 304 B |
| Gather and beam | 104-131 us | 304 B |
| Gather with nothing to do | 2.3 us | 0 |
| Sequence replace within capacity | 531 ns | 0 |
| Coalesced ask and cancel | 619 ns | 0 |
| Handoff publish and take | 217 ns | 0 |

The 304 B is the array `Consider` returns for inspection; ordinary direct and staged decisions do not call it.

`decision` command:

| Shape | Time per unit | Bytes per unit |
|---|---|---|
| Evaluate, 500 clones, best-first / beam / bounded | 433 / 147 / 92 us | 304 |
| First commit of 500 clones: direct one at a time / batched | 748 / 593 us | 4.5 / 4.9 KB |
| First commit, staged 1 / 4 evaluators | 443 / 397 us | 5.3 / 5.7 KB |

Recurring decide and act, after 20 warm-up rounds of 20 simulated seconds. A round makes every actor hungry; the unit is one plan step.

| Population | Evaluations measured | Plan steps | Time per step | Bytes per step |
|---|---|---|---|---|
| 500 clones, direct one at a time | 10,000 | 70,000 | 118 us | 0 |
| 500 clones, direct batched | 10,000 | 70,000 | 110 us | 0 |
| 500 clones, staged, 1 evaluator | 10,000 | 70,000 | 125 us | 0 |
| 500 clones, staged, 4 evaluators | 10,000 | 70,000 | 145 us | 0 |
| 100 clones and 1 expensive actor, staged 4 | 10,100 | 70,000 | 159 us | 0 |
| 100 survivors, direct | 10,000 | 26,400 | 52 us | 0 |

Reactive horde, 100 periods of 200 ms after 300 warm-up periods, with the prey moving: 1.0 / 10 / 26 ms per period and 0 B at 100 / 500 / 1000 zombies (2,000 / 10,000 / 20,000 redirects). Four evaluators are not faster here: each plan step is dominated by simulation, not evaluation.

Allocation seen with shorter warm-up (tens of bytes per staged step, up to a few hundred per reactive period) was pooled per-frame storage still growing: windowed measurement stayed at 0 once it had reached its size. Creation and first growth of activity, plan and movement storage cost the first-commit 4.5-6 KB per actor and are reused afterwards.

Fault run, 200 clones, 4 evaluators, 29 injected producer faults: 229 slots dispatched, 200 taken, 29 retried, 200 plans, no lease refusal, evaluator high water 4, no slot left leased.

Bounded best-first attempted 161,703 successors against 358,500 unbounded and 281,943 for beam (1,500 evaluations each).

Work and retention, 200 clones, 30 staged rounds: 6,000 plans, 42,000 steps, 84,000 lifecycle notices, 12,000 handoff takes with none discarded. Plan sequence storage stayed at 200 blocks and 64,000 bytes from round 10. One evaluator retains about 185 KB; the most one evaluation used was 95 expansions, 239 attempts, frontier 23 and 24 live branches.

Definition lookup with four matches: index 0.2 / 0.2 / 0.8 us against scan 0.19 / 2.3 / 8.5 us at 32 / 256 / 1024 definitions.

After the commitment stamp and progression policy (`decision plans`): first commit of 500 clones 1.6 / 1.0 ms and 5.1 / 6.0 KB per actor (direct batched / staged 4); warmed recurring rounds, 500 clones, 10,000 evaluations and 70,000 steps each, 108 / 111 us and 0 B per step.

## Limitations

- Nothing is reserved unless composed: see [coordination claims](coordination.md) for plan claims and their detached projection. Without them two actors can plan for the same item; the loser is refused at execution and reconsiders.
- The reference does not collide actors with each other by default. `DecisionOptions.Collisions` with a locomotion strategy does; see [the settlement example](coordination.md#the-settlement-example).
- Zero recurring allocation holds once pooled storage has reached the workload's size; a new peak grows it again.
- Uncertainty covers only what the domain declares. Places, goods or producers the actor has never heard of are not counted.
- Projections cover needs, quantities, stock and mass only.
- Plans are [saved](persistence.md); searches, workspaces and handoff slots are not. No resumable search or wall-clock budget. Linux and GC pause qualification are not done.
