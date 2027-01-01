# Milestone — Persistence: save and restore

**ID:** M073
**State:** draft
**Type:** feature

This draft authorizes no implementation. It has no execution ledger yet; one is seeded before `ready`, once the open points that shape the obligations are settled.

## Goal and target capability

A game built on `engine/` can save its authoritative simulation and later load it into a new world that continues correctly. Both games need this. `engine/` has no persistence today.

## Decided

### Verification standard (owner, 2027-01-01)

A loaded run **does not have to match** the run that was never interrupted. The save does not preserve memory layout: dense store order, relationship link order or free lists.

Delivery must show that:

- state is identical right after loading, compared by identity and not by storage position;
- work in progress then finishes, with nothing lost or duplicated;
- each subsystem has a test that continues after a load, because comparing state alone can miss state that was never saved.

Order with a defined meaning is state, not layout, for example the order of scheduled requests under [temporal execution](../greenfield/temporal-execution.md#advancement-and-ordering).

Reasons: no requirement asks for an exact match; the agreed concurrency direction explicitly excludes complete deterministic replay; and the save format stays independent of store layout. Rejected: saving memory order, and requiring a match with the uninterrupted run. Accepted cost: forgotten state is harder to detect.

Changing today's order-dependent behaviour is **not** part of this milestone (see the follow-up list at the end).

### Carried over from earlier agreements

These come from research, which is not authority by itself. This milestone carries them so that they become binding when it is `ready`.

From [Persistence — concrete technical design, 2026-12-25](../research/technical-architecture-discussions.md#agreed-persistence--concrete-technical-design--2026-12-25):

- In-memory authoritative simulation with checkpoint persistence. Gameplay does not run on a database.
- SQLite through Microsoft.Data.Sqlite directly. No EF Core, no relational domain model.
- Subsystem-owned persistence contracts. Ordinary typed attributes are handled by their stores; specialized stores capture, encode, restore and validate themselves. A coordinator owns consistency, publication and recovery.
- Persist identities, facts, relationships, knowledge, intentions, activity and process continuations, the clock, pending scheduled work, reservations, fidelity ownership and relevant random state. Rebuild indices, caches, presentation and executors.
- Immutable definitions, produced initial world and mutable save state are separate. Saves reference compatible content instead of copying it. Deletions are preserved, so initial objects do not reappear.
- Store-defined persistence blocks with revision-based dirty tracking at the commit boundary, independent of observation subscriptions. Detached blocks are captured at coordinated boundaries and written in the background, with bounded capture overhead.
- Explicit save pauses semantic time at a consistent boundary, synchronizes what remains and publishes safely. A failure keeps the previous valid save. A SQLite transaction alone is not enough for durable file publication.
- Periodic automatic recovery checkpoints, separate from explicit saves, are consistent, written without pausing for disk I/O, and never overwritten by a stale capture.
- Prepared blocks from different instants are not a loadable checkpoint.
- Loading builds a new inactive world, validates it, restores references and continuations, rebuilds derived views and activates only when coherent. It does not replay commands or cause gameplay side effects or rerolls.
- Round trips within the same supported build. Incompatible saves are rejected safely. No legacy saves, cross-version support, migration framework or event sourcing.
- Integration tests cover round trips, cross-store consistency, activities, scheduled work, fidelity, deletions, concurrent preparation, dirty tracking, incompatible content and failures during preparation, commit and publication. Capture latency, memory, disk use and save duration are measured.

Related:

- Activities resume from persisted position, waits, claims and cleanup duties, never from .NET async state ([activity execution](../research/technical-architecture-discussions.md#agreed-activity-execution--2026-12-25)).
- Losing a few seconds after a crash is acceptable; inconsistent recovery is not. Background preparation is an optimization and an explicit save is correct without it ([residency and persistence, 2026-12-24](../research/simulation-time-and-fidelity-2026-12-20.md#agreed-world-residency-streaming-and-persistence--2026-12-24)).
- Runtime definition IDs are not persistence identities; stable authored names are ([project guidance](../PROJECT-GUIDANCE.md)).

## Open points

Recommendations are proposals until the owner or planning settles them.

### For the owner, in this order

| # | Question | Recommendation |
|---|---|---|
| O1 | **Scope:** are revision blocks and recovery checkpoints part of M073? | Yes, as one milestone, building the explicit full save first. Capture contracts are shaped by blocks, so adding them later reworks every subsystem. The alternative is to split after the explicit save, so that block design can use measured save size and pause. |
| O2 | **Coverage:** which state must round-trip? | All authoritative engine stores: simulation core, spatial bodies, needs, activities, inventory, claims, knowledge, plans and movement, plus game-registered stores. State held outside stores moves into one or gets its own persistence contract. Exclude world streaming, and full/DES fidelity transitions, which do not exist yet. |
| O3 | **Compatibility:** when is a save rejected? | On any difference in save format, engine build identity, definition content or produced initial world. Saves will break often during development. The alternative, accepting additive content changes, needs per-definition compatibility rules. |
| O4 | **Recovery loss:** how much progress may a crash lose? | A configurable cadence aimed at seconds, with the number and pause budget fixed from measurements. |

### For planning to resolve before `ready`

| # | Question | Recommendation |
|---|---|---|
| P1 | Publication protocol (durable replace, SQLite journal handling, recovery of a partial write) | Investigate and specify it before `ready`, because a mistake loses a player's save. Start from writing a new file and atomically replacing the old one. Not yet verified. |
| P2 | Identity on load | Restore entity IDs and generations exactly, so that references stay valid. Free-list order is not saved. |
| P3 | Navigation movement state | Restore requests, destinations and progress; recalculate routes. |
| P4 | Full records or deltas against the initial world | Full mutable records per store. Static content is referenced. |
| P5 | Consistent boundary with work in flight (dispatched requests, handoffs, background evaluation) | Capture only at a coordinator boundary with nothing dispatched; verify that this is reachable for every current pipeline. |
| P6 | Codecs, schema, block sizes, revision encoding | Leave to implementation, guided by measurement. Typed source-generated serialization preferred. |

## Scope and exclusions (provisional until O1 and O2)

**In scope:** capture and restore of authoritative state, explicit save, load with validation, revision blocks and recovery checkpoints.

**Not in scope:** legacy persistence or save formats, cross-version migration, event sourcing, world streaming, statistical fidelity, save UI, Linux and NativeAOT qualification, and the order-dependent behaviour below.

## Acceptance and validation

Not written yet. Obligation IDs, acceptance criteria, the verification route and executor feasibility follow the open points and a critical review. The verification standard and the required tests above are their starting point.

## Follow-up outside this milestone: order-dependent behaviour

Found by reading code at `3d5dd97`; not reproduced by tests, and the search may be incomplete. Worth changing for gameplay or clarity, none scheduled.

| Today | Possible change |
|---|---|
| A decision takes the first 8 known places in link order, which also breaks ties between equal plans (`DecisionGather.cs`). | Take the 8 nearest, ties by ID. |
| "Nearest facility" breaks equal distances by link order (`PerceptionWorld.cs`). | Break ties by ID. |
| "Known sacks" takes the first settlement with an answer (`FarmHomestead.cs`). | Take the latest observation. |
| Reused entity IDs depend on destruction order, and movement breaks ties by ID. | Reuse the lowest free slot. |
| Turning stock into items creates them in link order (`ItemKind.cs`). | Go in item definition order. |
| The example's decision-makers are a list outside the stores, in creation order (`DecisionWorld.cs`). | Read them from the store in ID order. |

The members of that last list are state a load must restore, whatever their order.
