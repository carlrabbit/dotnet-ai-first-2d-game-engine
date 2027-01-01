# Greenfield technical architecture discussions

## Owner decision — 2026-12-27: planar geography and model elevation

Geography is a flat X/Z plane. Geographic elevation, slope and seam constraints are authoring inputs only; resolved terrain is registered model placements plus authored material regions, binary navigation restrictions and explicit connections. Model Y remains meaningful for placement and rendering, including floors, bridges and tunnels. Navigation is planar within an applicable context; distinct contexts may share X/Z, and connections express traversal without geometric slope inference. Context identity and traversal implementation belong to the navigation milestone. No runtime terrain heightfield, elevation/slope lookup, support-surface reconstruction or elevation-banded obstruction maps. Earlier conflicting terrain elevation/support proposals below are superseded; general model placement elevation remains unchanged.


Updated 2026-12-25. Planning research, not operative implementation authority. See [implementation transition](engine-implementation-transition-2026-12-24.md) and [research index](../RESEARCH.md). Record owner-agreed directions, open engineering choices and subsequent revisions here; link detailed notes rather than duplicating conceptual research. Status is discussion maturity, not milestone readiness.

| Topic | Status | Next decision |
|---|---|---|
| State authority and storage | Direction established | Typed heterogeneous stores; sparse-set candidate only; exact layout and technology open |
| Mutation and atomicity | Agreed 2026-12-25 | Controlled immediate and staged atomic writes; concrete commit mechanism open |
| Observability and agentic testability | Agreed 2026-12-25 | Exact scoped attributable transitions; implementation and performance evidence open |
| Concurrency and execution coordination | Agreed 2026-12-25 | Required exclusive, parallel evaluation and partitioned mutation modes; dependency scheduling; concrete implementation open |
| Capability authoring and composition | Agreed 2026-12-25 | Typed composition, reusable operations, access contracts and discovery; concrete APIs open |
| Activity execution | Agreed 2026-12-25 | Typed graphs, persistent continuation, event-driven execution and interruption; concrete implementation open |
| Temporal execution and fidelity | Agreed 2026-12-25 | Full fidelity and DES; causal coordination and atomic handoffs; statistical fidelity out of scope |
| Physical scene and spatial representation | Agreed 2026-12-25 | Metric authority, specialized spatial views, sparse indexing, obstruction composition and kinematic movement |
| Persistence — concrete technical design | Agreed 2026-12-25 | SQLite, revision-based blocks, consistent checkpoints and reconstruction |
| Renderer and multimedia | M054 delivered and accepted 2026-12-25 | [Operative contract](../greenfield/multimedia.md); later appearance, streaming and game integration open |
| Authoring benches and human review | Agreed 2026-12-25 | Concrete domain boundaries, production contracts and review manifest details open |
| Engineering and guide adaptation | Established operative authority | [Greenfield engineering](../greenfield/engineering.md); PR #30 guide adoption and M054 delivery |

## Agreed: state mutation and observation — 2026-12-25

Build on [core state authority research](core-state-mutation-and-observability-2026-12-20.md). One logical authority with heterogeneous typed stores; ordinary entity attributes may use sparse sets, not a selected storage implementation.

- Controlled immediate mutations for ordinary simulation updates and staged atomic mutations for interdependent operations share the same authority and observation contract. Immediate writes commit individually; staged operations publish all or none. Neither requires manufacturing semantic commands for ordinary system updates.
- Instrument the controlled storage/commit boundary automatically, not gameplay algorithms. Attribute committed changes to subject/state address, origin, simulation time, commit and relevant ordering/correlation. Support component and field-level observation, lifecycle and specialized store changes. Distinguish rejected operations and no-ops from actual committed changes.
- Exact scoped subscriptions capture every relevant committed transition, including repeated writes to the same field across commits; do not silently sample or collapse them. Internal uncommitted staging is not authoritative history. Atomic commits expose no partial success. Observers cannot reenter authoritative writes; enabling observation must not change simulation outcomes.
- Observation capability is mandatory; recording and retention are selective. Avoid detailed payload allocation, serialization and history retention when not requested. Bulk mutation optimizations must preserve exact subscribed evidence. Benchmark representative observed and unobserved workloads.
- Do not expose unrestricted writable references or backing storage to gameplay authors. Prevent mutable reference/collection aliasing from bypassing authority; read-only references require appropriate lifetime and immutability guarantees. Generated descriptors and analyzers are candidates, not selected requirements.
- Direct C# integration tests arrange state, execute actual gameplay, assert final state and exact transitions/invariants as relevant. Permanently test mutation coverage, rejected atomic operations, repeated transitions, specialized stores, observer isolation and lossless exact subscriptions. Prefer structural invariant enforcement where possible; observations complement it.

