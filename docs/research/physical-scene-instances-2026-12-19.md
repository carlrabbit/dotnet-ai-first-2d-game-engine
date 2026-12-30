# Physical scene instances and extended-2D interactions — 2026-12-19

## Owner decision — 2026-12-27: planar geography and model elevation

Geography is a flat X/Z plane. Geographic elevation, slope and seam constraints are authoring inputs only; resolved terrain is registered model placements plus authored material regions, binary navigation restrictions and explicit connections. Model Y remains meaningful for placement and rendering, including floors, bridges and tunnels. Navigation is planar within an applicable context; distinct contexts may share X/Z, and connections express traversal without geometric slope inference. Context identity and traversal implementation belong to the navigation milestone. No runtime terrain heightfield, elevation/slope lookup, support-surface reconstruction or elevation-banded obstruction maps. Earlier conflicting terrain elevation/support proposals below are superseded; general model placement elevation remains unchanged.


## Status and source

Current owner-agreed planning direction, with explicitly open scene architecture questions. Source: Game Simulation scene discussion on 2026-12-19, including physical instance relationships, the owner's objection to shelf tipping as an engine-driving use case, and explicit correction that the direct-overhead Zombie survival game rotates assets freely. Follow-up on 2026-12-20: owner agreed to a unified world model with specialized storage and ECS-like processing, then clarified that worn items are primarily sprite composition and agreed to the resulting simplified spatial relationship direction. Reviewed against PR #29 at `fbfe6172183c582304f3130c12348f00f51d7f18` and follow-up head `78546dea3783b8096a63a07de84a598c6db46800`, following [metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md), [asset bench integration](asset-bench-integration-2026-12-19.md) and [extended 2D appearance](extended-2d-appearance-2026-12-19.md). The 2026-12-20 navigation/perception follow-up at PR head `669f26874cc972a3849bbbed7c0fd14691bd0020` establishes binary X/Z obstruction masks and their game-authored alternatives. No runtime experiments, asset productions, physical intersection tests, navigation/perception tests or animation feasibility checks were performed. Research only; no implementation authority.

## Agreed: physically meaningful world, sprite-oriented interactions

The owner identified a scope risk: an operation that is simple in a 3D rendering/physics engine may require a combinatorial set of sprite appearances in our engine. For example, tipping a stocked shelf would need suitable representations of the shelf, its individual contents in changing orientations and their composition. An asset bench coordinated animation experiment is evidence of offline production capability, not a game requirement or proof that arbitrary runtime physics is feasible.

Keep extended 2D. Spatial position and elevation, physical occupied volumes, support, containment and interaction semantics are valuable because they enable gameplay, not because they permit general 3D physics. Introduce physical interactions based on actual game needs and practical sprite production capabilities.

Favor explicit gameplay state transitions with authored visual representations and, where useful, authored motion. A closed/open door changes physical occupancy and passage; the animation represents that transition rather than determining gameplay truth by its pixels. Smooth movement and animation interpolation remain possible. Whether authoritative geometry must evolve through intermediate states for a particular interaction remains open.

| Interaction | Current research scope |
|---|---|
| Position, move, remove, pick up and place objects | Core use cases |
| Elevation and free horizontal rotation | Core spatial capabilities; gameplay restrictions can apply |
| Attach/detach, equip/unequip, carry/drop | Explicit gameplay operations; independent spatial positioning only where needed |
| Support, containment and equipment | Core gameplay relationship candidates |
| Open/close articulated objects; phased construction/disassembly | Explicit state changes with corresponding authored appearance/motion |
| Falling objects | Optional bounded mechanism (e.g. move to a lower support surface), not a full rigid-body simulator |
| Overturned object | Possible specifically authored alternative physical/visual state if justified |
| General pitch/roll, tumbling, shelf tipping cascades, arbitrary rigid-body collisions, structural collapse | Not initial engine-driving use cases; reconsider only for explicit game requirements |

An overturned chair could be represented through a separately authored model/state and corresponding sprite, optionally with a bespoke transition. No generic tipping capability follows. Do not prescribe falling or automatic support propagation merely because a support relationship exists.

## Agreed correction: free horizontal rotation

The directly overhead Zombie survival game must support free asset rotation. Earlier discussion of quarter-turn structural rotations must not become an engine restriction.

