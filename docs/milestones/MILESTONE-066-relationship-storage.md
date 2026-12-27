# Milestone — Generic sparse relationship storage

**ID:** M066
**State:** complete
**Type:** feature

## Implementation responsibility

Own coherent delivery of the milestone. Use planning as informed guidance, investigate actual code and adapt internal choices with evidence; report consequential deviations. Continue independently through difficulties; seek owner clarification only for genuine missing product decisions or authorization.

## Goal and target capability

Provide a reusable typed directed association store under the existing simulation authority, independent of gameplay semantics.

## Architecture and invariants

Follow AGENTS.md and operative greenfield engineering, simulation, temporal execution, performance and validation contracts.

**Contract.** Engine-owned RelationshipStore<TSource,TTarget,TValue>, unique directed pair, unmanaged typed endpoints (maximum 16 bytes each, existing schema safety restrictions, stable typed equality/hash, no pointer identity), unmanaged value under existing value schema. Both outgoing and incoming indices required; expected O(1) pair lookup and amortized insertion/removal, degree-proportional adjacency enumeration, active-record-proportional full enumeration. No implicit symmetry, transitivity or graph traversal. Empty endpoints and removed pairs must not accumulate permanent metadata. Recommend pooled record slots, typed dictionaries and intrusive doubly linked adjacency; implementation may adapt with evidence. No per-endpoint managed collections required.

**Authority.** Whole-store read/write/structure claims only, reject narrower claims at registration/admission or view acquisition consistently; membership changes require structure, value changes write, enumeration read. Preserve compatible independent-store concurrency and same-store parallel reads. No owner partition extension. Scoped nonescaping views, detached values, no raw mutation bypass. Existing Frame/Journal/Store/Context integration, dedicated pooled journal following RequestJournal precedent; write-through indices visible to admitted transaction. Validate invariants at existing authority boundaries. All mutation routes including immediate operations and entity destruction must obey existing atomicity/immediate failure semantics; routing structural changes through existing atomic machinery is recommended. No observer-driven authority.

**Identity and evidence.** Logical address is typed pair, not slot. Each committed continuous existence has distinct store-local incarnation (monotonic nonreused token or equivalent), revision starts at one, increases on committed change/removal. Recreate after committed removal starts a new incarnation. No permanent pair tombstones. Within one atomic scope remove/readd same pair preserves original incarnation and compares final value; absent-add-remove is no change; present-remove-readd identical is no change; changed value is one net change. Preserve original pair association for first-touch tracking even when absent; defer reuse of touched slots until settlement. Detached evidence includes pair and incarnation, typed before/after fields and membership facts even for empty tags, existing commit/time/origin/correlation. Extend existing MutationRecord/MutationFilter/MutationExport, recommend inline FieldValue endpoints with typed decoding/equality, not raw padding comparison. Source/target/pair filters compose with existing store/field/execution filters; integer key and subject filters must have explicit documented non-aliasing semantics for relationship records (never silently match physical slot). Existing component/dense/request semantics preserved. No boxing on warmed mutation/filter path; export may allocate.

**Lifecycle.** Independently configured entity endpoint policies: live (require alive, remove incident edges atomically on destruction), historical (new pair requires live endpoint; existing pair remains readable/updatable/removable after death), domain identifiers (game owns validity/lifecycle). Entity endpoints reject default/foreign identities; preserve full world/index/generation. Historical policy applies to actual EntityId endpoints, not arbitrary wrapped identifiers; domain wrapper validation authored. Destroy removes only edges with matching live-policy endpoint, including self edge once, under exclusive world admission, no full edge scan. Existing historical pair removed/readded in same scope is continuation, not a new historical insertion; genuinely new pair to dead endpoint refused. No trusted restore API required. Rollback restores lifecycle, membership, values, indices and revisions; reserve capacity before destructive changes, no growth-dependent rollback. Index enumeration ordering unspecified; mutation during enumeration explicitly prohibited or safely defined.

