# Milestone — Navigation and movement

**ID:** M064
**State:** draft
**Type:** feature

## Goal
Provide reusable planar reachability, routing and semantic-time individual movement for the greenfield games, including large geographic worlds and overlapping model-local contexts.

## Architecture and invariants
- Geography remains planar; model elevation is placement/presentation, not terrain geometry. Consume M059 physical maps and M062 authored restrictions, materials and connections. Explicit bounded navigable domains are necessary; absence of restriction alone does not establish walkability.
- Navigation owns derived connectivity, not physical state. Queries accept locations and traversal policies independently of entity identity. Distinct contexts may overlap X/Z. Game policies determine permitted transitions and costs; different domains may supply different connectivity.
- Investigate regional polygonal connectivity, direct contour extraction from binary maps, robust clipping/triangulation and actor clearance. Island bounding dimensions 29 x 21 km rule out mandatory fine raster coverage. Local raster representations are optional derived resources, not a second authority. No dependency or specific algorithm locked yet.
- Structural changes invalidate affected connectivity; ordinary moving actors do not rebuild global navigation. Movement validates current obstruction, including swept displacement; stale routes cannot authorize crossing blocked space.
- Semantic-time movement supports directional and destination intent, fractional displacement, cancellation and arrival/failure. Commit through M056/M059 authority. Investigate batching to avoid whole-store claim overhead and quadratic staged spatial queries. Integrate with M061 commands and conditions without a new DSL.
- Horde simulation is game-authored capability scope, not this milestone. No mandatory flow fields, crowd simulation, aggregate fidelity transitions or procedural crowd rendering.

## Scope and exclusions
Planar connectivity, reachability, routes, actor-specific traversal, dynamic obstruction, individual movement and activity integration. Exclude general 3D navigation, terrain height inference, statistical fidelity, perception, persistence, streaming, geography bench implementation and legacy migration.

## Candidate acceptance obligations (draft)
- AC-01: Derived navigation supports large sparse geographic extents without fine raster coverage proportional to area.
- AC-02: Routes and reachability respect obstruction, clearance, context boundaries, authored connections and game traversal policies.
- AC-03: Committed structural changes update affected connectivity; stale routes cannot permit invalid movement.
- AC-04: Directional and destination movement progress in semantic time with correct precision, collision validation and lifecycle outcomes.
- AC-05: Activity integration handles arrival, interruption and failure without orphan movement.
- AC-06: Representative headless and rendered journeys plus allocation and retained-memory evidence for route search, updates and movement.
- DOC-01: Operative contracts, commands, limitations and ledger.

## Validation and readiness
Draft only; not authorized for implementation. Resolve bounded domain exchange, physical body context binding, polygon construction and clearance, cost semantics, dynamic update strategy and movement commit strategy before ready. Inspect actual source and dependency licensing/feasibility. Use existing Windows Release .NET and native capture routes; focused durable integration tests and allocation measurements under greenfield performance policy; timings diagnostic. Seed execution ledger and complete planner readiness review before ready.

## Implementation responsibility
Once ready, implementer owns scoped implementation, verification, evidence and documentation under AGENTS.md and repository-local guide. No implementation authorized by this draft.

## Technical planning reconciliation — 2026-12-27

Planner recommendation following source inspection (not yet ready): use NetTopologySuite as the sole geometry construction dependency, pinned to a verified stable release compatible with the engine target. Upstream License.md and project metadata declare BSD-3-Clause; retain notices. Upstream ConstrainedDelaunayTriangulator supports holes; BufferParameters documents inscribed arc approximation and simplification error. No execution or pinned release qualification performed. Keep geometry objects construction-local; publish compact engine-owned arrays. No DotRecast or Clipper2 requirement.

- Extract exact occupied-cell boundary loops, including holes and disconnected components, once per definition/state/role; apply relative baked yaw and translation. Handle corner-only contact without inventing connectivity. Conservative conversion and clearance buffering must account for arc approximation, simplification and coordinate rounding. Use shared game-defined circular clearance classes, not per-actor meshes. Reject invalid geometry rather than silently dropping obstacles. Validate coverage and no positive-area triangle overlap against source free space.
- Build configurable regular regional partitions, independent of geometry resolution; include clearance halo and never erode artificial seams. Stitch positive-length overlapping boundary intervals, including unequal edge subdivision. No mandatory convex merging or hierarchical graph. Use A* and funnel for uniform-cost corridors; weighted routing must preserve policy and avoid claiming globally optimal continuous paths. Material speed applies during execution even when route cost is approximate.
- Positive bounded domains and context association remain explicit planning decisions; coordinate exchange with M063 before ready. Context is not inferred from Y. Game selects obstruction roles and structural vs transient classification. Derived revisions must cover all committed structural changes, including removal and state/context changes; rollback must not invalidate published authority. Dirty geometry cannot authorize movement; rebuild or return explicit unavailable outcome. Revalidate affected route segments; no mandatory door optimization.
- Movement: admitted batch evaluate committed snapshot, resolve proposed swept displacements against structural free space and transient bodies, then atomically publish accepted poses, fractional progression and outcomes. No repeated spatial queries after accumulating staged body writes. Reusable scratch is derived, not authoritative. Deterministic conflict ordering; conservative stop/wait acceptable, no general crowd solver. Handle crossing trajectories, not just endpoint overlap; prevent tunneling and context changes except through authorized transitions. Game-authored speed and material policy; semantic elapsed time, not render delta. Retain fractional centimetres without accumulating drift or overshooting destination. Explicit request identity, arrival, blocked/failure and cancellation; replacement cannot satisfy stale activity waits. Activity suspension must stop activity-owned movement without silently releasing unrelated domain claims; determine concrete lifecycle integration before ready.
- Validation candidates: narrow passage contrasting clearance classes, rotated mask and hole, seam with unequal subdivision, disconnected contexts and one-way connection, structural change closing/reopening route including rollback, swept thin obstacle and crossing actors, fractional displacement and bounded time advancement, activity cancellation/suspension/replacement. Characterize sparse island-sized domain and dense local region separately; report geometry counts, search expansions, rebuild scope, retained bytes and warmed recurring allocations. Construction allocation budget distinct from hot paths. No timing gate.

Remaining before ready: agree bounded domain contract and context binding, settle weighted route semantics and transition execution, verify stable dependency release and source-level movement lifecycle integration, seed ledger and critically review. No implementation authorized.

## Owner approval — 2026-12-27

Owner accepts the technical recommendations and resolves the remaining product decisions: positive authored polygonal navigation domains coordinated with M063; approximate material-weighted routing with actual game-authored material speed applied during movement; explicit context connections with game-authored execution semantics. No requirement for globally optimal continuous weighted paths, inferred elevation, or automatic activity planning. Retain the combined M064 scope and horde exclusions. Technical contract reconciliation, dependency pin qualification, lifecycle design, obligation ledger and readiness review remain planner work; draft is not execution authority.

## Contract reconciliation

The [M064 planning contract](../greenfield/navigation-planning.md) specifies exchange v2 and navigation/movement/activity semantics. It supersedes unresolved alternatives in the earlier planning notes. M063 draft receives the same exchange section. Dependency pin, final acceptance, ledger and readiness review remain pending.