- Use the preferred bench-aligned Y-up convention (horizontal X/Z). Support freely positioned, horizontally rotated physical instances (yaw about the vertical axis) at the agreed centimetre position precision. The orientation encoding/precision is not selected. Position precision does not mandate voxel rasterization of rotated geometry.
- Distinguish model-local geometry, the placed orientation, and the available rendered directions. An individual game or building component may intentionally snap to quarter turns; that is a placement policy, not the general spatial model.
- In direct overhead orthographic projection, planar rotation around the registered pivot can rotate existing sprite color and compatible depth/coverage data coherently rather than preproduce every yaw. Verify transform sign, pixel sampling, registration, depth semantics and authored lighting compatibility. Camera-dependent lighting/shadows may need separate handling; no general physical pixel lighting implied.
- An oblique camera cannot generally reproduce physical yaw by rotating its projected sprite on screen. Select appropriate produced directions or other explicitly supported representations; directional sampling, snapping/quantization policy and suitability of oblique representation are still questions. Do not infer a selected Farm-Punk camera or require infinitely many directions.
- Free physical yaw implies rotated occupied volumes. Candidate broad-phase queries use conservative world axis-aligned bounds; narrower checks may inspect transformed compact placement footprints and elevation intervals as needed, not full original model geometry by default. No world-wide dense voxel occupancy, arbitrary pitch/roll runtime, or rigid-body solver is needed by this direction. Actual occupancy representation and query algorithms remain open.

## Agreed: unified world model, heterogeneous storage, ECS-like processing (2026-12-20)

The owner agreed to distinguish authoritative world state, ECS-like processing and derived spatial/presentation views. Do not equate the entire world with an ECS or assume every visible part or terrain cell needs a simulation entity.

- Persistent identity and relevant mutable state survive loading/unloading, visibility changes and transitions between detailed and background simulation. A resident or cupboard does not change domain identity because its active processing representation changes. Runtime entity handles and render handles are not necessarily durable identities.
- Individually simulated objects favor ECS-like capability composition (positioned, movable, interactive, articulated, storage provider, autonomous, etc.), not an inheritance hierarchy of static/dynamic/interactive object types.
- Specialized representations remain appropriate for bulk spatial data (resolved terrain patches/ground regions, optional derived heightfields, vegetation fields, water, decorative batches) and shared immutable model definitions. Static objects may still be entities where independent identity/component state is useful; no premature exclusion or blanket entity allocation based on unmeasured performance.
- Reusable physical model facts, materials, spatial interfaces and sprite productions are shared. Instances own relevant mutable state and refer to definitions rather than duplicate immutable geometry.
- Distinguish authoritative facts from derived representations. A model reference, position, yaw, door state, item location or appearance configuration can drive derived world volumes, navigation, inventory query views, sprite choices, animation and spatial indices. Cached views are not competing authorities.
- Explicit commands and simulation systems mutate the authoritative world through shared domain semantics; query/render/inspection projections reflect that state. Align with [activity and semantic-command research](activities-and-semantic-commands-2026-12-20.md) without selecting an ECS, persistence or CQRS implementation.

Detailed ECS component layouts, archetypes/sparse sets, runtime ID allocation, storage boundaries, scheduling, persistence and fidelity-transition representation remain for core architecture and representative workload evaluation.

The later [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md) agreement refines the earlier ECS-like terminology: keep persistent entities, components/attributes, heterogeneous storage and explicit gameplay relationships, while composing gameplay around discoverable semantic capabilities. ECS remains an implementation candidate, not an overarching architecture. The physical scene and sprite-projection boundaries do not change.

## Agreed: gameplay relationships are independent of spatial and visual representation

The owner clarified that a worn item is primarily sprite composition. The earlier idea of treating relative positioning and transform hierarchy as normal for wearing, carrying, support and attachment is superseded. Do not design a general-purpose 3D-style scene graph merely to compose sprites.

Separate three concerns:

| Concern | Meaning |
|---|---|
| Gameplay relationship | Equipped, contained, supported, carried, attached, owned, reserved, assigned; independent of rendering |
| Spatial representation | Independently queryable world position, elevation, yaw and occupancy where the domain needs them |
| Visual representation | Authored sprite composition, variants, layers, motion or independently positioned representation |

