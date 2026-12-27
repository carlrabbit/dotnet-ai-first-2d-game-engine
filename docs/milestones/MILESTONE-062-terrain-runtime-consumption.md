# Milestone — Terrain runtime consumption and planar world semantics

**ID:** M062
**State:** complete
**Type:** feature

## Goal
Consume resolved terrain compositions from the separately planned Geography Bench in the greenfield engine. Demonstrate extensive terrain rendering and authored planar spatial semantics, not terrain geometry simulation.

## Architecture and invariants
- Geography is flat X/Z. Elevation intent, slope, seam matching and composition are offline authoring concerns. Runtime consumes resolved registered model placements and semantic regions, not geographic elevation input. Retain M059 metric XYZ model positions, free yaw, shared definitions and existing physical geometry contracts. No terrain heightfield, elevation profiles, slope or support queries, new voxel or elevation-band exports.
- Authored binary navigation restrictions and explicit connections are content facts, not pathfinding or movement policy. Navigation is planar within a context; contexts may overlap in X/Z (building floors, bridges, tunnels). Model elevation is independent of context identity. Preserve references to contexts and connections without implementing a navigation subsystem or assuming one global context. Ground material identifiers are game-defined, independent of visual material IDs.
- Import unique model definitions once, validate placement references, metric transforms, context references and semantic region data; reject invalid content without publishing partial scene. Reuse M059 storage/index where appropriate; do not make every decorative patch a simulation entity by mandate. No second mutable authority. Avoid per-placement overlap queries inside a large atomic initialization scope. Static content and mutable model state remain distinct.
- Reuse registered color/depth sprites and existing camera/atlas/frame preparation. Select conservative visible candidates before recurring submission, accounting for visual extents and oblique projection; do not cull solely by ground-plane viewport. Shared assets resident once, no dynamic atlas paging. No renderer-specific terrain path unless demonstrated necessary.
- Model elevation remains available for presentation and depth. Demonstrate authored stair/transition registration with existing model positions and a scripted character path; no runtime inference from terrain pixels or geometry, no new elevation subsystem. Exact overhead and oblique are separately produced compatible profiles, not freely interchangeable camera elevations.
- Geography Bench is a parallel authoring deliverable; do not implement a second bench or DSL here. Align resolved exchange contract with that milestone before ready. Use genuine produced packages at explicit producer pin; no new producer features presumed.

## Scope and exclusions
Resolved content ingestion, shared asset registration, planar semantic data access, conservative visibility selection and representative runtime evidence. Exclude authoring algorithms, navigation execution, multistory gameplay, terrain deformation, procedural runtime generation, gravity, automatic support, streaming, persistence and legacy migration.

## Acceptance and material obligations
- AC-01: Valid resolved content loads with shared definitions, correct registration and atomic failure for invalid references/transforms.
- AC-02: Authored material regions, binary restrictions and connections survive ingestion, including overlapping context identities without aliasing; no inferred terrain elevation.
- AC-03: Visible terrain and independent objects compose correctly with existing renderer in overhead and oblique profiles; conservative selection retains edge-visible sprites.
- AC-04: Representative flat mixed-material terrain and cliff/stair composition with scripted character traversal demonstrate correct registration and depth, with no terrain geometry subsystem.
- AC-05: Large repeated-model landscape characterizes retained memory, candidate counts, visible submissions, GPU resources and warmed recurring allocations; no timing gate.
- DOC-01: Operative runtime content contract, commands, limitations and milestone/ledger reconciliation.

## Validation
Release build and focused durable headless integration tests for invalid references, negative coordinates, overlapping contexts, region boundaries, sharing and no partial publication. Native offscreen captures on existing Windows GPU for overhead and oblique profiles, compare conservative selection with unculled reference at viewport edges; inspect character registration and depth. Characterize representative 10k/100k placements where meaningful, local candidate counts and retained memory, warmed allocation paths using existing BenchmarkDotNet MemoryDiagnoser or direct allocation measurement; report actual workload and environment. No unrelated input/audio smoke, cold starts or blanket test repetition. Follow greenfield validation and performance policy.

## Required authority and readiness
Follow AGENTS.md, docs/greenfield/engineering.md, spatial.md, multimedia.md, validation.md and performance.md. Owner decision 2026-12-27 recorded in research documents supersedes earlier terrain elevation proposals. Existing Windows .NET and SDL execution route documented by M059/M054; no new host provisioning. Ready authorizes scoped implementation. Follow the binding [exchange v1 contract](../greenfield/terrain-content.md).

## Planning reconciliation — 2026-12-27
M063 bench reserved in draft PR #40; exchange v1 is binding in terrain-content.md. Bench DSL is outside runtime.

The shared exchange document supersedes the preliminary format seed.

Source review: PhysicalScene.Instances currently allocates and detaches all bodies, then projects; it is a demo, not a scalable terrain submission path. Recommend immutable static placement catalog plus sparse X/Z index of conservative visual extents (or equivalent), reusable query/submission buffers, no full population walk on ordinary local views. Use actual produced sprite bounds and camera projection; if using world-space bounds, prove they enclose rendered coverage including offsets and yaw. Compare selected vs unculled image for edge cases. Keep mutable simulation bodies separate. M059 fixture production already supports 90 and 35 degree profiles at 40 px/m; reuse existing producer workflow, not necessarily its barricade assets. Target zero recurring managed B/frame for warmed selection and preparation including caller; justify any exception with explicit budget. Measure 10k and 100k static placements with same local view and shared small asset set; report candidate counts, submissions, retained capacity and bytes. Use MemoryDiagnoser for isolated hot path, integrated direct allocation measurement for frames. Native commands follow existing spatial contract and GPU backend; one available backend sufficient unless renderer itself changes. No timing threshold.

Readiness review: architecture and scope coherent; existing Windows producer and native capture routes documented by M059. M063 is not a prerequisite: create genuine producer packages and hand-authored resolved v1 manifests as fixtures. No independent host execution by planner. Review accepted for execution; ledger seeded. Keep M063 snapshot synchronized if consequential contract changes are needed. No new human approval gate; native captures are planner review evidence.

## Delivery — 2026-12-27
Implemented on the planning branch; acceptance evidence, decisions and limitations are in [the ledger](../../.execution/M062.md), the runtime contract in [terrain content](../greenfield/terrain-content.md). Review findings F01 and F02 corrected 2026-12-27; planner re-review pending.

## Planner closure — 2026-12-27

All obligations accepted, including F01/F02 and combined M061/M062 verification at 63e829d. M063 exchange v1 unchanged. See execution ledger for evidence and limitations. Authorized for merge.
