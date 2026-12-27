# Milestone — Knowledge and perception

**ID:** M067
**State:** ready
**Type:** feature

## Implementation responsibility

Own coherent delivery after readiness. Investigate actual code, adapt technical choices with evidence and report consequential deviations. Implementation authorized only once state is ready and ledger synchronized.

## Goal and target capability

Game-authored shared and personal knowledge plus reusable spatial sensory queries, demonstrated by Farm-Punk settlement and independent survival NPCs.

## Architecture and invariants

Follow AGENTS.md and operative greenfield engineering, simulation, temporal execution, performance and validation contracts.

M066 accepted and reconciled at 7cf68083c1b3f5a62fe1747117e67c225a9162b4. Use actual relationship API. Shared settlement facility knowledge is not duplicated per clone; explicit membership grants access. Personal observations retain typed domain-specific facts and last observed instant; game-owned domain subject identifiers wrapping full EntityId retain identity across destruction and slot reuse, including first acquisition after destruction. No omniscient availability or identity leak. Distinguish current perception, retained knowledge and actual feasibility. Use existing spatial candidates, authored distance/category/FOV filters and direct segment obstruction against role-specific binary masks and elevation intervals; use local-space clipped DDA traversal, arbitrary and baked yaw, staged state and oversize bodies. No global perception raster or navigation dependency; reconcile M064 shared geometry changes. Use existing temporal coordinator, authored batched/staggered/on-demand execution, no mandatory per-character scanning or persistent record per detection. Lightweight zombie target tracking distinct from autonomous NPC knowledge; aggregate horde perception outside scope.

## Technical delivery contract

- Knowledge is game-authored, not a universal ontology. Live membership endpoints; shared collections accessed through membership, not copied. Domain subject wrappers preserve complete entity identity and allow acquisition of genuinely captured facts after subject destruction; never use current target liveness as evidence of absence. Authoritative acquisition validates live recipient and current applicable membership, and never rereads target facts. Reject older observations, define equal-instant conflict policy explicitly, distinguish explicit absence from nondetection. No fabricated observation authority or general historical insertion extension.
- Sensory evaluation under admitted read claims produces detached unmanaged facts with acquisition instant into reusable exclusively owned buffers. Existing coordinator predecessors order evaluation and batched atomic acquisition; compatible evaluation groups may overlap. No reentrant dispatch, unmanaged background tasks, shared mutable scratch or external authoritative state. Publish buffers only on successful evaluation; prevent stale reuse across faults, rejection, bounded advancement and subsequent occurrences. Each evaluation buffer has one producer and an explicit occurrence identity (semantic instant plus coordinator occurrence discriminator); only successful matching occurrences may be consumed, at most once. Retain pending successful buffers across bounded advancement; faults invalidate failed output, and a rejected acquisition discards its batch explicitly rather than implicitly retrying or reusing it. Do not overwrite pending output; demonstrate coordinator ordering and fault recovery. Equal-instant conflicting facts use a documented deterministic authored precedence, never worker completion order. Failed acquisition cannot partially publish knowledge. No mandatory observation per detection or per-actor request. Authored range, category, FOV, cadence and meaning.
- Finite segment query against selected role, using world-space segment traversal of existing spatial index, caller-owned reusable candidate deduplication, staged touched bodies and oversize contributions. Clip in local coordinates to occupied mask bounds and elevation; account for offsets, cell size, body yaw minus baked yaw. Positive-distance interior intersection blocks; exterior tangency does not; internal occupied-cell seams do not leak. Zero-length segments are unobstructed; vertical nonzero segments test occupied footprint interior and positive elevation overlap. Ignore explicitly selected source/target bodies only, not arbitrary geometry at endpoints. Tangency to exterior faces is clear; internal seams of one mask are interior when occupied on both sides. Separate contributions are tested independently, including coincident exterior faces (no implicit geometric union); authors must avoid seam-only sight gaps where continuous obstruction is intended. Use existing spatial tolerance conventions and document numeric boundary handling. No silent truncation or arbitrary gameplay quotas; full scan fallback only when justified by work estimate. Reuse shared geometry for static and mutable sources.
- Static terrain: immutable indexed physical contributions referencing shared definitions and explicit role masks/elevation, independent of visual placements and navigation semantics. No entity per placement, global raster, heightfield or inferred geometry. Reuse pinned producer maps and existing headless import validation; explicit sample/orientation and registration, multiple contributions as required. Validate references, paths, roles, transforms and bounds before publishing. Pure visual placements need no physical records. Recommend compact immutable AABB hierarchy or sparse index; justify with measured work and retention. Compose static and mutable obstruction queries without navigation dependency.
- Exchange coordination: M063 requirements recorded at 8a8d85f52bb20c60cf025a3cd126178ed4d7b692. M064 v2 adds navigationDomains; preserve existing fields/semantics and v1/v2 consumer behavior. Use binding exchange v3 below; no competing schema. M067 owns consumer, M063 exporter. No dependency on completed bench. No runtime source geography. M064 merged and reconciled at 6f23ae554d4246e90b3f95c1193277501cc8d78f; preserve commit-participant admission and immediate-write semantics.

