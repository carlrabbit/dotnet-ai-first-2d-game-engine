# Terminology

## Authority

This document is authoritative for project vocabulary.

## Core terms

| Term | Meaning |
|---|---|
| Canonical asset candidate | Game-local structured promotion subject binding a stable candidate ID to exact source-relative bytes/hash, typed media selection, promotion-relevant proposal data, variants, and a deterministic fingerprint. |
| Promoted asset generation | Immutable fully validated project-local set of approved definitions, derivatives, recipes, provenance, and hashes selected by one atomic current-generation record. |
| Asset curation draft | Operational workbench state selecting one current canonical candidate, variant and typed corrections for preview before an explicit durable v2 decision. |
| Asset materialization subject | Canonical candidate/variant/corrections plus M047 recipe identity used to prove preview, decision and promotion-plan equivalence. |
| Asset preview bundle | Disposable authoring bundle containing exact raw/processed candidate media, hashes and projection inputs for one materialization subject; never promoted authority. |

| Term | Meaning |
|---|---|
| Agentic engine | A game engine designed so AI agents can implement, validate, inspect, and iterate through structured interfaces and evidence. |
| Headless-first | Core engine capability operates through CLI/API workflows without requiring a graphical client. |
| Artifact-first | Commands produce machine-readable and reviewable evidence. |
| Stable ID | Durable identity independent of filename, display name, hierarchy position, or visual coordinates. |
| Scenario | Deterministic runtime validation with authored inputs, assertions, and artifacts. |
| Content | Authored non-code project data, including scenarios, assets, maps, entity definitions, visual definitions, and review decisions. |
| Generated artifact | Reproducible output derived from source content or code. |
| Entity definition | Authored reusable defaults for runtime entity composition. It is not a runtime entity. |
| Spawn | Authored request that combines a definition ID, spawn ID, runtime entity ID, source context, and bounded overrides. |
| Runtime entity | Stable mutable runtime identity plus typed components. |
| Static map object | Authored map content projected into static world or rendering data without runtime entity lifecycle. |
| Component | Typed runtime state owned and mutated by the runtime. |
| Simulation world | Optional authoritative runtime capability containing persistent entities, explicit regions, semantic time, activities, reservations, commands, and factual events. |
| Region | Durable logical partition inside one simulation world; it is not an independent world. |
| Simulation instant | Canonical integer-microsecond point on the authoritative simulation timeline. |
| Activity | Explicit mode-independent semantic work state with actor, stage, progress, revision, status, and causal identity. |
| Reservation (legacy) | Authoritative, deterministic claim over a contested entity, quantity, or capacity owned by an activity in the legacy engine. For greenfield, see coordination claim. |
| Coordination claim (greenfield) | Optional typed exclusive or quantity claim in an authored coordination domain, acquired through live admission; not an inherent restriction on world access. |
| Structural corridor (greenfield) | Derived route through connected navigation areas and portals; not an authored traffic lane or predictive congestion map. |
| Local locomotion (greenfield) | Author-selectable movement mechanism providing guidance-relative steering, separate from strategic routing and authoritative physical resolution. |
| Scheduled trigger | Persistent future simulation input with a due instant and guards; it is not a factual domain event. |
| Abstract executor | Optional discrete-event strategy that advances semantic activities through shared commands without detailed pathfinding. |
| Region fidelity | Authoritative persistent choice of `detailed` or `abstract` execution for a region. |
| Materialization | Transactional conversion of abstract semantic state into deterministic valid detailed spatial state. |
| Behavior module | Code that reads immutable snapshots and emits intents rather than mutating stores directly. |
| Spatial module | Capability that interprets spatial components and static world data without owning entity identity. |
| Spatial query | Read-only deterministic query over compatible spatial entity state. |
| Trigger | Non-solid entity-owned spatial volume that emits entered/exited transitions. |
| Interaction intent | Explicit request by an interactor to select and begin an eligible interaction. |
| Visual definition | Authored presentation-only definition containing asset regions, anchors, sizes, layers, ordering, and tint. |
| Render projection | Deterministic read-only conversion from authored content and immutable runtime state into backend-neutral render items and commands. |
| Game project manifest | `agentic2d.project.json`; portable game/product truth, independent of engine acquisition. |
| Game workspace manifest | `agentic2d.workspace.json`; checkout composition, acquisition, area policy, and generated artifacts. |
| Engine acquisition provider | Built-in source provider that supplies an engine to a workspace. |
| Unified run manifest | Central `run-manifest.json` that references rather than duplicates subsystem evidence. |
| Debug client | Optional graphical adapter for inspection. It is not runtime authority. |
| Structural render evidence | Backend-neutral JSON render frame, item, command, binding, and diagnostic artifacts. |
| Screenshot evidence | Explicitly captured PNG review evidence; not cross-platform semantic truth. |
| Human review gate | Milestone-scoped subjective/perceptual acceptance for an output automation cannot fully judge; never a substitute for machine validation. |
| Simple review experience | One milestone-owned scenario or review shard that starts near the state under judgment and requires at most two deliberate content interactions before Accept/Reject. |
| Review Workbench | Small engineering/debug UI presenting one simple review question, the actual content/demo, and `Restart`, `Reject`, `Accept`; it is not a general manual-test framework. |
| Shared asset home | Machine-local authoring infrastructure for raw sources, reusable discovery, annotations, and disposable generated evidence; never game or runtime authority. |
| Engineering host | Platform-neutral `Agentic2D.Engineering` authority for suites, receipts, fingerprints, process execution, review state, and platform evidence. |
| Native launcher | Thin Bash or PowerShell 7 adapter that forwards an `eng/` command to the engineering host. |
| Platform verification | Evidence-bound report for one supported development host; a compile alone is not support proof. |
| Discovery profile | Deterministic observed facts and conservative image/audio proposals for one source fingerprint. |
| Asset campaign | Game-local relevance and presentation proposal overlay that references, but does not mutate, a shared discovery profile. |
| Workbench session | M029 asset-provider resumable review context containing canonical campaign state, durable asset decisions, and operational input/alias references; not the generic M038 simple review model. |
| Workbench alias | Ephemeral M029 session/list-generation numeric convenience reference; never durable authority. |
| Approved asset | Project-local presentation authority materialized from current reviewed decisions with processing and source provenance. |
| Debug runtime | Development representation optimized for inspection and diagnostics. |
| Packaged runtime | Future release representation optimized for compactness and performance; not yet implemented. |
| Support envelope | Versioned fixture, host/runtime, scale, budget, and known-limit declaration for a bounded readiness claim. |
| Soak | A sustained deterministic or supervised session that records target/completed duration, trends, checkpoints, and early termination. |
| Campaign | A versioned matrix of deterministic stress, fault, compatibility, or soak cases with resumable receipts and an aggregate verifier. |
| Fault injection | Explicit deterministic test composition at an approved infrastructure boundary; disabled by default and never gameplay authority. |
| Reproduction bundle | Portable bounded evidence containing the seed, input/checkpoint, failure signature, environment, and exact run/verify command. |
| Readiness decision | The M035 evidence-gate decision: `ready`, `ready-with-declared-limitations`, or `not-ready`. |
| Player composition | The player-facing application/UI client over shared engine-owned foundations; it does not expose diagnostics-only services. |
| Diagnostics composition | The engineering inspection client over the same shared foundations; it may expose internal health, artifact, and fault concepts. |
| WorldId | Internal save provenance identity shared by a world and its rotating autosaves; it is not a player-visible world hierarchy. |
| Blocking defect | A supported-envelope corruption, duplication/loss, ownership leak, deterministic divergence, unreproducible crash, persistent progress failure, failed campaign, or unusable critical diagnosis. |