Two fundamental spatial cases: world-positioned objects with a meaningful world transform, and objects without an independent world position (e.g. abstract inventory items or worn clothing). An independently positioned object has one authoritative location; relative transforms or sampled anchors may resolve a position where justified, but are not a mandatory location mode or hierarchy. A visual attachment or sprite registration offset is presentation data, not evidence of a separate simulation transform or collision volume.

| Relationship | Example and consequence |
|---|---|
| Support | Carton on a pallet: independent world position; support facts may constrain moves. No automatic transform inheritance, gravity or friction implied. |
| Containment | Food in a refrigerator or chest: explicit inventory/container membership; may additionally have physical placements if gameplay needs them. |
| Equipment | Worn jacket, trousers, shoes: persistent item/condition and equipment state; compatible authored animation frames compose into the character. Generally no independent physical transform or collision volume. |
| Carrying | Held tool or box: gameplay membership; may be only an authored sprite component or may require an independently queryable spatial representation if justified. |
| Attachment | Installed door or construction part: explicit domain relationship or object state, not necessarily a separate physical instance or runtime parent. |
| Temporal ownership/access | Operational claims and access control independent of spatial transform; no general permanent property ownership system. |
| Region membership | Position inside room, work area or settlement: ordinarily a derived spatial query; explicit assignment/reservation is a different persistent fact. |

For a pallet move, the game operation may require a clear support surface, move supported items together or relocate them to valid placements; no automatic support propagation or falling simulation is selected. Keep distinct relationship semantics; a universal parent ID or untyped arbitrary relationship graph is not established as necessary. Exact relationship storage and consistency constraints remain open.

## Placement, storage and articulation implications

- Both physically placed and abstractly contained item representations should coexist. A visible shipping carton on a pallet has a position and fit/occupancy checks; the same carton in abstract storage need not have an independent transform, active collision, renderer or ECS entity. Transition between these forms preserves relevant persistent item identity. The [item vocabulary follow-up](items-and-gameplay-vocabulary-2026-12-20.md) establishes game-authored identity/collection granularity and optional shared gameplay capabilities. Exact inventory capacity/stacking and how each game chooses physical versus abstract storage remain design questions.
- Reuse resolved bench spatial interfaces (support and placement regions, openings, containment volumes and interaction anchors) where actual export permits. These serve spatial queries and command preconditions (fit, support, free space, reachability), not mandatory parenting. Locks, ownership, work and inventory permissions are game policy. An interaction anchor can describe where a character stands without attaching them to a workbench.
- Articulation can be state within one object: a cupboard with independent door states, one world transform, state-dependent physical occupancy and matched authored visual parts/motion. A part only needs its own identity when independently meaningful (removal, exchange, damage, etc.). Discrete vs intermediate occupancy for particular transitions remains to be determined.
- Rendering resolves equipped/held items and authored articulated parts via [extended 2D composition](extended-2d-appearance-2026-12-19.md). The bench handles compatible appearance/motion production; no runtime skeletal attachment system or per-garment collision is implied. A sampled interaction anchor can aid independent item placement when actually needed.

## Agreed: compact physical placement (2026-12-20)

The owner emphasized that the runtime operates on projected sprites, not original bench geometry. Treat resolved geometry as production input; consume compact spatial metadata rather than importing full voxel geometry by default. Investigate horizontal footprints with elevation intervals and named support, clearance, containment and interaction regions. Rectangles, yaw-rotated rectangles, circles and multiple elevation intervals are candidates, not a prescribed primitive set. Placement, movement obstruction and support may reuse data but need not have identical shapes. A pallet can expose a single elevated cargo support region without runtime reconstruction of its slats. Screen-space sprite overlap is not physical intersection.

Placement commands resolve intended position and support elevation, validate fit, occupancy and relevant clearance, apply game-specific constraints, then commit authoritative location and update derived views. Players and autonomous actors use shared semantic operations. Derive compact metadata during production where practical; author semantic interfaces where needed. Exact export, derivation and query algorithms require representative assets.

## Agreed: representative examples without unnecessary sprite complexity (2026-12-24)

