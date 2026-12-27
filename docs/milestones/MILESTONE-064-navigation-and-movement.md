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