## Exchange v3 — binding extension

Preserve v1/v2 fields and semantics, including v2 navigationDomains. v3 requires two additional arrays (empty permitted): physicalDefinitions and physicalPlacements. Example entries:
```json
{"physicalDefinitions":[{"id":"cliff-face","package":"assets/cliff-survey","timeIndex":0,"orientationIndex":0,"bakedYaw":0,"roles":{"vision":{"map":"ground","minY":0,"maxY":3},"movement":null}}],"physicalPlacements":[{"id":"cliff-001","definition":"cliff-face","x":1200,"y":0,"z":800,"yaw":90}]}
```
IDs nonempty case-sensitive unique within each array; references resolve only to physical definitions. Package paths follow existing confinement rules. Time/orientation indices nonnegative integers resolving to actual producer samples; bakedYaw finite canonical degrees and matches sample rotation. Role keys nonempty case-sensitive game-authored names; null explicitly empty, otherwise map name and finite ordered local metre interval required (positive height for nonempty geometry). Consumer supplies required roles; missing required role fails, no inferred role. Placement coordinates signed Int32 cm, yaw canonical as existing placements. Shared definitions may be used independently of visual placements; no context inferred from elevation. Multiple contributions via multiple placements. No geometry inferred from v1/v2; preserve their loading behavior. Reject malformed v3 references, duplicate properties, invalid transforms and unsafe paths. Manifest parsing validates descriptors; headless physical loader in existing producer integration resolves maps and validates all declared physical definitions and placements before publishing a usable physical field; no reverse dependency from Simulation to Producer, no texture loading. Render-only loading must not imply physical validation succeeded. Immutable field exposes reusable role-specific bounded candidate access for future navigation consumers; M064 route algorithms and context association unchanged in M067, no claim that navigation consumes new physical placements. Existing navigation domains/restrictions must still explicitly encode traversability. Static perception operates in world XYZ, not navigation context. Document this distinction for authors.

## Scope and exclusions

Shared and personal typed knowledge, membership access, sensory candidate and segment queries, immutable static terrain obstruction, detached observation acquisition, reference scenarios, temporal execution and inspection. Exclude decision planner, full acoustic simulation, horde implementation, fidelity transitions, persistence, universal ontology and renderer.

## Acceptance and material obligations

- **AC-01:** Shared settlement facility knowledge with membership-scoped access and no per-clone duplication.
- **AC-02:** Personal knowledge acquired by observations, independently retained and explicitly revised; stale target identity and no omniscient leakage.
- **AC-03:** Reusable role-specific segment obstruction and candidate queries with authored sensory filters, including immutable static terrain geometry.
- **AC-04:** Headless Farm-Punk and survival NPC scenarios, lightweight transient detection and ordered parallel sensory evaluation with batched acquisition using existing coordinator.
- **AC-05:** Durable semantic/geometric tests and representative allocation/workload evidence.
- **DOC-01:** Operative knowledge/perception contract and authority/index synchronization.

## Execution obligation ledger

.execution/M067.md; seed and reconcile all IDs before readiness.

## Validation

Test shared membership grant/revoke, facility discovery without individual scan, independent NPC observations, destroyed/reused target retained until learned, hidden actual changes not leaked, failed composed update rollback. Independent geometric oracle for rotated masks, holes, open/closed state, table movement-only role, elevation, boundary, oversize and staged mutation/rollback. Demonstrate 500 clones shared collection, 100 independent NPCs, illustrative 200 local zombies with authored cadence; count actual scans/candidates/obstruction tests, stable records/capacities and warmed process-wide allocation, short BDN at most two cases, no timing gate. Release warnings-as-errors build and affected gameplay, simulation, navigation and terrain/viewer regression suites; exercise v1/v2 unchanged and v3 render-only and headless physical loading, including actual producer fixture. Include static-only, mutable-only and mixed obstruction, visual-only placements, repeated definitions, malformed bindings, rotated/baked geometry, internal seams, exterior tangency, zero-length/vertical segments, extreme coordinates, long diagonal and oversize candidates. Independent brute-force geometric oracle, including static/mutable equivalent placements. Verify first observation applied after target destruction/reuse, out-of-order/equal-instant observations, membership change between phases, explicit absence vs nondetection, failed evaluation and acquisition, bounded advancement and serial/parallel equivalence with real compatible overlap. Characterize 10k/100k visual placements with reported physical subset, retained index bytes, visited cells/nodes, unique candidates, mask tests, actual scans, observations and mutations; warmed scratch high-water stability and process-wide allocations, no recurring allocation target, shared-host timings diagnostic only.

Execution feasibility: existing Windows .NET 10 executor and TUnit/BenchmarkDotNet route documented, not independently probed. No new packages or provisioning proposed. Linux/NativeAOT and controlled timing qualification deferred. Git-native handoff. Source investigation and critical review recorded in ledger. Before implementation verify current target and reconcile if advanced.

## Completion note

Pending.