The owner rejected the stocked shelf as the ordinary placement reference even without tipping. In an oblique/isometric projection, multiple levels and partial enclosure can require difficult sprite partitioning, depth composition, or position-specific item overlays. Do not assume that independent item sprites and depth maps alone solve all such cases; equally, do not assert that a sprite for every position is necessarily required without production evidence. Retain the shelf as an explicitly advanced composition challenge only, not a baseline gameplay, renderer or placement requirement.

Use complementary illustrative examples drawn from the existing FRESH experimental model catalog ([sprite bench PR #13](https://github.com/carlrabbit/ai-sprite-asset-bench/pull/13), inspected revision `697cd17bbd8bbc1d2635c95c62aa8f43b5eae8b3`). These are references for reasoning, not a game asset/prefab brief or a required integration scenario. The first genuine production remains game-led.

| Reference | Primary architectural purpose | Deliberate limit |
|---|---|---|
| Wooden pallet and shipping cartons | Ordinary physical placement at elevation, independent identity and sprites, support and occupancy, pickup/deposit, logistics and semantic command projections | One exposed support surface with non-stacked cartons; no automatic movement propagation or stacking requirement |
| Checkout counter | Placement on an exposed working surface, actor interaction positions, processing/transfer, activity and capability composition | No required checkout economy or game-specific transaction mechanism |
| Chest freezer | Abstract inventory, capacity, persistent processes (e.g. refrigeration, consumption or perishability where game-authored), fidelity transitions | No representation of every contained item and no mandatory refrigeration simulation |
| Outdoor bench | Seating/occupancy, interaction availability, character activities and motion, rest/social needs and contextual opportunities | No mandatory sitting, needs or social system |

The inspected pallet manifest describes a 120 × 80 × 15 cm model with a flat top and cargo support; the shipping carton manifest describes a 30 × 24 × 24 cm parametric model. The counter declares tabletop support and placement volume, the chest freezer containment volume, and the bench seating volume. These are authored model semantics, not proof of a runtime-ready export contract, sprite composition or game behavior. Ordinary placement should first be investigated with the pallet and a few independently placed cartons; stacking, enclosed multi-level storage and advanced occlusion may be explored only when justified. Existing physical elevation, support/containment, entity granularity and sprite composition directions remain unchanged.

## Agreed: scene visibility and visual picking (2026-12-20)

Visibility requirements inform production granularity: independently produced registered sprite partitions can expose roofs, floors, walls and interiors. A depth map cannot recover surfaces hidden during production. Produce needed surfaces independently rather than clipping original geometry at runtime. Distinguish presentation visibility (game-selected partitions, potentially fading), depth occlusion among participating sprites, and gameplay perception. Hiding a roof does not remove physical occupancy. Use ordinary registered color/depth sprite composition, consistent with the revised authored terrain patch direction.

Visual picking uses projected coverage and depth of displayed sprites, distinct from physical location queries and interaction eligibility. Resolve contributing render components to gameplay identity or meaningful component references as appropriate: jacket to character, cupboard door to cupboard or door component, independently placed can to can. Game policies determine selectable targets, visibility rules and interaction priorities. Runtime identity buffers and CPU-side coverage/depth picking are candidate implementations; neither is selected. Identity buffers are not required bench-authored textures.

## Agreed: independent model, render partition and entity boundaries (2026-12-20)

| Boundary | Decision criterion |
|---|---|
| Model | Independent authoring, configuration and reuse |
| Render partition | Independent presentation, visibility or composition |
| Component state | Independently mutable properties without requiring a separate entity |
| Simulation entity | Independent gameplay identity and lifecycle |
| Spatial instance | Independently queryable physical location where justified |

A house authored as one model exposing roof/floor partitions and a house assembled from reusable models can yield equivalent registered sprite compositions. Neither visibility nor picking alone requires separate models or entities. A named roof component may have condition and visibility state without an independent transform or lifecycle. Handcrafted buildings and player-built modular structures can coexist; rendering should not depend on authoring hierarchy. Preserve meaningful component references through production where needed, without requiring the original model hierarchy at runtime. Exact component addressing, export and prefab contracts remain open.

## Agreed: binary X/Z obstruction maps for navigation and perception (2026-12-20)

Use the same production philosophy as projected sprites: the bench can derive purpose-specific, camera-independent X/Z spatial masks from a resolved physical model during offline production; the engine consumes these or game-authored equivalents. No requirement to consume original voxel geometry. A mask uses a meaningful local origin/metric registration and can be positioned and freely yaw-rotated consistently with its instance. Mask resolution is independent of sprite pixel density and centimetre coordinate precision. Concrete rasterization, sampling, rotation, conservative coverage and export formats require representative evidence; no claim that bench already exports these outputs.

The owner explicitly restricted obstruction maps to binary values only. Keep at least the conceptual distinction between movement obstruction and visibility obstruction; a normal positioned table blocks movement but not views. No height-band obstruction maps, graded opacity/visibility maps or general volumetric line-of-sight calculations for initial scope. Compact placement footprints and elevation/clearance ranges remain useful for placing objects; they do not imply height-aware obstruction algorithms.

Illustrative game classifications (not universal material rules):

| Object/state | Movement blocked | View blocked |
|---|---|---|
| Normal positioned table | Yes | No |
| Concrete wall | Yes | Yes |
| Glass window | Yes | No |
| Low fence | Yes | No |
| Open door passage | No | No |
| Closed wooden door | Yes | Yes |

Bench metadata can provide projected shapes or appropriate authored masks; the game decides what blocks which query and can explicitly classify or override a shape. No compulsory navigation or perception map per sprite or asset. A fixed grid game can author blocked cells/areas directly without model metadata.

Resolve maps from independent model-derived contributions, game-authored areas (e.g. boundaries and blocked cells), and dynamic gameplay state (e.g. a closed door or new barricade). Preserve source contributions so removing a cupboard does not unblock a cell still obstructed by a wall. Overlapping positive blockers normally combine as a logical union; intentional game-authored overrides need clear precedence, not an assumed erase of independent blockers. Exact storage, update/invalidation and override rules remain open. Bitsets are an illustrative compact implementation, not a required format. An authoritative door state may choose an open/closed obstruction mask and corresponding visual representation; no animation frame or rendered pixel decides gameplay occupancy.

Retain physical elevation and multistory placement. Resolve the relevant navigable surface/floor or spatial context for a binary map rather than implement a general 3D navigation mesh or eye-height-dependent visibility. Stairs, ramps, ladders and other passages can provide explicit or derived navigable connections between surfaces; a binary obstruction map alone is insufficient to establish connectivity. How surface/level identity and sloped authored terrain patches integrate with that representation remains an implementation question, not a requirement for discrete global floor layers.

Navigation (reachability, routes, connectivity, movement costs) and perception (visibility, attention, awareness, noise and concealment) are separate consumers of resolved spatial facts. Terrain-dependent walking speed, tall-grass concealment, sound and attention are separate gameplay/simulation properties, not additional fractional obstruction values. Presentation visibility, sprite depth and visual picking remain separate from gameplay visibility. No acoustic simulation or specific pathfinding, horde or perception algorithm selected.

For the AI-first workflow, favor headless inspectability of blocked positions and contributing sources, reachable destinations, connections and visibility outcomes; visual debug overlays are useful supplementary evidence. Exact query/API and validation contracts remain open.

## Scene-management research conclusion (2026-12-20)

The owner agreed to conclude conceptual scene-management discussion. The settled direction comprises metric elevation, extended 2D, bench-produced sprites and relevant spatial metadata, heterogeneous authoritative world state and ECS-like processing, explicit gameplay relationships, optional relative transforms, compact placement data, gameplay-driven interactions, free yaw, independent model/partition/entity boundaries, partition-based visibility and projected visual picking. Vegetation remains independent. Terrain follows the revised constrained authored patch research, not a specialized runtime terrain geometry renderer.

Defer concrete spatial structures and intersection algorithms, metadata import/export, component addressing, picking/depth implementation and representative prefab instantiation to implementation planning. The binary spatial-input boundary for navigation/perception is now settled; concrete pathfinding, horde navigation, visibility checks, sound/attention mechanics and optimization remain separate research topics, alongside persistence/streaming/fidelity, vegetation simulation and concrete ECS/CQRS architecture. World streaming, persistence and simulation fidelity are the next suggested discussion, not an implementation sequence. No general scene graph or full physics engine selected. No new experiments or implementation authority.

Last assessed: 2026-12-20. Revalidate against representative asset productions, projection and runtime workloads. Authority impact: research only; no existing implementation contracts or milestones changed.
