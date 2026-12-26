# Game-led engine pivot — 2026-12-10

## Status and scope

Current owner-directed **planning direction**; non-authoritative research. This is a strategic reset, not a ready implementation milestone, architecture decision record, migration plan, or permission to change product behavior. Existing operative specifications remain applicable until deliberately revised. The owner has identified two desired game concepts (see the subsequent concept note); implementation order, renderer, core storage/execution architecture, GUI stack, preview topology and replacement validation model are not selected.

## Provenance and baseline

- Owner's seven-point project pivot in the Game Simulation planning conversation, 2026-12-10 (primary source for the accepted direction below).
- Engine repository main at `861e9116ac6c53187ecdea4e29269091ab2f2420`: `docs/specs/project-thesis.md`, `docs/RESEARCH.md`, previous `docs/research/project-direction-and-roadmap.md`, product, UI, renderer, workbench, simulation and validation research; `AGENTS.md` and `.guide-profile.json`.
- The original inspection used guide 0.9.1. Guide migration PR #30 is now merged at `92e014d20f37e62bb365a0e876f779fd092c84bf`; planning uses the pinned v1.3.0 snapshot. Capability-provider role and profile scopes remain unchanged. The research/authority boundary is explicit in ADR-0005.
- The previous research describes M052 as accepted and M053/M054 as workbench migration/evaluation follow-ups. Subsequent inspection of the tracked `.execution/M053.md` established its last recorded disposition as BLOCKED, substantial implementation progress, partial proof, a base-reproduced M027 sound-pack failure and five pending subjective reviews. No resumption or cancellation is authorized; reassess before continuing the old track. This records the ledger's disposition, not a fresh validation run.

No runtime source audit, performance measurement, external renderer research, framework compatibility probe or implementation validation was performed for this pivot. Technical suggestions below are questions or candidates, not verified findings.

## 1. Engine exists to serve our games

**Owner direction:** For now the engine supports only our own games. Develop engine and games together, tailoring the engine to their actual needs. Extensive documentation for external consumers is unnecessary.

Planning consequences (inferred):
- Make game needs the primary reason to introduce or expand engine capabilities. Avoid speculative general-purpose SDK design and standalone feature work justified only by hypothetical consumers.
- Preserve the internal documentation, examples, semantic contracts and diagnostic surfaces needed for agents to work correctly. Reduced external documentation does not mean abandoning agent-facing authority.
- Reconsider external-facing APIs, support commitments, public distribution, extension mechanisms and compatibility work where they no longer serve an actual game. Do not automatically delete or break existing APIs.
- The engine can still share code across our games. Internal-only scope does not imply a particular repository layout, engine/game packaging model, or absence of interfaces.

Open: Which games will drive the next phase? Which existing games are retained as development fixtures, actual products or obsolete experiments? What do they share, and what stays game-specific?

## 2. Simulation-heavy 2D game portfolio

**Follow-up, 2026-12-11:** The owner identified a Necesse/Stardew Valley-inspired game with deeper economics and people, and a Romero-paced zombie game. The two concepts are developed further in [Farm-Punk](farm-punk-game-concept-2026-12-11.md) and [Zombie survival game concept](zombie-survival-game-concept-2026-12-11.md). Farm-Punk combines a peaceful physical world with involuntary VR encounters (fear, spatial distortion, persistent clearance and repeatable security exceptions), dual-use equipment, fitness and daily energy, committed long-duration time progression, discoverable world systems and thematic quests. A 2026-12-12 follow-up established goal-oriented mining for extraction and encounter objectives, virtual resources for power, upgrades, currency exchange and synthesis, and a preference for natural construction materials alongside nanomachine-produced metal and circuitry. Further 2026-12-12 discussion established an equatorial island without mandatory seasons, bounded agricultural depth through soil and nutrition rather than genetics, and an appearance research basis covering clothing, color, stages and condition. The owner subsequently approved recruitment-controlled population growth without human reproduction, hundreds or more inhabitants, self-provisioning progressing to paid work/spending and specialization, and a hybrid founder/independent community model. Ordinary clones lack implants; NPC VR participation via acquired devices is deferred/optional. A 2026-12-16 clarification establishes simple needs, practice-based skills, friendship-only relationships, voluntary emergent employment, local stock-based trading without external trade, chance/quest recruitment, aging and clone replacement with memory loss and later memory-preserving cryogenic beds. Distinct decision horizons and loaded/background fidelity are investigation directions. Ownership, exact decision/economic rules, skill retention, energy pricing, resource and manufacturing details, farming activities and automation remain open. The earlier examples below preserve the original pivot context; no implementation order has been decided.