**Source basis:** SimulationWorld.cs, Frame.cs, Stores.cs, Requests.cs (RequestJournal first touch and deferred release), Observation.cs (MutationRecord/Filter/Export), Schema.cs (FieldValue/ValueSchema), Access.cs, Primitives.cs. Protect existing spatial index, request and ordinary component/dense contracts.

## Scope and exclusions

Core storage, indexing, lifecycle, admission, journal and evidence. Exclude gameplay semantics, graph database, persistence implementation, legacy migration and mandatory migration of existing associations.

## Acceptance and material obligations

- **AC-01:** Typed sparse directed pair storage, pair lookup and efficient source/target enumeration with documented indexing policy.
- **AC-02:** Atomic insertion, removal and update composed with existing stores; staged visibility, rollback, invariants and exact logical-pair evidence.
- **AC-03:** Explicit endpoint identity/lifecycle policies including stale historical target, owner destruction and generation reuse.
- **AC-04:** Admission enforcement and actual compatible concurrent operations; documented structural concurrency decision.
- **AC-05:** Durable integration tests and allocation/capacity characterization at representative sparse populations.
- **DOC-01:** Operative core storage contract and authority/index synchronization.

## Execution obligation ledger

.execution/M066.md; seed and reconcile all IDs before readiness.

## Validation

**Milestone:** Independent dictionary oracle for mixed insert/update/remove, both adjacency directions and active enumeration; duplicate/self pairs, sparse domain IDs, equal keys with different padding, rejected invalid schema, foreign/default/stale entity identities and generation reuse. Cross-store atomic success/rejection/exception, invariant rejection, staged reads, destruction rollback including self-edge and mixed live/historical endpoints. Compare detached evidence before/after slot reuse, incarnation/revision, remove/readd same scope identical/changed, absent-add-remove, empty tags, filters and JSON export; verify old evidence stays detached. Denied narrow/insufficient/foreign access; bounded real concurrent rendezvous for independent writes and same-store reads, conflicting operations excluded. Regression existing simulation/gameplay suites including spatial and requests. Release build warnings-as-errors.

**Performance:** 10k and 100k actual associations, sparse keys, skewed degree and churn, stable active counts/capacities after warmup, no permanent deleted-pair metadata. Report warmed process-wide allocations and retained heap/capacity, direct sustained workload including pair lookup, both adjacency traversals, updates and balanced structural churn; zero recurring allocations after capacity warmup on successful unobserved paths, explain incidental fixed overhead. Short BDN MemoryDiagnoser pair lookup and mutation. Compare ordinary component/dense/request unobserved allocation and MutationRecord size/observed retained memory against baseline under comparable conditions; no shared-host timing gate. No mandatory predecessor receipt reruns.

**Execution and verification feasibility:** Existing Windows .NET 10 executor and TUnit/BenchmarkDotNet route documented, not independently probed; routine repository preflight, no new packages/provisioning. Use engine/src/Engine.Simulation, engine/tests/Engine.Simulation.Tests and engine/benchmarks/Engine.Simulation.Benchmarks; affected gameplay suite. Git-native handoff on assigned branch, reconcile parallel target changes before closure. No human gate.

**Important risks:** slot aliasing, pair net-change loss, stale historical insertion, double self-edge cleanup, rollback growth, access bypass, filter ambiguity, ordinary evidence memory regression. Tests above distinguish these failures.

**Deferred to release:** Linux/NativeAOT and controlled timing/GC pause qualification; persistence implementation excluded.

## Completion note

Implemented 2026-12-27, awaiting planner acceptance. Operative contract: [relationship storage](../greenfield/relationships.md). Evidence, deviations and limitations: `.execution/M066.md`.

## Planner closure

Accepted 2026-12-27 at implementation revision `ab426374d5e3242e1e36ed018aa1d2bd5468b693`. All six obligations accepted; F01 and F01a resolved. Operative contract: `docs/greenfield/relationships.md`; validation and accepted limitations: `.execution/M066.md`.
