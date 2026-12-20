# Asset bench integration and shared game subsystems — 2026-12-19

## Status, question and evidence

Current owner-agreed planning direction, with explicitly provisional architecture below. How should the engine and its two games consume the independently evolving physical asset authoring project without duplicating production tooling or binding gameplay to model internals?

Sources: the owner's Game Simulation discussion on the shared mechanics of [Zombie survival](zombie-survival-game-concept-2026-12-11.md) and [Farm-Punk](farm-punk-game-concept-2026-12-11.md), asset bench review, responsibility split and hybrid prefab follow-up (2026-12-19); engine research PR #29; and inspected main-branch documentation and representative source in [carlrabbit/ai-sprite-asset-bench](https://github.com/carlrabbit/ai-sprite-asset-bench), specifically [README](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/README.md), [specifications](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/docs/SPECS.md), [modeling guidance](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/docs/MODELING.md), [architecture](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/docs/ARCHITECTURE.md), [animation guidance](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/docs/ANIMATION.md), [sprite production contract](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/docs/specs/sprite-production.md), [library discovery](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/library/README.md), representative [can](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/library/model/drink_can/model.ts) and [window](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/main/library/model/window_frame/model.ts) sources, and merged [M0018](https://github.com/carlrabbit/ai-sprite-asset-bench/pull/23) and [M0019](https://github.com/carlrabbit/ai-sprite-asset-bench/pull/24). Main links are mutable references; revalidate actual contracts at integration planning. This is source/document inspection and reported milestone evidence, not an independent production run or engine integration test.

No operative contracts, milestone status, renderer selection or implementation order change. Promote implementation-affecting obligations when planning actual work.

## Observed asset bench capabilities

- Trusted ordinary TypeScript is the authoritative physical source; spatial voxel declarations, metric geometry, typed configuration, catalog discovery, reusable models and composition operations are authored in source. Blockbench realizes geometry and evaluates rigs/FK/IK; a dedicated offscreen renderer produces sprites. Generated native models are disposable, not the source.
- Named spatial interfaces (openings, support/placement regions, anchors), physical materials and occupied geometry support reusable physical descriptions; the window example derives opening dimensions from configuration, while the can separates cosmetic surface effects from occupied geometry.
- Production uses profiles independent of model definitions (orthographic elevation, azimuths, physical scale, lighting, sampling, output channels), including exact overhead projection. Runtime facing, atlas packing and optimization are consumer concerns.
- Version-1 production manifest documents registered color and optional raw depth PNGs, logical layers, frame/time and direction information, animation events, asset/instance references, bounds/footprints and sampled root/anchor transforms. Do not assume it exports all authoring spatial regions, geometry, material facts or simulation metadata. Compatibility of animated parts requires matching concrete motion, registration, projection and sampling, not just rig names. M0019 reports oriented IK and compatible-rig retargeting at production time; it does not deliver runtime IK, arbitrary clothing compositing or game interactions.
- No released ABI or game-side integration is established. The consumer must verify depth comparison/decoding, registration, resource budgets and actual independent layer composition. The bench deliberately excludes game-specific rules, physics simulation and runtime rendering.

## Agreed direction: game-controlled offline production

The owner agreed to consume assets/models from the asset bench, not restrict the games to independently published finished sprite packs. Retain the separate asset authoring project. The conceptual split is **game-controlled production, bench-executed production, engine-consumed results**.

![Responsibility boundary](asset-bench-integration-boundary-2026-12-19.svg)

| Responsibility | Proposed owner consistent with direction |
|---|---|
| Physical geometry, reusable library, material appearance, rigs/motion, spatial interfaces and physical composition | Asset bench |
| Select/configure models, choose production profiles, variants, animation needs and intended layer/instance granularity | Game content project |
| Resolve declarations and generate game-ready sprite sets plus generic physical/animation metadata | Asset bench |
| Import/validate the production contract, pack textures, optimize, load and render, play animations, expose spatial data | Engine development tooling/runtime as appropriate |
| Enrich with collision/navigation policy, item and interaction rules, construction recipes, needs, ownership and economy | Game and shared gameplay subsystems |

