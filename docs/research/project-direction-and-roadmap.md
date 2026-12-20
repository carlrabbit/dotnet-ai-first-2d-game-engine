# Project Direction and Roadmap — Game-led pivot

## Status

Current non-authoritative planning context as of 2026-12-20. Start with [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md) for the owner's seven directions, their implications and open decision surfaces.

The prior roadmap's ordering and active-track recommendations are superseded as forward planning guidance, not as operative milestone/specification authority. Prior version: main at `861e9116ac6c53187ecdea4e29269091ab2f2420`; retained in Git history.

## Current planning landscape

| Subject | Direction | Still to decide |
|---|---|---|
| Product and engine scope | Internal engine developed alongside our own simulation-heavy 2D games | Develop the two owner-identified game concepts and engine-driving workloads; determine internal boundaries and useful documentation |
| Core | Unified authoritative world with persistent identity, ECS-like processing and specialized bulk storage; simulation and CQRS-like foundation | Audit current runtime; component/storage, lifecycle/fidelity, command/query and shared vs game-specific behavior contracts |
| Activities and interactions | Shared semantic command/query primitives, typed C# activity graphs, character-bound activities and persistent independent processes | Command metadata/formalism, graph execution and fidelity, replacement vs improvement vs selective reuse |
| Shared gameplay vocabulary and items | Optional discoverable semantic building blocks within engine project, separate from technical core; game-authored item granularity | Concrete capability catalog, library boundaries, quantities, inventory/equipment/ownership policies and reuse strategy |
| Game GUI | Major overhaul | Design and implementation approach; reuse of typed UI |
| Asset workbench and physical content | Consume reusable asset bench models; game-controlled offline production and AI-assisted selection, configuration and game-side enrichment | Production/import contract, hybrid physical composition/game prefab, physical metadata, local Blazor/native vs WASM preview, retained asset semantics |
| Scene and terrain | Centimetre metric volumetric scene, 2D presentation; general elevation, constrained authored terrain patches and flat material regions; separate vegetation subsystem | Transforms, spatial representation, terrain authoring/material/transition contracts, resolution, exclusions and rendering |
| Appearance | Shared depth-aware sprite composition, authored variants, simple modifiers, dynamic 2D effects; procedural artwork stays in bench | Registration, compatibility, masks, caching and effects contracts |
| Animation | Authored sprite playback; mandatory composition coherence, normal concurrent interaction playback and optional motion-led authored synchronization | Production/export compatibility, runtime selection, sampling and timing contracts |
| Renderer | Thorough evaluation within extended 2D, including possible replacement | Candidate evidence, representative probes, migration cost, final choice |
| Validation | Incremental replacement alongside architecture; no validation-first milestone | Subsystem-specific verification, concrete obstruction/cost, eventual consolidation |

The owner identified two desired game concepts: a Necesse/Stardew Valley-inspired farming/settlement game with deeper economics and people, and a slow Romero-style zombie survival game. Initial zombie scope is individual survival with real-time, phased playable activities, attention-driven perception and collective zombie behavior. See [zombie survival game concept](zombie-survival-game-concept-2026-12-11.md). The farming concept has evolved into [Farm-Punk](farm-punk-game-concept-2026-12-11.md): a futuristic tale with a peaceful physical world, involuntary spatially distorted VR encounters, fear-based combat, persistent regional clearance with repeatable security exceptions, everyday items with virtual modifiers, fitness/daily energy, committed cryogenic sleep (no automatic wake-up pending playtests), livestock redistribution and multiple lore/progression quest arcs. Goal-oriented VR mining supplies resources for power, virtual weapon upgrades, currency exchange and synthesis; the owner favors natural materials for conventional construction and nanomachine synthesis/construction of metal and circuitry against virtual resources. The island is near the equator, without a required seasonal cycle; agriculture should have depth through soil and nutrition without genetics simulation. Compositional appearance, stable individual variation, species-dependent stages and condition are the current research basis; techniques remain exploratory. The owner approved recruitment-driven population growth without human reproduction, hundreds or more inhabitants, initial household self-provisioning and needs-driven paid work/spending leading to specialization within a hybrid player-led/independent community. Ordinary clones lack VR implants; device-equipped participation is optional later scope and may be absent from V1.0. The 2026-12-16 follow-up establishes bounded needs, skills through practice, friendships affecting needs, free will without forced employment, shared local stock-based trading without external trade, recruitment through chance discovery or quests, and aging/death/young-clone replacement with memory loss and purchasable late-game settler cryogenic beds. Strategic/immediate decision horizons and loaded/background fidelity are research candidates. Ownership, compensation/valuation, skill retention, character algorithms, energy pricing, resource/recipe details, farming activities and automation remain open. Implementation order is not selected. The previous colony-simulation design remains useful historical research.

The 2026-12-19 [asset bench integration and shared subsystem research](asset-bench-integration-2026-12-19.md) records the agreed production responsibility split, candidate reuse of physical metadata and the favored hybrid physical composition/game-prefab direction. Investigate individual and composed assets, simulation identity, state-driven appearance, depth/layer rendering, shared phased activities and spatial interaction before choosing contracts. Large-world authoring and the exact boundary remain unresolved; no implementation sequence follows from this direction.

