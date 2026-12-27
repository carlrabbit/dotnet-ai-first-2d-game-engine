# Milestone — Knowledge and perception

**ID:** M067
**State:** draft
**Type:** feature

## Implementation responsibility

Own coherent delivery after readiness. Investigate actual code, adapt technical choices with evidence and report consequential deviations. No implementation authorized by this draft.

## Goal and target capability

Game-authored shared and personal knowledge plus reusable spatial sensory queries, demonstrated by Farm-Punk settlement and independent survival NPCs.

## Architecture and invariants

Follow AGENTS.md and operative greenfield engineering, simulation, temporal execution, performance and validation contracts.

M066 accepted implementation is prerequisite for readiness; reconcile actual API. Shared settlement facility knowledge is not duplicated per clone; explicit membership grants access. Personal observations retain typed domain-specific facts and last observed instant; historical targets survive authoritative destruction unless learned otherwise. No omniscient availability or identity leak. Distinguish current perception, retained knowledge and actual feasibility. Use existing spatial candidates, authored distance/category/FOV filters and direct segment obstruction against role-specific binary masks and elevation intervals; investigate local-space grid traversal, edge/contact semantics, arbitrary yaw, baked yaw, staged state, oversize bodies and broad-phase cost. No global perception raster or navigation dependency; reconcile M064 shared geometry changes. Use existing temporal coordinator, authored batched/staggered/on-demand execution, no mandatory per-character scanning or persistent record per detection. Lightweight zombie target tracking distinct from autonomous NPC knowledge; aggregate horde perception outside scope.

## Scope and exclusions

Shared and personal typed knowledge, membership access, sensory candidate and segment queries, reference scenarios, temporal execution and inspection. Exclude decision planner, full acoustic simulation, horde implementation, fidelity transitions, persistence, universal ontology and renderer.

## Acceptance and material obligations

- **AC-01:** Shared settlement facility knowledge with membership-scoped access and no per-clone duplication.
- **AC-02:** Personal knowledge acquired by observations, independently retained and explicitly revised; stale target identity and no omniscient leakage.
- **AC-03:** Reusable role-specific segment obstruction and candidate queries with authored sensory filters.
- **AC-04:** Headless Farm-Punk and survival NPC scenarios, lightweight transient detection and temporal execution using existing coordinator.
- **AC-05:** Durable semantic/geometric tests and representative allocation/workload evidence.
- **DOC-01:** Operative knowledge/perception contract and authority/index synchronization.

## Execution obligation ledger

.execution/M067.md; seed and reconcile all IDs before readiness.

## Validation

Test shared membership grant/revoke, facility discovery without individual scan, independent NPC observations, destroyed/reused target retained until learned, hidden actual changes not leaked, failed composed update rollback. Independent geometric oracle for rotated masks, holes, open/closed state, table movement-only role, elevation, boundary, oversize and staged mutation/rollback. Demonstrate 500 clones shared collection, 100 independent NPCs, illustrative 200 local zombies with authored cadence; count actual scans/candidates/obstruction tests, stable records/capacities and warmed process-wide allocation, short BDN at most two cases, no timing gate. Release build and affected gameplay/simulation suites.

Execution feasibility: existing Windows .NET 10 executor and TUnit/BenchmarkDotNet route documented, not independently probed. No new packages or provisioning proposed. Linux/NativeAOT and controlled timing qualification deferred. Git-native handoff. Critical planner review and source-level investigation required before ready.

## Completion note

Pending.