The game development pipeline may reference pinned physical model source and request productions; the runtime consumes compiled results, not TypeScript, Blockbench, voxel realization or native rig evaluation. The bench need not know game entities or gameplay. A game-ready production is not an engine-specific asset bundle: the engine performs its own import and optimization. Investigate how to pin source revisions, request profiles, track provenance and rebuild affected outputs; no transport, package layout, API or source distribution mechanism is chosen. Internal co-evolution of the contract is desirable without speculative external ABI support.

Physical facts should be authored once where possible. Bounds, footprint and anchors already have a production representation; richer resolved occupied geometry, physical material descriptors and named storage/support/opening regions are candidate export extensions where a game needs them. A physical opening alone does not establish walkability, and a storage region need not prescribe inventory semantics. Game policy may derive from or override physical facts where justified. Do not require the engine to duplicate the model's dimensions or the bench to define loot, trade or collision policy.

A common library can supply windows, furniture, tools, plants, character rigs and motions for both games. Game-local content selects appearance, brand, condition, configuration and profile; direct overhead Zombie survival and potential oblique Farm-Punk views illustrate independence, not a selected Farm-Punk camera or art style. Separating a mature shared physical library from the bench framework is a future option, not current repository restructuring.

## Hybrid physical composition and game prefabs

The owner favored the hybrid direction, while the use of model format for scene prefabs remains an open design question. The working proposal is to reuse the bench's physical composition capabilities rather than adopt its source format as the universal game scene format.

| Definition | Purpose and candidate authority |
|---|---|
| Physical model | What a physical object is; bench source |
| Physical composition | Spatial arrangement of configured model instances, including furnished buildings, rooms and physical assemblies; bench source where appropriate |
| Game prefab | How selected instances acquire functional simulation identity, state, properties, behaviour and initial gameplay configuration; game source |

Alternatives: consume finished scene sprites only (simple, poor independent interaction); use bench source as a full gameplay scene format (reuse, but risks game policy and lifecycle coupling); recreate physical scene layout in engine (clear ownership, duplicates existing spatial tools); hybrid (reuse physical arrangement and keep gameplay independent). Hybrid is favored for research; its concrete contract is unresolved. A physical arrangement can be an input/recipe for game-side enrichment but is not a persistent game save or live simulation. Large-world terrain, region generation, streaming and world-state ownership may need a distinct representation. Do not presume that a building authoring contract scales to an island.

FRESH grocery shop was an internal modeling/production experiment, not a game asset, prefab reference, first integration workload or precedent for either game's granularity. For a genuine game composition, preserve stable, meaningful resolved instances/transforms and links between visual and spatial metadata only where the actual game brief requires independent instantiation. Decorative parts can be combined when appropriate. For Zombie survival, a cupboard may acquire a searchable loot inventory and locked/noisy door behavior; the same physical cupboard in Farm-Punk may acquire household storage and ordinary work/interaction rules. A shelf layout can seed a stock arrangement, but neither item identity nor stock ownership follows automatically from spatial placement. Existing composed outputs are not proof that this import or partitioning works today.

Keep physical component hierarchy, spatial instance hierarchy, render partitions, animation hierarchy and simulation entity hierarchy distinct. Example: a cupboard consists of multiple geometry/animated parts, but may be one entity with storage, articulation and interaction components; conversely a stocked shelf composition may yield several simulation entities. Research identity, granularity, transform/frame conversion, dynamic reparenting, and per-instance versus baked output using concrete use cases. Avoid prescribing a universal one-part/one-entity mapping.

## Game-led granularity (2026-12-20)

The owner clarified that the game planner leads granularity decisions in collaboration with the modeling planner. The game specifies intended use, gameplay identity/state, independent presentation/visibility, required spatial queries, appearance/motion and practical production needs. The modeling planner proposes reusable model boundaries, authored partitions, configuration/variants, compatible motion and production choices, feeding feasibility and economics back into the game design. Model, production/render partition, simulation entity/component state and spatial instance boundaries are independent. None follows automatically from a physical assembly or its source hierarchy.