Open: exact typed APIs, state equality and value lifetime rules, atomic commit/rollback across stores, subscription implementation/library, generator scope, bulk mutation design and performance budgets. No compiled prototype or benchmark evidence yet.

## Agreed: authoring benches and human review — 2026-12-25

Supersedes the comprehensive game workbench and Blazor/WASM candidate direction in [game-led engine pivot](game-led-engine-pivot-2026-12-10.md) and earlier workbench research. A bench is an AI-first domain-specific toolset preparing source input artifacts for the engine and games, with reusable authoring primitives, knowledge, production and validation. A GUI is not a defining requirement. Agents use source, CLI and APIs; benches may produce review artifacts instead of dedicated human interfaces.

- Sprite modelling and audio production are independent bench projects; other authoring benches (e.g. geography, world composition, game rules) belong in the engine repository. Exact domain boundaries and artifact formats remain open.
- Runtime inspection, simulation experimentation, benchmarking and testing are engineering tools, not authoring benches by default. They may also produce review artifacts.
- The Review Bench is the deliberate human-first exception: low-ceremony web presentation of ordinary assets (images, animation/video, audio, reports, documents), notes and progress tracking. Gameplay itself is reviewed in the game, not embedded in the Review Bench. No enforced review workflows, mandatory preview acknowledgement, correction-cycle machinery or milestone transition authority.
- Development UI is separate from game UI; neither depends on the other's UI framework. TypeScript/browser technology is preferred for human-facing development UI; Bun is a candidate for tooling. Authoring technology is domain-appropriate, including C# where engine semantics matter. No universal bench SDK, common artifact format or mandatory GUI. Blazor and .NET WASM are no longer preferred or required.
- Renderer evaluation is informed by bench production contracts and authoritative review/validation needs, not by a requirement to embed a game renderer in a web editor. Exact capture/preview mechanisms remain open; see agreed renderer and multimedia direction below.

### Agreed follow-up: SDL3 and bench integration — 2026-12-25

- Distinguish interactive game execution, offscreen multimedia execution and graphics-independent headless simulation. These are execution configurations, not prescribed executables. Reuse authoritative gameplay and rendering functionality where applicable.
- Expose engine rendering programmatically through C# and CLI entry points where useful: asset, prefab, region and simulation-state previews, diagnostic overlays, configurable resolution and frame capture. Audio memory mixing supports review evidence. Concrete APIs and capture formats remain implementation choices.
- The Review Bench consumes ordinary media and reports, a minimal file-backed review manifest, durable notes and progress tracking. It has no SDL3 or live engine API dependency; gameplay review occurs in the native game. Consider independent, project-agnostic ownership; repository placement remains open.
- No persistent engine server, IPC protocol, shared TypeScript rendering library or browser renderer is required. Offscreen execution still requires a functioning GPU backend; headless simulation does not. Verify capture and audio mixing during implementation.

## Agreed: renderer and multimedia — 2026-12-25

Native desktop games only; browser games and WASM compatibility are not selection requirements. This supersedes the open backend selection in [runtime/rendering evolution](runtime-rendering-and-distribution-evolution.md). MonoGame and SDL3 GPU were compared; select SDL3 for explicit GPU control, independent offscreen invocation, readback and multimedia integration. This is a capability-based decision, not a measured performance ranking.