The [metric scene and authored terrain patches](metric-scene-and-terrain-2026-12-19.md) follow-up retains physical-first geographic authoring, deterministic procedural operations and headless inspection. On 2026-12-20 the owner superseded the heightfield-only/direct-rendering preference with general physical elevation resolved through compatible authored terrain patches and flat material regions. Both constraint-driven and explicit patch-driven authoring are supported directions, with common boundary elevations, material production conventions and the ordinary sprite depth pipeline. No specialized terrain geometry renderer or dynamic terraforming requirement. Exact patch sizing, fit/selection, metadata, material seams, water, terrain storage and rendering compatibility require evidence. Physical instance research continues; see [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md). Free horizontal yaw is essential for directly overhead Zombie survival; quarter-turn snapping is optional game policy. Prefer explicit physical states/operations and authored visual transitions, not generalized pitch/roll, tipping cascades or rigid-body dynamics. The 2026-12-20 follow-up settles persistent identity across fidelity/loading, ECS-like capability composition with heterogeneous storage, a distinction between authoritative and derived state, and explicit gameplay relationships separate from spatial and visual representation. Physical and abstract storage coexist; worn items are primarily sprite composition. Relative transforms are optional, not a universal scene graph. Exact ECS, placement/occupancy, inventory and persistence contracts remain open. Next investigate physical placement validation and direct versus simplified model occupancy.

The [extended 2D appearance follow-up](extended-2d-appearance-2026-12-19.md) settles the rendering premise and appearance responsibility boundary: no general 3D runtime or dedicated procedural artwork subsystem. Runtime selects and composes authored visual representations, applies simple modifiers and executes dynamic effects; actual rendering and compatibility contracts remain open. The scene and appearance directions are sufficiently discussed at the architectural research level; concrete implementation questions remain. The 2026-12-20 [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md) follow-up settles concurrent playback as the baseline, optional authored synchronized sequences via motion-led compatibility, and animation-independent semantic execution.

The 2026-12-20 [activity and semantic-command research](activities-and-semantic-commands-2026-12-20.md) records the agreed conceptual direction and targeted inspection of the earlier M031–M042 work. Substantial foundation and useful prior design exist alongside scenario-specific implementation and semantic-sharing gaps. Keep the implementation strategy (new system, evolution or selective reuse) open rather than assuming either a rewrite or a refactor. The planner, DSL API, formal effect analysis and executor architecture are still unresolved.

The [item and AI-first gameplay vocabulary follow-up](items-and-gameplay-vocabulary-2026-12-20.md) settles the three-level boundary: technical core, optional reusable gameplay libraries and game-specific definitions/rules. A pail of nails may be split into collections without individual nail entities; authors determine granularity. Shared gameplay primitives should expose executable semantics, metadata and meaningful tests so agents do not repeatedly reinvent common mechanics. Concrete properties and implementation contracts remain open.

## Relationship to existing work

- M049 was reserved for promoted asset consumption and affected rebuild. Reassess against new game/workbench needs; do not silently absorb or execute its scope.
- M052 typed UI is historical/current implemented foundation per prior research; M053 workbench migration and M054 evaluation were follow-on plans. Reconcile actual branch/milestone state and decide what to reuse, rework or abandon. The tracked M053 ledger records BLOCKED, partial evidence, a base-reproduced M027 test failure and five pending human reviews. Reassess before resuming or replacing; no change to its contract.
- Historical terrain/world-generation, entity presentation, audiovisual, tutorial/story/statistics/export, population and distribution roadmap is candidate material only. Rebase on chosen games rather than resume its sequence verbatim.
- Guide migration PR #30 is merged; use the pinned v1.3.0 snapshot. Platform catch-up and other engineering synchronization remain separate decision surfaces. Profile scopes and operative platform commitments remain unchanged.

## Suggested dependency logic (not an approved sequence)

Identify game needs and workloads; use them to evaluate the core and renderer, and the actual asset workflows needed. Workbench and renderer feasibility should inform each other. Plan risk-proportionate verification alongside each subsystem redesign. Address concrete existing obstacles when they arise; a standalone validation overhaul is not a prerequisite. See [project planning guidance](../PROJECT-GUIDANCE.md). Select next milestones only after material decisions have been discussed.

No ready milestone, implementation work, cancellation, merge, or changes to normative architecture/validation are authorized by this roadmap.

## Retrieval

- [Pivot and decision surfaces](game-led-engine-pivot-2026-12-10.md)
- [Zombie survival game concept](zombie-survival-game-concept-2026-12-11.md)
- [Farm-Punk game concept](farm-punk-game-concept-2026-12-11.md)
- [Historical game vision](game-product-vision-and-scope.md) and [simulation](simulation-and-settlement-evolution.md)
- [Historical feature roadmap](feature-roadmap-reconstruction.md)
- [Asset bench integration and shared gameplay](asset-bench-integration-2026-12-19.md)
- [Items and the AI-first gameplay vocabulary](items-and-gameplay-vocabulary-2026-12-20.md)
- [Activities, interactions and semantic commands](activities-and-semantic-commands-2026-12-20.md)
- [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md)
- [Extended 2D rendering and appearance composition](extended-2d-appearance-2026-12-19.md)
- [Metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md)
- [Physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md)
- [UI research](agent-oriented-ui-research-context.md), [asset workbench](asset-authoring-and-workbench-evolution.md)
- [Renderer](runtime-rendering-and-distribution-evolution.md) and [validation](validation-and-human-review-lessons.md)

## Freshness

Last updated: 2026-12-20. Owner-directed reset recorded; implementation status and technical choices require separate verification. Revalidate when games or core/renderer/UI/workbench/validation directions are decided.
