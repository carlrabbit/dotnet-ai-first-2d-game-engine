# Physical scene instances and extended-2D interactions — 2026-12-19

## Status and source

Current owner-agreed planning direction, with explicitly open scene architecture questions. Source: Game Simulation scene discussion on 2026-12-19, including physical instance relationships, the owner's objection to shelf tipping as an engine-driving use case, and explicit correction that the direct-overhead Zombie survival game rotates assets freely. Follow-up on 2026-12-20: owner agreed to a unified world model with specialized storage and ECS-like processing, then clarified that worn items are primarily sprite composition and agreed to the resulting simplified spatial relationship direction. Reviewed against PR #29 at `fbfe6172183c582304f3130c12348f00f51d7f18` and follow-up head `78546dea3783b8096a63a07de84a598c6db46800`, following [metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md), [asset bench integration](asset-bench-integration-2026-12-19.md) and [extended 2D appearance](extended-2d-appearance-2026-12-19.md). No runtime experiments, asset productions, physical intersection tests or animation feasibility checks were performed. Research only; no implementation authority.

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
- Free physical yaw implies rotated occupied volumes. Candidate broad-phase queries use conservative world axis-aligned bounds; narrower checks inspect transformed model-local volumes as needed. No world-wide dense voxel occupancy, arbitrary pitch/roll runtime, or rigid-body solver is needed by this direction. Actual occupancy representation and query algorithms remain open.

## Agreed: unified world model, heterogeneous storage, ECS-like processing (2026-12-20)

The owner agreed to distinguish authoritative world state, ECS-like processing and derived spatial/presentation views. Do not equate the entire world with an ECS or assume every visible part or terrain cell needs a simulation entity.

- Persistent identity and relevant mutable state survive loading/unloading, visibility changes and transitions between detailed and background simulation. A resident or cupboard does not change domain identity because its active processing representation changes. Runtime entity handles and render handles are not necessarily durable identities.
- Individually simulated objects favor ECS-like capability composition (positioned, movable, interactive, articulated, storage provider, autonomous, etc.), not an inheritance hierarchy of static/dynamic/interactive object types.
- Specialized representations remain appropriate for bulk spatial data (resolved terrain patches/ground regions, optional derived heightfields, vegetation fields, water, decorative batches) and shared immutable model definitions. Static objects may still be entities where independent identity/component state is useful; no premature exclusion or blanket entity allocation based on unmeasured performance.
- Reusable physical model facts, materials, spatial interfaces and sprite productions are shared. Instances own relevant mutable state and refer to definitions rather than duplicate immutable geometry.
- Distinguish authoritative facts from derived representations. A model reference, position, yaw, door state, item location or appearance configuration can drive derived world volumes, navigation, inventory query views, sprite choices, animation and spatial indices. Cached views are not competing authorities.
- Explicit commands and simulation systems mutate the authoritative world through shared domain semantics; query/render/inspection projections reflect that state. Align with [activity and semantic-command research](activities-and-semantic-commands-2026-12-20.md) without selecting an ECS, persistence or CQRS implementation.

Detailed ECS component layouts, archetypes/sparse sets, runtime ID allocation, storage boundaries, scheduling, persistence and fidelity-transition representation remain for core architecture and representative workload evaluation.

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
| Support | Cup on a table: independent world position; support facts may constrain moves. No automatic transform inheritance, gravity or friction implied. |
| Containment | Food in a refrigerator or chest: explicit inventory/container membership; may additionally have physical placements if gameplay needs them. |
| Equipment | Worn jacket, trousers, shoes: persistent item/condition and equipment state; compatible authored animation frames compose into the character. Generally no independent physical transform or collision volume. |
| Carrying | Held tool or box: gameplay membership; may be only an authored sprite component or may require an independently queryable spatial representation if justified. |
| Attachment | Installed door or construction part: explicit domain relationship or object state, not necessarily a separate physical instance or runtime parent. |
| Ownership/reservation | Persistent game-side associations, independent of spatial transform. |
| Region membership | Position inside room, work area or settlement: ordinarily a derived spatial query; explicit assignment/reservation is a different persistent fact. |

For a table move, the game operation may require clear surfaces, move supported items together or relocate them to valid placements; no automatic support propagation or falling simulation is selected. Keep distinct relationship semantics; a universal parent ID or untyped arbitrary relationship graph is not established as necessary. Exact relationship storage and consistency constraints remain open.

## Placement, storage and articulation implications

- Both physically placed and abstractly contained item representations should coexist. A visible can on a shelf has a position and fit/occupancy checks; a can in an abstract backpack or chest need not have an independent transform, active collision, renderer or ECS entity. Transition between these forms preserves relevant persistent item identity. The [item vocabulary follow-up](items-and-gameplay-vocabulary-2026-12-20.md) establishes game-authored identity/collection granularity and optional shared gameplay capabilities. Exact inventory capacity/stacking and how each game chooses physical versus abstract storage remain design questions.
- Reuse resolved bench spatial interfaces (support and placement regions, openings, containment volumes and interaction anchors) where actual export permits. These serve spatial queries and command preconditions (fit, support, free space, reachability), not mandatory parenting. Locks, ownership, work and inventory permissions are game policy. An interaction anchor can describe where a character stands without attaching them to a workbench.
- Articulation can be state within one object: a cupboard with independent door states, one world transform, state-dependent physical occupancy and matched authored visual parts/motion. A part only needs its own identity when independently meaningful (removal, exchange, damage, etc.). Discrete vs intermediate occupancy for particular transitions remains to be determined.
- Rendering resolves equipped/held items and authored articulated parts via [extended 2D composition](extended-2d-appearance-2026-12-19.md). The bench handles compatible appearance/motion production; no runtime skeletal attachment system or per-garment collision is implied. A sampled interaction anchor can aid independent item placement when actually needed.

## Remaining research

The agreed spatial direction is a spatially indexed world with independently positioned objects where needed, explicit gameplay relationships and independently composed visual representations. Preserve one authority for each object's relevant state and identity, without forcing a general scene hierarchy or a universal ECS storage mechanism.

Next discuss physical placement and collision/fit validation: use resolved model cuboids directly versus compact engine-specific derived occupancy/support data, including yaw-aware queries. Actual metadata export, collision policy, spatial storage/indexing, transform exceptions, articulation states, storage/gameplay constraints and persistence/streaming remain open. No particular scene graph, ECS implementation, storage layout or algorithm selected. These are research questions, not a milestone sequence.

Last assessed: 2026-12-20. Revalidate upon concrete scene/asset export, camera, projection, direction/animation registration, ECS or spatial/persistence decisions and representative workload evidence. Authority impact: research only; no existing implementation contracts or milestones changed.