| Responsibility | Selected direction |
|---|---|
| Graphics | SDL3 GPU |
| Windowing and device input | SDL3 |
| Audio playback and mixing | SDL3_mixer |
| Managed bindings | [edwardgushchin/SDL3-CS](https://github.com/edwardgushchin/SDL3-CS), initial binding family |
| Shader production | Offline SDL_shadercross toolchain |
| Extended-2D renderer | Engine-owned C# implementation |
| Input mapping | Small shared typed C# facility; game-specific actions and interpretation |

- Consume bench-produced registered color/depth sprites, layers and sampled animation; preserve extended-2D restrictions in [appearance research](extended-2d-appearance-2026-12-19.md). Custom fragment depth and instanced batching are intended mechanisms, not yet verified implementations. No runtime voxel/mesh pipeline or mandatory generic graphics/backend abstraction.
- Same rendering capability for interactive gameplay and independently invoked offscreen image/frame capture; no browser embedding requirement. Headless simulation does not initialize graphics. Offscreen GPU execution still depends on device availability. Support programmatic scene/camera control, readback and pixel-level validation. SDL3_mixer memory mixing is useful for audio evidence without an output endpoint; simulated noise remains independent.
- SDL handles keyboard, mouse, gamepad and text/IME facilities. Keep native events inside platform integration. Separate device state/events, typed mapping, contextual game interpretation and presentation versus authoritative gameplay. Preserve discrete transitions between simulation updates, continuous control intentions and accumulated deltas; distinguish OS, presentation and semantic simulation clocks. Player and autonomous actors use common gameplay capabilities, not emulated hardware input. Synthetic input and direct semantic invocation support tests. Exact action sets, remapping UI, gamepad product scope and visual picking mechanisms remain open.
- Prefer pinned compatible managed/native packages and report loaded native versions for diagnosis. No custom SDL bindings or abstraction solely to switch binding families. Verify actual GPU/input/mixer API coverage, event union ABI, marshalling, resource/callback ownership, package/native alignment and shader compilation during real implementation. NativeAOT is not established by this evaluation.
- No competing disposable prototypes required. Establish retained production functionality and representative correctness/performance evidence in the first relevant implementation milestones.

Evidence limitations: documentation and package/API comparison, not a complete binding source/ABI audit or executed GPU/audio/input benchmark. Exact package versions, backend configuration, depth encoding, batching, texture residency, transparency, capture and input API details remain open. No legacy renderer migration obligation.

## Agreed: concurrency and execution coordination — 2026-12-25

Workload-appropriate concurrency is a foundational requirement, not a speculative extension of a serial engine. Anticipated zombie populations, spatial fields, movement, autonomous characters, needs, crops and production justify genuine concurrent simulation. Distinguish required target mechanisms from milestone sequencing and implementation optimization.

- Required execution modes: exclusive authoritative execution for interdependent operations; parallel read-only evaluation against safe read views; parallel partitioned authoritative mutation with enforced exclusive partition access. Partitions may be storage-, entity- or domain-based, not necessarily geographic. Default to exclusive execution when safe independence is not established.
- Dependency-based scheduling and explicit state access declarations are required. Coordinate component and specialized-store accesses, transitive capability dependencies, semantic ordering, temporal requirements and completion boundaries. Access conflicts alone do not determine semantic order. Avoid a manually maintained universal update loop.
- Coordinate periodic, scheduled, requested and reactive work under common execution authority and semantic time; schedule reactive work explicitly rather than permitting arbitrary reentrant mutations. Coordinator does not own domain algorithms.
- Asynchronous background execution is required. Use appropriate subsystem-owned stable inputs/read views, synchronization, version validation or advisory results with feasibility rechecks. No universal world snapshot requirement.
- Preserve exact scoped observations across workers, including attribution and causal/per-stream ordering. Worker-local buffers are a candidate; delivery may occur at synchronization boundaries without losing committed transitions. Do not manufacture global chronological ordering of independent mutations. Preserve atomic publication and prevent observers from mutating authority.
- Semantic determinism: repeatable isolated tests, defined conflict resolution and scheduled ordering, controlled random seeds where relevant. Do not let thread arrival accidentally resolve gameplay conflicts. No requirement for identical ordering of independent changes, cross-fidelity equivalence, cross-platform bit identity or complete deterministic replay.
- Provide controllable serial execution for tests and diagnostics, plus actual concurrent integration/stress tests, partition variation, access enforcement and meaningful outcome comparison where independence is promised. Serial tests alone do not prove concurrency correctness.
- Standard .NET concurrency facilities are the architectural basis. Optimistic concurrent transactions, lock-free authoritative storage, custom worker infrastructure and engine-wide deterministic replay are not established requirements.

All three execution modes and dependency scheduling are required target functionality, not optional future optimizations. Exact milestone allocation remains open; do not interpret this as a serial-only core with speculative extension points. Open implementation choices: partition granularity, scheduling graph/algorithm, worker allocation, batching, access declaration/enforcement and transitive composition, observation buffering, subsystem consistency mechanisms and performance budgets. No compiled or benchmark evidence yet.

## Agreed: first multimedia delivery — 2026-12-25

Owner approved preparation of the Extended-2D Multimedia Foundation as a retained greenfield milestone in parallel with core planning. Scope, initial provider-contract findings, draft obligations, verification design and readiness gaps are recorded in [multimedia milestone preparation](multimedia-milestone-preparation-2026-12-25.md). Use the delegated greenfield baseline below; reconcile concrete shared configuration before ready. Subsequently delivered as M054 and merged via PR #31; see delivery reconciliation below.

## Delegated greenfield repository baseline — 2026-12-25

Owner delegates repository baseline and layout decisions to planning; no separate owner approval needed for ordinary engineering choices. The tracker had not selected a concrete layout. Planning selects a common new implementation root `engine/` (temporary coexistence with legacy root projects), with `engine/Engine.slnx`, `engine/src/`, `engine/tests/`, `engine/benchmarks/` and scoped build/package configuration as needed. Use direct .NET commands, TUnit integration-first tests and BenchmarkDotNet where appropriate. Project boundaries follow actual dependencies: multimedia has no simulation or legacy references; core has no SDL dependency; a native host composes them later. No empty speculative projects or universal abstraction. Keep game and bench organization open until their delivery requires it. This is a planning choice, adaptable with evidence, not a permanent directory naming requirement.

Retain legacy files and existing authority for legacy work until coordinated retirement; no migration or compatibility requirement for the new engine. Explicitly scope new operative authority and engineering commands before implementation, including inherited MSBuild settings, guide adaptation and validation exceptions. Parallel milestones must share this baseline and avoid conflicting edits to common files; first accepted baseline establishes shared configuration, later Git-native handoffs reconcile against it. No standalone infrastructure milestone required. No deletion, move or implementation authorized by this research entry.

## Agreed: capability authoring and composition — 2026-12-25

Build on [capability composition](capability-oriented-gameplay-composition-2026-12-20.md), [gameplay vocabulary](items-and-gameplay-vocabulary-2026-12-20.md) and [activity research](activities-and-semantic-commands-2026-12-20.md).

- Typed C# definitions compose meaningful reusable capabilities; separate shared immutable definitions from individual runtime configuration and state. Validate dependencies and compatibility during content production; diagnose missing capabilities rather than silently adding them.
- Capability implementations remain ordinary C# with state, operations, queries, constraints and optional recurring/scheduled behavior. No universal capability interface, inheritance hierarchy, ontology or separate execution framework.
- Public semantic commands establish execution/mutation scope; reusable semantic operations compose within that scope without nested dispatch or independent commits. Interdependent operations share atomic staging and publication; preserve common observation and authority.
- Declare access at operation level, compose transitive dependencies, resolve before scheduling or declare a safe envelope for dynamic dependencies. Enforce actual access at runtime; source generation may assist structural plumbing, not infer arbitrary domain semantics.
- Require machine-readable capability discovery derived from registered functionality, with deliberately authored semantic guarantees, configuration, applicability, dependencies, operations, outcomes, examples and tests. Distinguish development-agent discovery, runtime registration and subjective gameplay AI opportunity discovery; no omniscient knowledge leak.
- Support authored composition, per-instance configuration, state-dependent availability, relationship-provided functionality and controlled runtime attachment/removal. Do not equate temporary infeasibility with capability removal. No arbitrary runtime executable-code loading requirement.
- Reusable capability tests establish semantic guarantees; composition tests cover invalid definitions, atomic failure, access enforcement, concurrent conflicts and game-specific rules without duplicating all underlying tests.
- Capability applicability, operational feasibility and game-specific knowledge/valuation remain distinct. Domain-restricted estimates where reasoning-relevant; no universal planner or hypothetical world.

Exact APIs, registration/catalog format, dynamic attachment lifecycle, access descriptor implementation and storage remain open. Examples are illustrative, uncompiled; no benchmark evidence.

## Agreed: activity execution — 2026-12-25

Build on [activities and semantic commands](activities-and-semantic-commands-2026-12-20.md), capability composition and concurrent execution agreements. Activities coordinate character-bound work; intentions and plans remain distinct, and persistent world processes own their own progress and lifecycle.

- Require typed embedded C# executable activity graphs, shared immutable definitions and explicit authoritative continuation state. Compose semantic commands, queries/bindings, predicates, sequence, branches, progressing repetition, simulation-time and condition waits, reusable subactivities, controlled concurrent branches and structured cleanup. Custom primitives remain ordinary C#. No arbitrary jumps, external scripting language or general-purpose workflow engine requirement.
- Continuations retain definition identity, parameters, execution position, active subactivities, relevant local values/references, pending waits/wakeups, claims, cleanup obligations and lifecycle information sufficient for meaningful resumption. Use normal authority, observation and persistence; do not persist incidental runtime machinery or rely on .NET async state machines for simulation-time continuation.
- Event-driven advancement through the execution coordinator: scheduled wakeups, relevant state changes, operation completion and external requests. Register meaningful wait dependencies where possible; scheduled reevaluation otherwise. Bound advancement to prevent non-progressing loops monopolizing execution. No mandatory polling of all activities every tick.
- Independent character activities may execute concurrently subject to effective operation access and coordination. Explicit concurrent subactivities coordinate compatible work and completion; ordinary perception, metabolism and presentation need not become activity branches. Multiple actors contribute independently to shared domain-owned processes through semantic operations, not a parent activity owning participants.
- Treat interruption as normal gameplay. Distinguish completion, failure, suspension, cancellation and interruption policy; preserve committed effects, resolve remaining claims and cleanup explicitly and idempotently where appropriate. Cancellation is not rollback of completed work. Carried materials remain carried unless a separate semantic operation changes that state.
- Fidelity-aware primitives and, where needed, different activity decompositions support full and abstract execution under the established WET direction. Preserve meaningful continuation, identity and committed state during transitions, not identical graph positions or algorithms.
- Activities expose semantic presentation context and impact moments for animation/audio synchronization; gameplay progress and completion remain authoritative independently of playback, including headless and abstract execution.
- Require structured inspection of current node, bindings, active subactivities, waiting reasons, failures and cleanup; direct C# integration tests exercise actual progression, interruption, resumption, concurrent conflicts, persistence and fidelity transitions. Reuse operation access descriptors and semantic metadata; no universal activity planner.

Exact graph representation, concurrent branch/join and cancellation semantics, continuation serialization, wakeup registration, execution budgets and APIs remain open engineering choices. Illustrative examples are uncompiled; no benchmark evidence or milestone allocation established.

## Agreed: temporal execution and fidelity — 2026-12-25

Build on [simulation time and fidelity](simulation-time-and-fidelity-2026-12-20.md), concurrency, capability and activity agreements. One authoritative semantic clock, distinct from wall and presentation time; typed integer instants/durations (microseconds proposed). Coordinator advances gameplay; the clock itself does not execute it.

- Required models are full fidelity and abstract discrete-event simulation (DES). Full fidelity supports independent periodic frequencies, fixed steps, elapsed-duration updates, timers and event-driven work. Dedicated DES supports typed persistent scheduled requests, cancellation, rescheduling, invalidation, causal ordering, independent parallel execution and inspection. Scheduled requests are not factual events. No universal timer or tick implementation; retain WET.
- Conservative causality-aware coordination respects relevant advancement boundaries, state/access dependencies, temporal dependencies and execution ordering. Independent work may progress concurrently without unnecessary global synchronization; dependent work must not observe future state or skip relevant changes. No optimistic temporal rollback requirement.
- Assign fidelity at meaningful subject/responsibility granularity, not exclusively by region or whole entity. Game-authored selection policies, capability eligibility, dependency-aware selection, multiple detailed areas, anti-thrashing policies and explicit rejected/deferred transition reasons. Not every capability requires both models. Scheduling frequency alone does not determine fidelity.
- Atomic execution ownership handoff: establish boundary, advance source appropriately, prepare domain-authored target projection, validate, atomically publish representation and ownership, activate target continuation and invalidate stale work. Failed handoff retains valid source authority at the boundary. No duplicate progression or loss of committed facts, resources, identity or obligations. Projection is authoritative, distinct from subjective AI prediction; no universal interpolation or cross-fidelity behavioral equivalence.
- Real-time, accelerated, sleep/time skip and headless advancement share semantic time; speed and fidelity are independent policy choices. Pause freezes semantic advancement, not necessarily presentation or background preparation.
- Direct C# temporal testing/inspection supports advance-to/by, next eligible work and bounded condition-based advancement; exercise real execution, causal ordering, invalidation, mixed fidelity, transitions/failure, persistence and concurrent safety rather than synthetic step counts.

**Explicit scope correction:** statistical fidelity is a conceptual example of a possible later architectural extension, not a current requirement. Exclude statistical executors, interfaces, placeholders, registration, calibration, statistical validation/acceptance criteria and generalized interval coordination justified solely by that example. Design for actual full-fidelity and DES needs; avoid unnecessarily foreclosing later source-integrated extensions. No obligation to demonstrate a third model now.

Exact clock representation, scheduler algorithms, temporal descriptors, assignment representation, projection contracts and performance budgets remain implementation choices. No compiled or benchmark evidence; no milestone allocation or operative authority change.

## Agreed: physical scene and spatial representation — 2026-12-25

Build on [physical scene](physical-scene-instances-2026-12-19.md), [terrain](metric-scene-and-terrain-2026-12-19.md), [asset integration](asset-bench-integration-2026-12-19.md) and navigation/perception research. Extended 2D remains the boundary.

- Metric X/Z positions, Y elevation, centimetre position precision and free horizontal yaw. Typed spatial values; integer centimetres and higher precision movement accumulators are implementation candidates. Coordinate precision, index cell size, map resolution and sprite resolution are independent. No general pitch/roll or runtime voxel geometry.
- Separate authoritative pose, compact placement occupancy/support/clearance, binary movement and perception obstruction, terrain surface, spatial index, visual color/depth and picking representations. Shared immutable resolved physical asset definitions reference bench-produced registered facts; gameplay adds policy. No mandatory metadata for every asset or duplication of available physical dimensions. Verify current export schema before fixing importer contracts.
- Placement resolves support/elevation and pose, retrieves conservative broad-phase candidates, checks relevant transformed footprints/maps/elevation intervals and named interfaces, validates gameplay constraints, commits atomically and updates derived views. Independent physical instances and abstract inventory coexist; no mandatory transform hierarchy, automatic falling, stacking or support propagation. Pallet/cartons remain illustrative, not a game asset brief.
- Require sparse spatial indexing with local range/intersection queries, multi-cell objects, incremental movement updates, bulk static insertion, category queries and concurrency safety. Sparse uniform grid and conservative AABBs preferred candidates, not fixed algorithms. Index is derived, not authoritative; no dense world-wide occupancy requirement.
- Binary movement/perception maps have independent state-dependent contributions, including free yaw and dynamic articulation. Correct overlapping contribution removal and conservative obstruction rasterization without unintended traversable gaps. Reference counts or dirty-region recomposition are candidates. Asset-local and runtime map resolutions independent; game controls production and subsystem controls runtime representation.
- Resolved terrain model placements and planar material/restriction regions; authoring-only elevation and boundary compatibility. No runtime terrain elevation or slope queries. Storage follows actual workload. Ordinary sprite rendering; no runtime terrain mesh or dynamic terraforming requirement.
- Navigation owns local and large-world routing, connectivity, dynamic obstruction and actor-specific traversal policies; chunk-local grids and higher-level connectivity are candidates. Perception owns candidate discovery and sensory queries. Kinematic movement with obstruction checks, dynamic actor interaction and terrain-aware traversal; shared player/NPC semantics. Routes are advisory, actual movement revalidates feasibility. No general rigid-body solver or universal locomotion graph.
- Coordinate parallel queries, safe partitioned updates and conflicting placement/movement commits through existing authority. Derived representations must be consistent at gameplay dependency boundaries; stale advisory estimates permissible only with actual feasibility revalidation. No competing spatial mutation authority.
- Presentation consumes a derived projection; independent render partitions and sprite composition do not change physical identity or occupancy. Require visual picking resolving displayed contributions to meaningful gameplay identities/components; GPU identity buffer and CPU coverage/depth are candidates.
- Direct C# integration tests and machine-readable diagnostics for placement/support, conflicts, terrain continuity, routes, visibility, registration, free rotation, dynamic updates and concurrent commits. Review artifacts complement semantic tests, not replace them.

Exact coordinate encoding, map/import schema, index/rasterization algorithms, navigation structures, movement/crowd rules and picking implementation remain open engineering choices. Latest bench export schema not independently revalidated in this discussion; no implementation experiments or benchmark evidence. No milestone allocation or operative authority change.

## Agreed: persistence — concrete technical design — 2026-12-25

Refines [world residency and persistence](simulation-time-and-fidelity-2026-12-20.md). In-memory authoritative simulation with checkpoint persistence, not database-driven gameplay.

- Select SQLite as persistence container, with direct Microsoft.Data.Sqlite access rather than EF Core or relational domain modeling. Typed source-generated serialization preferred; MessagePack, System.Text.Json source generation and explicit dense binary encodings are candidates, not mandatory uniform codecs. Verify deployment compatibility and performance.
- Subsystem-owned persistence contracts: ordinary typed attributes automatically handled by stores; specialized authoritative stores explicitly capture, encode, restore and validate. Coordinator owns checkpoint consistency, publication and recovery. Persist meaningful identities, facts, relationships, knowledge, intentions, activity/process continuations, clock, pending DES work, reservations, fidelity ownership and relevant random state. Reconstruct derived indices, caches, presentation and executors.
- Separate immutable game definitions, produced initial world and mutable save state. Reference compatible content revisions rather than duplicate immutable assets. Full mutable records or deltas per store; preserve deletions and avoid resurrection of initial objects.
- Independent store-defined persistence blocks, not mandatory spatial chunks. Revision-based dirty tracking integrated with authoritative commits, independent of optional observation subscriptions. Track deletions as well as updates. Capture detached stable blocks at coordinated boundaries; serialize and write in background. Bound capture overhead. No general copy-on-write world or continuous mutation log.
- Incrementally prepare temporary checkpoint during gameplay. Prepared blocks may represent different instants and are not loadable as a consistent checkpoint. Explicit save pauses semantic advancement at a consistent boundary, reconciles pending work, synchronizes remaining dirty blocks and metadata, commits and safely publishes; retain previous valid save on failure, then resume or exit as requested. UI need not block. SQLite transaction consistency alone is insufficient for durable file publication; handle WAL/finalization and recovery explicitly.
- Require periodic consistent automatic recovery checkpoints separate from explicit player saves. Capture a coherent semantic boundary (including all changed blocks, deletions and metadata), retain stable captured data until publication, serialize/write asynchronously without pausing simulation for disk I/O. Configurable cadence; small recent progress loss acceptable, inconsistent recovery not. Prevent stale background captures from overwriting newer published state. Exact cadence and latency budget require measurement.
- Load into a new inactive world: validate format/content/integrity, resolve definitions and identities, restore stores and references, restore meaningful temporal/activity/fidelity continuation, reconstruct derived views, validate invariants, activate only when coherent. Dedicated controlled restoration context, not replay of gameplay commands or ordinary gameplay side effects. Preserve resource conservation and avoid unintended rerolls or duplicate work.
- Same supported build round trips, version/content metadata and safe incompatibility rejection required. No legacy save compatibility, arbitrary cross-version support, generalized migration framework or event sourcing.
- Direct C# integration tests cover round trips, cross-store atomic consistency, activities, DES, fidelity, deletions, concurrent preparation, dirty tracking, incompatible content and failure injection during preparation/commit/publication. Measure capture latency, memory, disk usage and save duration.

Exact schema, codecs, block sizes, revision encoding, checkpoint cadence, publication protocol and deployment compatibility remain engineering choices. No benchmarks or implementation experiments performed. No milestone allocation or operative authority change.

## Discussion reconciliation — 2026-12-25

All twelve tracked topics have an established direction; this does not establish milestone readiness or resolve every implementation choice. Engineering is already operative under [greenfield engineering](../greenfield/engineering.md). PR #30 merged into main; PR #31 merged into this planning branch, not main. M054 is delivered. Plan subsequent core and independent presentation work against the existing engine baseline. Promote applicable requirements through ready milestones; no new milestone allocation here.

Review dependencies: core must establish controlled typed storage, cross-store atomicity, exact observation, access enforcement and coordinated execution before dependent activity, temporal and persistence contracts can be qualified. Persistence revisions must track committed mutations including deletion; checkpoint capture must share one semantic boundary. Spatial derived views must honor execution dependencies. Activity continuation and DES handoffs must preserve reservations and pending work without duplicate execution. Presentation remains independent of simulation; verify current producer schema and compatibility before appearance/physical import planning. Statistical fidelity is not a current deliverable. These are planning dependencies, not an approved sequence.

## M054 delivery reconciliation — 2026-12-25
Accepted and merged via [PR #31](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/pull/31). [Operative multimedia contract](../greenfield/multimedia.md) supersedes initial integration uncertainty: SDL3 GPU, input and mixer, offline shaders, schema-3 assets, instanced depth composition and independent capture. Reported 64/64 tests on both D3D12 and Vulkan; Linux and NativeAOT unqualified. Shared engine/ baseline established; subsequent core work must reconcile against it. Equal-depth and CLI profile findings tracked in [sprite bench #35](https://github.com/carlrabbit/ai-sprite-asset-bench/issues/35); no current blocker. Git-native milestone handoff is preferred under pinned guide v1.3.0; ZIP transport not required with repository access.

## M055 delivery reconciliation — 2026-12-26
Accepted and merged via [PR #33](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/pull/33), merge `809e939235469f2fba7543a080d631fe3c687b14`. Operative multimedia contract now includes prepared appearances, authored compatibility sets, independent and shared timeline playback, registered composition and material recoloring at producer pin `e6aa0e994b4fd7b61f200fc6ac11a19c75992e5d`. Reported 114/114 tests per native backend, zero warmed managed preparation allocations and one draw for 15000 quads. Retained limitations and verification qualifications in ledger and operative contract. M056 simulation core PR #32 remains separate and pending planner review; no simulation integration implied by M055.


### M057 delivery reconciliation (2026-12-26)
M057 completed and merged via PR #34 (cbb0b0bb30ac4f162ac7c403c97bd5757dd97d5a). Offline baked effects schema 1 at sprite bench fd6d39d438e499c2a6ab88c82a9591c2c7ed16b3 load into existing effect visuals/timeline; runtime game-authored rain uses value submissions, no generic emitter evaluator. Linear premultiplied effect accumulation and final composition preserve opaque bytes; opaque-only depth normalization preserves opaque precision. Genuine smoke fixture and combined M056 regression evidence recorded in .execution/M057.md and docs/greenfield/multimedia.md. Owner accepted observed intermittent Vulkan first mixed frame omission as non-blocking (issue #36); root cause and broader recurrence unqualified. Operative multimedia contract governs implementation.

## M059 delivery reconciliation — 2026-12-26

Physical scene implementation accepted in PR #38 at bc74fe895c5aa5664898dc5ebee2f9b8b759485c; merge pending M060 reconciliation. Operative contract: [physical scene](../greenfield/spatial.md). One metric spatial component, shared immutable role/state definitions, sparse grid with oversize list, journal-aware staged queries and commit-integrated index, arbitrary-yaw binary occupancy prisms, headless producer import and host-only rendering projection. Reported zero warmed allocations at 10k/100k and local candidate counts stable with density. No terrain, navigation, perception or support propagation delivered. Prior native evidence and correction evidence recorded in ledger; planner did not independently execute Windows tests.

## Agreed: persistence architecture round for M073 — 2027-01-01

Refines [persistence — concrete technical design](#agreed-persistence--concrete-technical-design--2026-12-25). Draft milestone: [M073](../milestones/MILESTONE-073-persistence-save-and-restore.md). No operative authority change.

- A loaded run need not match an uninterrupted run, and memory order is not saved. Proof: identical state right after load, work in progress finishes with nothing lost or duplicated, and a continue-after-load test per subsystem.
- Loading creates new runtime IDs. A save refers to entities and requests by labels local to that save; no GUIDs, since nothing names an entity outside its own save. Restoring runtime IDs was proposed and rejected.
- A working file receives changed blocks, as on 2026-12-25. Writing a complete new file on every save was proposed and dropped.
- Copy and swap publishes an explicit save: copy the working file, check the copy, rename it over the previous save.
- The accepted loss of a few seconds is the lag of streaming changed state asynchronously into the working file. It does not justify a snapshot on a timer; a planner proposal for one every 5 seconds was rejected.
- Raw timings are no basis for acceptance, because the development machine is shared.

Planner proposals presented in the round and not individually confirmed: SQLite only in a new `Engine.Persistence` project; saving refuses an unaccounted store; composing a world creates no state; capture only when nothing is due; the host sets the stream budget; observation history is not saved; one milestone.

Planner decision after the round, following [project guidance](../PROJECT-GUIDANCE.md): a save depends only on what it uses, by name, so added content keeps older saves loading. Changed rules and values are not detected.

Planner resolution of consistent recovery under streaming: streamed blocks stay pending beside the last consistent point, and a pass closes by capturing only the blocks still dirty at one settled instant and advancing the file's consistent point.

Technical round: the M073 draft holds planner proposals for blocks and change tracking, value encoding, file schema, identity translation, compatibility check, load order, and game state and world setup. Not accepted by the owner yet. The encoding departs from the source generation preferred on 2026-12-25. Left to the implementer: stream budget, block size tuning, SQLite settings, test fixtures and measurements.