A cupboard used decoratively may need one static sprite; a searchable cupboard may use abstract inventory, while an articulated or constructible one may need independent partitions, states or spatial maps. The same underlying model may serve multiple game uses without producing every conceivable variant. Consumer-controlled production granularity is an agreed direction to investigate, not a capability already established: the existing bench specification explicitly preserves authored partitions and disallows export-time merging, splitting, exclusion, reprioritization or overrides. Determine when configured appearances or separate targets suffice versus where a new contract is justified. Do not silently change current bench authority.

The first actual game asset/prefab integration should use a game-authored brief, not reproduce FRESH. The consolidated [bench consumer research PR #25](https://github.com/carlrabbit/ai-sprite-asset-bench/pull/25) records existing documented capabilities and potential extensions for compact spatial metadata, binary navigation/perception maps, component/partition references, terrain patch production, appearance/motion compatibility and game-controlled production. This cross-project research does not authorize implementation.

## Asset workbench implications

Owner direction changes the game asset workbench substantially: AI-assisted selection and reuse from a semantic model catalog replace much of the old raw-sprite curation problem. Candidate development functions are browsing/describing compatible models, configuring variants/profiles, requesting productions, composing or inspecting physical layouts, enriching game prefabs, inspecting spatial/collision/navigation overlays, reviewing imported assets and actual runtime behavior, and validating game content. Agents should have ordinary repository/CLI/API access; human UI primarily aids design and review, not mandatory manual content authoring. Let the bench remain the model authoring tool. Reevaluate previous M047–M050/M052–M054 capabilities against these needs rather than assuming wholesale reuse or deletion. Blazor/native vs WASM preview and the renderer remain open.

## Cross-game subsystem implications

Shared gameplay libraries need not all be generic engine primitives. The two games motivate the following *candidate* reuse; exact boundaries depend on concrete design and existing core evidence.

| Candidate | Zombie survival | Farm-Punk |
|---|---|---|
| Persistent world and detail levels | Loaded individuals, distant/dormant populations, corpses and environmental change | Loaded individuals, background settlement, production and long sleep progression |
| Character/decision foundations | Player survival, zombie perception, individual/group behavior | Needs, skills, friendship, immediate/strategic decisions, voluntary work |
| Spatial queries and interaction | Attention, noise, navigation, searching, barricades | Navigation, work areas, storage, household/production activities |
| Items, equipment and resources | Scavenging, clothing, containers and construction materials | Inventory, clothing, local exchange, natural and virtual resources |
| Activity execution | Real-time phased searching, building, repairing, cooking | Farming, construction, cooking, manufacturing, logistics |
| Appearance, animation and lifecycle | Hordes, clothing variation, condition and decay | Stable appearance, plants/animals, growth, condition and aging |
| Time and persistence | Sleep, persistent consequences and activity progress | Committed cryogenic sleep, long processes, economic/lifetime continuity |
| Exploration and storytelling | Environmental narrative and discoveries | Lore, quests, virtual regions and progression |

Especially promising are persistent phased activities (prerequisites, resources, work positions, tools, interruption and outcomes), physical items with persistent identity/location, character state and multi-resolution simulation. Player and NPC execution may share activity mechanisms. A wall construction example: establish placeholder/material placement region, deliver planks, perform work with correct tools, then transition to finished world state. Physical anchors and production-time synchronized motion could support visualization without making animation frames the authority for simulation outcomes. The [2026-12-20 activity research](activities-and-semantic-commands-2026-12-20.md) now establishes shared activity execution and semantic primitives as planning direction; detailed contracts and the choice to replace or improve existing systems remain open. The [item and AI-first gameplay vocabulary follow-up](items-and-gameplay-vocabulary-2026-12-20.md) establishes game-authored granularity and optional shared gameplay capabilities within the engine project, separate from the technical core. The concrete item representation and capability contracts remain open; do not imply shared combat, economy, genetics, crafting or quest framework requirements.

## Scene and terrain follow-up

The [metric scene and authored terrain patches](metric-scene-and-terrain-2026-12-19.md) follow-up retains centimetre metric positioning, physical elevation, separate vegetation and material semantics. The owner revised the heightfield-only direction on 2026-12-20: general elevation with constrained/derived authored terrain patches (and ordinary flat material regions), not a dedicated geometry renderer. Desired elevation can guide game-owned world authoring, or explicit patch placement can derive elevation. Resolved patch surfaces describe physical ground; compatible boundary profiles, material appearance and shared sprite depth are the integration concerns. Configurable bench-produced variants are preferred where useful; exact metadata, resolution, authoring, production and seam contracts remain open.

## Extended 2D appearance follow-up

The owner chose extended 2D, not a 3D rendering runtime, and agreed to keep procedural artwork/detail generation in the bench. See [extended 2D rendering and appearance composition](extended-2d-appearance-2026-12-19.md) for the four shared capabilities: depth-aware sprite composition, authored variant selection, lightweight visual modifiers and dynamic 2D effects. Overlay artwork is an ordinary composable sprite; runtime selection is distinct from generating new artwork. Rich physical metadata remains useful for simulation, not a requirement for physical per-pixel lighting.

## Physical scene scope follow-up

The owner confirmed free horizontal yaw for the direct-overhead game while narrowing the physical interaction scope to gameplay-driven operations with practical sprite representations. See [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md). Offline animation capability (e.g. shelf tipping) is not a runtime physics obligation. Quarter-turn placement policy may apply to particular structures; it is not a universal orientation restriction. The 2026-12-20 scene follow-up settles unified world identity with ECS-like processing and specialized bulk storage, explicit gameplay relationships separate from spatial and visual representation, and coexistence of physical and abstract storage. Worn items are primarily sprite composition without independent physical transforms; relative transforms are optional where gameplay warrants them. Concrete ECS, spatial, storage and import contracts remain open. The follow-up settles compact placement footprints/elevation and named interfaces rather than full geometry, independent model/partition/entity boundaries, partition-based visibility and visual picking. Candidate additional bench outputs are registered camera-independent binary X/Z obstruction masks, separate for movement and vision, with game-authored equivalents and state-dependent contributions. Actual bench output support, resolution, rotation and mask composition algorithms remain unverified; no mandatory masks, height-band or graded visibility map.

## Animation follow-up (2026-12-20)

The owner agreed to ordinary concurrent sprite playback for independent interaction participants, with optional synchronized playback only when explicitly compatible pre-authored sequences exist. The semantic activity stays game-side; the bench provides motion-led compatibility metadata rather than object-category contracts or inferred exact physical contact. Body/clothing motion synchronization is distinct from optional interaction synchronization. See [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md). Revalidate the existing bench contract before proposing extensions; no change to the bench is authorized here.

## Next decision surfaces (not a milestone or approved order)

- Select a genuine game-authored asset/prefab brief jointly with the modeling planner; resolve/import models or composition, identify needed independent versus baked decoration and inspect functional interaction. Compare what can already be imported versus required extensions. FRESH is historical modeling evidence only, not the integration brief.
- Determine minimum useful export facts and ownership of game-specific spatial policy. Coordinate with asset bench before changing either contract; avoid exporting every internal modeling datum.
- Investigate depth compositing, origin registration, cross-instance depth offset, equal-depth precedence, appearance layering, character variation, roof/occlusion handling, texture/atlas costs and rendering at representative horde/settlement scales. No GPU/runtime results claimed.
- Investigate concrete playback, frame/registration compatibility, optional motion-led synchronization metadata, fallback selection and activity/presentation timing under the agreed animation boundary. Avoid pre-rendering an unbounded Cartesian product of equipment and actions; no runtime IK or precise contact alignment requirement.
- Investigate state-driven appearance for construction, wear/decay, growth, clothing and condition without embedding gameplay state transitions in the asset bench.
- Determine reusable building/room composition versus separate world/terrain authoring contracts, stable instance identity and save-state separation. Determine source dependency placement, reproducible production requests and importer validation with actual game needs.

Last assessed: 2026-12-20 (game-led granularity and consumer requirements follow-up). Revalidate at changes to asset bench source/publication contracts, game camera/rendering or simulation granularity, material game-design changes or actual integration results. Authority impact: research and planning summaries only; no implementation authorization.