**Owner direction:** 2D and simulation-heavy mechanics remain central. An expanded Stardew Valley-like game is also within scope; the project is not limited to colony management or a RimWorld-style indirect-control interface.

Existing settlement research remains valuable as one candidate genre and source of demanding simulation cases, not the definition of all future games.

Potential contrasting use cases for planning (not game selections):
- Settlement/logistics: many autonomous agents, resource flow, construction, region-level progression.
- Farming/life simulation: player-directed movement and interaction, crops, time/weather, NPC routines, economy and longer-term world state.

Open: Refine the identified games' player loops, concrete workloads and simulation granularity (Farm-Punk's desired population is hundreds or more). Establish which features genuinely require shared engine support before choosing the core architecture. Do not generalize every settlement-specific rule into the core.

## 3. Game GUI and development workbench

**Owner direction:** The current GUI needs a major overhaul. The existing asset-workbench approach is too restrictive and is not the direction to continue unchanged.

Separate decision surfaces:
- Player-facing in-game GUI: input, layout, interaction, presentation, HUD, menus and debugging. Reassess the existing typed C# UI architecture against actual game requirements.
- Developer-facing asset workbench: flexible local workflows for importing, curating, inspecting, editing and previewing assets. Reconsider restrictive workflows, not just their visual styling.
- Human milestone review: distinguish subjective feedback from asset-authoring actions and software verification; evaluate whether dedicated tooling is still useful.

Prior M052 UI work, M053/M054 follow-ups and M047–M050 asset/review work are evidence to assess, not automatically the next roadmap. Identify which reusable state handling, asset identity, provenance, preview and promotion semantics still solve real problems. The owner has not ordered blanket deletion, removal of every approval rule, or abandonment of all previous UI code. The exact restrictions to remove need discussion and inspection.

**Follow-up, 2026-12-19:** The owner agreed to consume the separate AI Sprite Asset Bench's reusable physical models through game-controlled, bench-executed offline production. Runtime consumes compiled sprites and semantic metadata, not the authoring stack; rich physical metadata reuse is a research opportunity. The game asset workbench shifts toward AI-assisted model selection/configuration, production, import, game-specific enrichment, inspection and review. A hybrid physical composition/game-prefab boundary is favored for investigation: reuse physical spatial authoring but keep gameplay identity and state game-side; precise prefab/world authoring formats, export facts, renderer integration and workflow remain open. See [asset bench integration and shared game subsystems](asset-bench-integration-2026-12-19.md). Existing workbench milestones and authority remain unchanged.

