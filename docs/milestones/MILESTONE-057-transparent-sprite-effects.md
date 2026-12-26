# Milestone — Transparent Sprite and Effect Rendering

**ID:** M057
**State:** draft
**Type:** feature

## Goal and scope
Extend accepted M055 in Engine.Multimedia with transparent registered sprite playback and efficient submission of independently positioned effects. Particle evaluation is primarily offline authoring; game-authored C# distributes runtime effects such as rain. No generic emitter, particle lifecycle framework, imported emitter behavior, runtime voxel geometry, simulation dependency, lighting or general physical material transparency. Preserve M054/M055 opaque binary coverage, depth, recolor, animation and resource ownership. No legacy edits.

## Authority and dependencies
Base planning/2026-12-10-game-led-engine-pivot, accepted PR #33 merge 809e939235469f2fba7543a080d631fe3c687b14. Follow greenfield engineering, multimedia, performance and validation contracts. M056 parallel simulation work is independent; coordinate shared files. Sprite bench issue #38 requests baked effect production; current pin e6aa0e994b4fd7b61f200fc6ac11a19c75992e5d. Do not depend on issue completion or invent its future schema. Use compact explicitly identified synthetic registered animation fixtures and genuine existing particle visual resources where useful; no upstream changes. Integrate actual baked output in a later bounded change when contract exists.

## Technical proposal
Introduce prepared immutable transparent visual resources with straight-alpha sRGB RGBA, crop registration, frame times/durations, view/orientation and scale conventions. Reuse M055 timeline sampling and projection where applicable, without weakening physical package validation. Caller supplies position, scale, facing, selected frame or playback time, opacity and stable identity; no per-instance texture duplication. Game owns effect spawn/movement/expiration. No automatic offscreen ticking. Standalone and registered effects can share presentation time and origin with opaque sprites; no new anchor or compatibility framework.

Use opaque depth-writing pass followed by transparent pass, strict greater depth test against opaque buffer, no transparent depth writes, stable far-to-near sorting with deterministic ties. Representative instance depth for flattened effects, same camera basis and common depth normalization including both opaque and transparent submissions. No claim of exact per-pixel interleaving or preview parity when unrelated objects intersect flattened effects. Preserve ordinary opaque tie behavior. Partial alpha including values below 0.5 must survive; zero alpha contributes nothing. Define source-over in linear light with correct straight/premultiplied conversion and final sRGB encoding; preserve opaque-only output bytes. Existing target is R8G8B8A8Unorm and shader writes encoded RGB, so merely enabling fixed-function blending would blend in encoded space. Investigate sRGB target or linear intermediate and final conversion; choose based on actual SDL support and readback evidence on both backends. Avoid unnecessary full-frame work for opaque-only frames. Reuse existing atlas/preparation patterns, separate effect resources where justified; maintain sorted order across resources without per-effect draw calls. Resource ownership and cleanup on failures remain explicit.

## Proposed acceptance obligations
- AC-01: prepared transparent resources, registration and playback using existing conventions; validate invalid input and preserve physical importer invariants.
- AC-02: native alpha composition and opaque occlusion with deterministic order and common depth mapping, including mixed scenes and empty passes.
- AC-03: game-controlled runtime effect submissions and registered animated effects; demonstrate rain-like distribution and one baked-style animated effect without generic emitter execution.
- AC-04: reusable frame preparation and submission; zero recurring managed allocations after capacity establishment for declared hot paths, including caller workload; report retained capacity and GPU resource/transfer sizes.
- AC-05: affected native D3D12/Vulkan regressions, offscreen and interactive presentation, cleanup and failure diagnostics.
- DOC-01: operative multimedia contract, commands, limitations and future producer integration boundary.

## Validation proposal
TUnit integration-first. GPU readback against independent CPU linear source-over reference for partial alpha, overlapping differently colored effects, zero alpha, opaque foreground/background, equal-depth opaque precedence, stable transparent ties, mixed depth extents, crop/scale/rotation and frame selection. Explicitly define rounding tolerance before ready. Verify opaque-only byte equivalence and affected M055 recolor/composition. Test repeated capacity reuse, invalid frame recovery and native resource release. Representative 1000/10000 effects plus mixed opaque scene; characterize 100000 only if useful, not a game requirement. BDN MemoryDiagnoser and sustained workload attributed allocations; timing descriptive on shared machine, no FPS gate. Record draw calls, texture/instance bytes, capacity, native submission and fence timing separately. No unrelated input/audio smoke gate unless affected. Evidence under artifacts/greenfield; no mandatory human review.

## Readiness gaps
Planner has inspected current SpriteRenderer pipeline and sprite.hlsl, producer contract and engineering policies, but not full RenderTarget/readback/presentation, frame preparation and shader compiler paths or actual current particle fixtures. Resolve concrete color-space strategy, target alpha semantics, fixture provenance and exact verification tolerance before ready. Check pinned guide planning requirements and parallel milestone allocation before finalizing. Native feasibility remains implementer verification; no native execution performed by planner. No implementation authorized by this draft.

## Ledger
.execution/M057.md
