# Milestone — Generic sparse relationship storage

**ID:** M066
**State:** draft
**Type:** feature

## Implementation responsibility

Own coherent delivery after readiness. Investigate actual code, adapt technical choices with evidence and report consequential deviations. No implementation authorized by this draft.

## Goal and target capability

Provide a reusable typed directed association store under the existing simulation authority, independent of gameplay semantics.

## Architecture and invariants

Follow AGENTS.md and operative greenfield engineering, simulation, temporal execution, performance and validation contracts.

Support unmanaged typed source, target and value, including entity identities and non-entity domain identifiers. Unique directed pair per store; no implicit symmetry, transitivity or graph traversal. Efficient pair lookup and outgoing/incoming enumeration; investigate optional reverse index versus always-on index and document choice. Sparse storage proportional to actual records and index capacity, not Cartesian product. Prefer pooled contiguous records and hash/adjacency indices; compare owner-indexed layouts against simpler whole-store admission. Do not promise owner-partitioned structural concurrency until journal, address and allocator internals are investigated. Require actual compatible independent-store execution; investigate same-store partitioning and decide before readiness. Preserve atomic rollback, staged reads, exact typed evidence, stable logical pair identity across slot reuse, invariants, no-op semantics, and existing admission. Explicit endpoint policies: live entity ownership versus historical target identity; no automatic deletion of remembered targets, no alias on generation reuse. Investigate entity destruction integration and foreign identity validation. No second authority or observer-driven authoritative index.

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

Independent dictionary oracle for mixed insert/update/remove and both directions, duplicate pair, self pair, foreign/stale identities, generation reuse, rollback of membership and cross-store writes, evidence net no-op and slot reuse, denied access and bounded concurrent rendezvous. Characterize 10k and 100k actual associations, sparse key spaces, churn and stable capacities, warmed process-wide allocations and retained heap; short BDN MemoryDiagnoser pair lookup and mutation, no timing gate. Release build and affected simulation/gameplay suites.

Execution feasibility: existing Windows .NET 10 executor and TUnit/BenchmarkDotNet route documented, not independently probed. No new packages or provisioning proposed. Linux/NativeAOT and controlled timing qualification deferred. Git-native handoff. Critical planner review and source-level investigation required before ready.

## Completion note

Pending.