**Game-led granularity follow-up, 2026-12-20:** The game planner leads model/production granularity decisions jointly with the modeling planner; model, render partition, gameplay identity/state and spatial instance boundaries are independent. FRESH is an internal modeling experiment, not a game asset or prefab reference. Consumer-controlled production granularity requires investigation against the existing authored-partition contract. See [integration research](asset-bench-integration-2026-12-19.md) and [bench consumer research PR #25](https://github.com/carlrabbit/ai-sprite-asset-bench/pull/25).

**Scene/terrain follow-up, 2026-12-19–20:** Retain centimetre metric positioning, physical elevation, volumetric model instances and 2D presentation. The owner revised the earlier heightfield-only direction: use general elevation with constrained and derived terrain patches, authored and produced through the bench, alongside flat material regions. Game-side geographic constraints can resolve to patches or explicit patches derive elevation; actual resolved surfaces define ground. Prefer simple matching boundaries, shared material appearance conventions, independent vegetation and the ordinary registered sprite depth mechanism rather than a dedicated terrain geometry renderer. Exact patch metadata, selection, seam handling, water, storage and production compatibility remain open. See [metric scene and authored terrain patches](metric-scene-and-terrain-2026-12-19.md).

**Appearance follow-up, 2026-12-19:** The owner explicitly retained extended 2D; a 3D engine would be a separate project. The shared appearance direction is sprite composition with depth, authored variants/overlays, lightweight modifiers and dynamic 2D effects. Perspective-dependent procedural artwork (including dirt and damage) remains a bench responsibility, not a dedicated runtime detailing system. Physical-space simulation and procedural terrain/world authoring are unaffected. See [extended 2D rendering and appearance composition](extended-2d-appearance-2026-12-19.md).

**Animation follow-up, 2026-12-20:** Offline authored sprite sequences; coherent character appearance playback, concurrent interaction playback by default and optional authored synchronization based on compatible motions rather than object categories. Exact contact, runtime IK and AAA-style pose blending are not required. Gameplay remains authoritative without animation. See [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md). Concrete bench and playback contracts remain open.

**Physical scene follow-up, 2026-12-19:** The owner corrected the orientation scope: the direct-overhead Zombie survival game freely rotates assets horizontally, so yaw must not be restricted to quarter turns. Retain the extended-2D boundary: explicit physically meaningful states and operations with authored appearances/motion, not generalized pitch/roll, shelf-tipping cascades or rigid-body dynamics. The 2026-12-20 follow-up settles unified authoritative world state with stable identity, heterogeneous storage and ECS-like processing; gameplay relationships are independent of spatial position and visual composition. Worn items are primarily composed sprites, no mandatory transform hierarchy or independent geometry. Physical versus abstract storage can coexist. Conceptual scene placement, partition visibility, visual picking and model/entity independence are settled. The navigation/perception follow-up selects binary, camera-independent X/Z movement and visibility masks from bench productions or explicit game-authored areas, with dynamic contributions and surface connectivity; no height-band or graded obstruction maps. Exact ECS/storage, compact placement validation, mask formats/algorithms, optional transform dependencies and persistence remain open. See [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md).

**Reference-example follow-up, 2026-12-24:** Use the FRESH pallet and independently placed non-stacked cartons as the ordinary placement/logistics illustration; a checkout counter, chest freezer and outdoor bench complement it for activities, abstract storage/processes and character interactions respectively. A stocked shelf in oblique projection is an advanced sprite-composition challenge, not a baseline placement requirement. These references do not make FRESH a game asset or integration brief.

## 4. A coherent simulation-oriented core

**Original owner direction:** Establish a proper shared core, including ECS-like, simulation and CQRS-like capabilities (the owner used “CRQS”). The later capability-oriented composition follow-up below refines ECS from the overarching architectural direction to a possible implementation technique.

Questions to resolve:
- Entity identity/lifecycle, component storage and queries, system ordering and composition; assess whether current runtime is a sufficient starting point or needs a replacement.
- Command/intent handling, read projections, domain events, mutation ownership, error semantics and interaction with game input. CQRS-like does not automatically mean event sourcing, separate databases, a message broker, or mandatory event logs.
- Simulation clocks and scheduling: detailed fixed/variable step, event-driven/accelerated execution, offline progression and fidelity boundaries where justified by the selected games. Keep settlement-specific semantics separate from shared simulation primitives.
- Persistence, deterministic replay where needed, stable IDs, reproducible scenarios, random sources, concurrency and performance. Choose requirements according to actual game use cases and validation needs.
- Relationships between engine, simulation modules, game logic, render/audio/input hosts and workbench tooling. Preserve useful headless execution without duplicating gameplay semantics.

Existing evidence: runtime contracts already describe entities, components, snapshots, commands and events; historical simulation research covers multi-fidelity execution and persistence. A new core is not a claim that none of these features exist today. Audit existing architecture, determine which pieces to retain/rework/remove, and compare actual workload characteristics before selecting libraries, storage strategies, scheduling or source generation.

**Core state and agentic observability follow-up, 2026-12-20:** One logical authoritative world, heterogeneous storage, controlled observable mutations and domain-owned semantics. Ordinary system updates need not be semantic commands, but must not bypass exact mutation evidence. Enable scoped subscriptions, independently testable individual state transitions and headless execution; distinguish events, change evidence, retention and metrics. Evaluate existing high-performance subscription infrastructure and retain source generation as a candidate for mechanical plumbing. [Core state authority, mutations and observability](core-state-mutation-and-observability-2026-12-20.md) records the original runtime contracts and targeted source evidence. Concrete ECS, enforcement, library, test architecture and code reuse decisions remain open.

**Activity follow-up, 2026-12-20:** Shared interactions, character-bound activities, independent persistent processes and objectives; manual/autonomous execution shares domain semantics with game-specific player input granularity. Favor inspectable activity graphs authored in typed C# over semantic commands, queries, predicates and control flow, with metadata for reasoning, planning, testing and inspection. Targeted review found substantial prior infrastructure and scenario-specific execution/semantic-sharing limitations. Whether to replace, improve or selectively reuse the existing system is explicitly undecided. See [activities, interactions and semantic commands](activities-and-semantic-commands-2026-12-20.md). No operative authority changes.

**AI-first gameplay vocabulary follow-up, 2026-12-20:** Keep the entity/state/command/simulation substrate separate from optional, opinionated shared gameplay libraries in the engine project. Authors choose item granularity and applicable capabilities; no mandatory item/quantity/inventory schema or separate resource system. Reusable capabilities provide semantic commands, queries, metadata, invariants, examples and validation for agents composing gameplay and activities, not just components. Develop these building blocks against our games' needs. See [items and the AI-first gameplay vocabulary](items-and-gameplay-vocabulary-2026-12-20.md); concrete capabilities and implementation strategy remain open.

**Capability-oriented composition follow-up, 2026-12-20:** The owner agreed to compose gameplay around first-class discoverable semantic capabilities on an entity-based authoritative world, rather than treating ECS as the overarching architecture or data components as the primary authoring unit. Capabilities may span multiple components, relationships, commands and systems; concrete registration and composition contracts remain open. ECS storage/processing remains a candidate; CQRS-like state handling, exact mutation observability and heterogeneous storage remain intact. See [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md).

**Engineering reference follow-up, 2026-12-20:** Prefer practical, implementation-backed vocabulary over general game-design classifications; Operational Logics and Gameplay Design Patterns are not foundations. Space Station 14 / Robust Toolbox is a promising C# ECS reference for the technical core/gameplay boundary; Cataclysm: DDA and Vintage Story illustrate authorable item/quantity/containment semantics. Smart Objects and GOAP/HTN (particularly Fluid HTN's C# builder) inform future interaction and planning research without selecting dependencies, mandatory schemas or a planner. Details in the linked item and activity notes.

**Simulation time and fidelity follow-up, 2026-12-20:** One semantic timeline and authoritative world, independent full-fidelity execution/timers and abstract DES, game-authored projections/interpolation at fidelity transitions, WET over forced DRY between distinct process rules. Preserve invariants and transition continuity without requiring identical outcomes across fidelities. Statistical fidelity is a possible future long-horizon model calibrated against higher-fidelity runs; no fixed limit to two modes or one detailed region. Targeted source inspection identifies gaps in old M042 orchestration/equivalence evidence. Selection, projection contracts, persistence, statistical methods and existing implementation strategy remain open; see [simulation time, fidelity and projection](simulation-time-and-fidelity-2026-12-20.md).

**Autonomous decision-making follow-up, 2026-12-20:** Independent strategic and immediate intentions/decision mechanisms, distinct from activity execution and independent of simulation fidelity. Derive/discover contextual opportunities from gameplay capabilities and activity metadata where useful; author reusable evaluation policies per class of opportunities rather than duplicating AI authoring per object/recipe/activity. Game owns needs, motivations, valuations and policies; optional shared libraries provide reusable decision infrastructure. Emergent specialization and voluntary work are investigation directions. Need/goal/planning integration and concrete decision mechanisms remain open; see [autonomous decision-making and opportunity discovery](autonomous-decision-making-2026-12-20.md).

**Gameplay projectability follow-up, 2026-12-20:** For reasoning-relevant capabilities/operations, enforce discoverable state, executable feasibility, explicit prospective effects/limitations, isolation, composition, temporal/uncertainty semantics and meaningful prediction-vs-execution evidence. Shared hypothetical-state projection is a core facility alongside commands, queries and actual events/mutation observations. Needs evaluate current/projected state independently of specific commands or content; routine decisions can select feasible activities, planning may resolve dependencies. Structured effects, isolated executable projection and custom estimations are candidates; no fixed schema, planner, need formula, projection mechanism or blanket validation gate selected. See [gameplay projectability and needs](gameplay-projectability-and-needs-2026-12-20.md).

## 5. Blazor workbench and preview topology (historical — superseded 2026-12-25)

Current direction: AI-first domain benches and separate low-ceremony web Review Bench; native SDL3 gameplay, no browser/WASM engine requirement. See [technical discussion tracker](technical-architecture-discussions.md) and [operative multimedia contract](../greenfield/multimedia.md). Earlier alternatives below are retained as history.

**Owner direction:** Evaluate a simple Blazor workbench. Consider either running the engine in WebAssembly for previews or running Blazor Server locally and spawning a native engine window for previews. No decision between them.

Candidate A — local Blazor Server (interactive server) with native preview process/window. Investigate access to local asset paths, launch/lifecycle, selection and refresh, error reporting, preview state transfer, shared engine semantics and remote desktop/graphics constraints. Avoid an unnecessary distributed architecture for a local development tool.

Candidate B — browser/WebAssembly preview using engine code where supported. Investigate actual renderer/platform support, browser graphics and audio/input, filesystem and asset transfer, .NET/native interoperability, build size/startup, performance and renderer feature parity. An engine library compiling for WASM is not proof that its renderer or preview host works in a browser.

Candidate C — a hybrid, only if requirements justify it: Blazor asset workflow with embedded simple media previews and native engine previews for actual game rendering. This is a planner-proposed alternative, not an accepted decision.

Compare ease of everyday asset work and agent implementation, native fidelity, iteration latency, debug visibility, complexity, lifecycle and testability. Exercise representative image/tile/animation/audio/scene workflows according to actual needs, not a generic editor platform. Decide the workbench independently of in-game UI; use the actual renderer where engine fidelity matters. Coordinate the choice with renderer investigation rather than choosing a renderer solely to make the editor embedded.

## 6. Reopen renderer choice

**Owner direction:** Evaluate a possible renderer change thoroughly now, within the agreed extended-2D boundary. No replacement selected; retaining raylib-cs remains a valid result.

Historical candidates from [runtime/rendering research](runtime-rendering-and-distribution-evolution.md): raylib-cs (current baseline), MonoGame, FNA, SDL3/Silk.NET-style lower-level stack and Stride. These are starting points, not a current shortlist ranking or verified feature matrix. Consider additional credible candidates if the game needs justify them.

Proposed evaluation dimensions:
- 2D batching, tilemaps, animation, lighting/shaders, render targets, textures, fonts/text, UI and input integration, camera/viewport scaling and pixel-art fidelity.
- CPU/GPU cost, frame pacing, memory and large-scene behavior on representative workloads; measure rather than infer from API appearance.
- .NET compatibility, native dependencies, debugging, build/deploy on actual Windows development host and other supported targets, licensing, maintenance and ecosystem.
- Headless operation, screenshot/readback, native preview integration, optional browser/WASM viability and remote graphics behavior; verify actual host capability rather than assume it.
- Reuse of existing rendering projections, asset formats, audio/input integrations and cost of migration; identify which existing abstractions reduce cost and which get in the way.
- Agent development ergonomics: simple implementation and debugging, accessible source/docs, predictable failure diagnosis.

Suggested investigation: verify current upstream sources/version/support, then use small comparable prototypes and a game-derived representative scene to resolve uncertainties that materially affect the decision. Define workloads and success criteria with the game requirements; avoid invented performance budgets or forced parity across all candidates. Do not mistake research comparisons for a decision to switch or for a mandate to retain multiple production renderers.

## 7. Validation reset

**Owner direction:** Validation needs a complete overhaul. Treat the current validation and review architecture as a decision surface, not an automatically inherited future requirement.

Reassess the purpose, cost and effectiveness of:
- Fast local feedback on changed code and affected behavior; unit/integration boundaries, test fixture/setup costs and redundant build/validation invocations.
- Real headless game scenarios, simulation invariants, persistence/continuation, deterministic checks and targeted regression tests derived from actual risks.
- Real renderer and preview checks, UI interaction tests, screenshot/artifact evidence and human subjective review.
- Canonical engineering commands, tiers, sharding, execution ledgers and milestone receipts versus repeatable regression evidence; distinguish one-time investigative proof from permanent suites.
- Platform verification, false confidence from substitute evidence, flakiness, and evidence generation/retention overhead.

Historical corrective lessons remain evidence, particularly that green aggregate status is not proof of unrelated behavior and human review is not a substitute for machine-checkable correctness. They do not settle how large a new validation framework should be.

**Owner decision on timing (2026-12-10):** incremental replacement alongside architecture, rather than a standalone validation redesign before product development. Adopt proportionate verification now, retain existing tests and engineering infrastructure until the corresponding architecture changes or a concrete obstruction warrants a focused improvement, and consolidate proven patterns later. Preserve relevant behavior and explicit active gates until deliberately amended. See [Project planning guidance](../PROJECT-GUIDANCE.md) and [engineering policy](../ENGINEERING.md), established by PR #30. No universal replacement or standalone validation milestone is approved.

Open: measure costs when relevant, identify useful existing checks for each affected subsystem, and decide its verification with its architectural design. The existing execution costs are unmeasured; the timing decision is qualitative.

## Planning implications

The previous roadmap is under reassessment. Prefer choosing games and representative workloads early; core, renderer, workbench and validation studies can then inform one another. This is a suggested dependency relationship, not an approved milestone sequence. Some renderer/workbench feasibility checks or targeted validation inventory can be useful before game choices are finalized, but comprehensive validation redesign is not a prerequisite.

Future planning should make consequential product and architecture decisions explicit with the owner, use small reversible experiments where useful, and promote accepted implementation-affecting outcomes into normal authority before execution. Reassess unfinished work for value, rather than revive the previous milestone sequence automatically. No new milestone IDs, delivery packages, or implementation obligations are established here.

## Related research

- [Gameplay projectability, hypothetical state and needs](gameplay-projectability-and-needs-2026-12-20.md)

- [Autonomous decision-making and opportunity discovery](autonomous-decision-making-2026-12-20.md)

- [Simulation time, fidelity and projection](simulation-time-and-fidelity-2026-12-20.md)

- [Direction and roadmap](project-direction-and-roadmap.md)
- [Items and the AI-first gameplay vocabulary](items-and-gameplay-vocabulary-2026-12-20.md)
- [Capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md)
- [Core state authority, mutations and observability](core-state-mutation-and-observability-2026-12-20.md)
- [Activities, interactions and semantic commands](activities-and-semantic-commands-2026-12-20.md)
- [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md)
- [Extended 2D rendering and appearance composition](extended-2d-appearance-2026-12-19.md)
- [Metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md)
- [Physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md)
- [Game product vision](game-product-vision-and-scope.md), [simulation evolution](simulation-and-settlement-evolution.md), [extensibility](extensibility-and-gameplay-authoring-evolution.md)
- [Agent-oriented UI](agent-oriented-ui-research-context.md), [asset workbench](asset-authoring-and-workbench-evolution.md), [human review/workbench](human-review-and-workbench-evolution.md)
- [Renderer evolution](runtime-rendering-and-distribution-evolution.md), [platform context](platform-and-development-context.md)
- [Validation lessons](validation-and-human-review-lessons.md), [milestone receipts vs regression](milestone-receipts-vs-regression-validation-2026-10-12.md)

Last updated: 2026-12-20. Revalidate upon game selection, material technical investigation, acceptance of architecture/validation decisions, or a further owner direction change.

## Agreed: source-integrated engine architecture — 2026-12-24

The engine is a source-integrated development foundation for our games, not a standalone executable or packaged engine library offered to game authors. Optimize for economical agent-led extension, discoverability, coherent typed contracts, subsystem ownership and isolated validation. Extend the owning subsystem when concrete game requirements reveal missing capabilities; source access does not justify bypassing invariants or mutation authority. Public API completeness, binary compatibility and speculative extension frameworks are not design goals. This does not prescribe repository layout, build topology or dependency distribution. See [world query direction](navigation-perception-and-knowledge-2026-12-24.md).
