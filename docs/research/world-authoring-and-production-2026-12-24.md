# World authoring and production — 2026-12-24

## Status and premise

Owner-agreed conceptual research for Zombie survival and Farm-Punk. The runtime world is sprite-based 2D with registered physical metadata, not a voxel or 3D scene renderer. Build on [terrain](metric-scene-and-terrain-2026-12-19.md), [physical scene](physical-scene-instances-2026-12-19.md), [asset integration](asset-bench-integration-2026-12-19.md) and source-integrated engine architecture. Reduce the complexity of iterative large-world design through architecture, workflow and tools, not comprehensive automatic design algorithms.

## Geographic intent and terrain

Persistent geographic maps provide starting context and constraints, e.g. elevation, surface materials, water, infrastructure and land use. Map types are game-extensible; no fixed taxonomy or format. Hybrid intent-first and explicit patch composition is supported conceptually; resolved compatible sprite terrain composition is definitive physical state, not an independent arbitrary heightfield. Hard constraints and preferences can guide authoring; report unsatisfied constraints. Local refinement and protected placements should respect existing boundaries. Scene requirements may inform terrain intent, without prescribing a solver or runtime terrain modification.

## Programmatic authoring and materialization

Use programmatic authoring to initially populate maps and compose terrain, vegetation, scenes and gameplay content. One-off generation code need not persist as authoritative source once its output is materialized; reusable utilities may persist. Important locations such as villages and POIs are explicitly materialized into editable chunked subregions. Less important areas may retain programmatic descriptions. Programmatic areas can later be materialized for refinement. Materialization establishes an authoring boundary: subsequent geographic intent changes must not silently overwrite explicit content. Report conflicts and let the author explicitly revise intent or recompose affected content. No mandatory permanent synchronization of procedural sources and materialized content.

## Production

Resolve retained programmatic descriptions at production time, not during ordinary gameplay. Distinguish editable authoring materialization from runtime production. Produce explicit game-ready content with resolved asset dependencies and physical metadata so actual resource, storage, spatial, navigation and performance requirements can be assessed and the world reviewed before gameplay. Runtime generation is not an initial requirement. Support incremental production of affected content and relevant boundary/dependency validation where warranted by actual costs; no prescribed dependency graph or cache format.

Authoring chunks manage editing, storage, review and validation scope; they do not prescribe runtime spatial partitioning, asset residency, simulation fidelity, entity ownership or persistence boundaries. Geographic regions may span chunks.

## Authoring support and limits

Provide reusable primitives for geographic map access, spatial queries, asset/prefab placement, footprint and overlap checks, terrain compatibility, materialization, chunk inspection/editing and sprite-based preview. Reuse produced physical metadata rather than manually duplicating collision and perception maps where possible. Game prefab and initialization semantics remain game-owned. Agents remain responsible for world design. Candidate validation includes terrain continuity, placement, navigation, asset dependencies, gameplay initialization, performance and visual composition; no blanket validation gate or mandatory complete generation algorithm.

Exact geographic map representation, chunk format, authoring APIs, production output, incremental dependency mechanism and tool implementation remain open. Research only; no implementation authority or milestone changes.
