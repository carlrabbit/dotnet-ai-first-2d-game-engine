# Objectives and decision-making

Operative contract for `engine/` (M070). The engine supplies mechanisms. A game owns its objectives (derived or persistent, individual or collective), what an actor knows, strategy, ranks and policies, cadence, interruption and execution. There is no objective lifecycle, utility model, planner clock, DSL or speculative world. Reactive actors need none of this.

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
| `MovementService.EstimateCoarse` / `EstimateRoute` | A `Journey` stating its basis. An unsupplied connection duration makes the time unknown. |

Estimates are conditional on unchanged assumptions. They neither authorize nor reserve anything.

## Branches and search

- A domain implements `ISearchDomain<TScalar, TAction, TScore, TKey>`: enumerate actions from a read-only state, apply each to a forked child, and report goal, rank, optional bound and optional exact key. A refused or unknown application discards the child, so it cannot affect a sibling.
- Sparse per-branch data goes in `BranchSlices<T>`; a fork copies only the populated prefix. Handles die when the evaluation ends.
- `WorkspacePool<T>` holds one scratch object per concurrent evaluator and refuses when exhausted. It never grows.
- `Selection.TryBest` picks directly from a `CandidateBuffer<T>` without building a tree.
- `SearchEngine` runs best-first or beam over the same domain. `SearchCapacity` sizes storage; `SearchOptions` sets expansion, attempt and depth budgets, optional branch-and-bound, deduplication or authored dominance.
- `SearchResult` separates *found* from *complete*. A budget, depth cut, beam eviction or lost key table makes it incomplete; absence of a plan is then not proof of infeasibility. The caller receives the action sequence in its own storage, or the required length.
- `SearchTrace` is optional caller-owned evidence (disabled, summary, detail) that reports truncation. Counters are always available.

## Sequences and plans

`SequenceStore<T>` is described in [simulation](simulation.md). `PlanStore<TAction>` adds a publication revision, cursor, status and the bound activity run per actor. Publication raises the revision; progression moves the cursor without moving data; every change names the expected revision, so a stale result cannot advance a replacement. Clearing keeps the revision while the actor lives.

## Commitment

`PlanCommitment<TAction>` takes a `Proposal` naming actor, expected revision and cursor and the actions. The game implements `IPlanExecutor<TAction>`: `Validate`, `Start`, `Defer`. Outcomes are accepted, deferred, obsolete or refused; only accepted and deferred change anything. Route the activity group's lifecycle notices to `OnNotice`, which advances, invalidates or completes the matching run only. Pending activation and notices are described in [activity execution](activity-execution.md).

A validator sees authoritative state. It must not return facts the actor has not observed as privileged feedback.

## Cadence and staged work

Use `CoalescedRequests` for one outstanding reconsideration per actor and `HandoffPipeline` between evaluate and commit (both in [simulation](simulation.md)). The game chooses when to ask. The reference asks when idle, hungry, told to, or after a plan ends, at least 100 ms apart, and dispatches batches of 64.

## Commands

From `engine/`:

```
dotnet test -c Release --project tests/Engine.Search.Tests/Engine.Search.Tests.csproj
dotnet test -c Release --project tests/Engine.Planning.Tests/Engine.Planning.Tests.csproj
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Decision*' --job short
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- decision [--out <path>]
```

## Measurements

Windows 11, .NET SDK 10.0.404, shared development machine. Times are diagnostic and varied by about 2x between runs.

BenchmarkDotNet short job:

| Case | Time | Allocated |
|---|---|---|
| Definition lookup, projection, selection | 161 ns | 0 |
| Gather and best-first | 132 us | 304 B |
| Gather and beam | 104 us | 304 B |
| Gather with nothing to do | 1.8 us | 0 |
| Sequence replace within capacity | 399 ns | 0 |
| Coalesced ask and cancel | 618 ns | 0 |
| Handoff publish and take | 233 ns | 0 |

The 304 B is the array `Consider` returns for inspection.

`decision` command:

| Shape | Time per unit | Bytes per unit |
|---|---|---|
| Evaluate, 500 clones, best-first / beam / bounded | 374 / 135 / 86 us | 304 |
| Evaluate, 100 survivors | 12 us | 126 |
| First commit of 500 clones: direct one at a time / batched | 628 / 534 us | 4.5 / 4.9 KB |
| First commit, staged 1 / 4 evaluators | 393 / 244 us | 7.0 / 7.5 KB |
| Recurring decide and act, direct (per plan step) | 85-96 us | 0 |
| Recurring decide and act, staged (per plan step) | 82-127 us | 26-68 |
| Reactive horde per 200 ms period, 100 / 500 / 1000 zombies | 1.8-3.7 / 6-7 / 10-25 ms | 10 / 282 / 113 |

Bounded best-first attempted 161,703 successors against 358,500 unbounded and 281,943 for beam (1,500 evaluations each). The first-commit bytes are creation and growth of activity, plan and movement storage in a fresh world.

Work and retention, 200 clones, 30 staged rounds: 6,000 plans, 42,000 steps, 84,000 lifecycle notices, 12,000 handoff takes with none discarded, 171,064 facts examined (118,192 duplicates, no overflow), 24,000 route calls. Plan sequence storage stayed at 200 blocks and 64,000 bytes from round 10. One evaluator retains about 184 KB; the most one evaluation used was 95 expansions, 239 attempts, frontier 23 and 24 live branches.

Definition lookup with four matches: index 0.14 / 0.14 / 0.5 us against scan 0.13 / 1.1 / 4.4 us at 32 / 256 / 1024 definitions.

## Limitations

- Nothing reserves. Two actors can plan for the same item; the loser is refused at execution and reconsiders. Coordination is M069.
- No crowd avoidance. The reference movement profile does not collide actors with each other; with collision on, clones walking to one point obstructed each other and replanned repeatedly.
- Staged recurring allocation is not zero (26-68 B per step, lower over longer runs, consistent with retained journal storage still growing). It is not fully attributed.
- Route-estimate connection points can be lost when simplification removes a collinear same-context connection exit.
- Projections cover needs, quantities, stock and mass only.
- No persistence, resumable search or wall-clock budget. Linux and GC pause qualification are not done.
