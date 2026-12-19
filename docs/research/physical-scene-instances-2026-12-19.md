# Physical scene instances and extended-2D interactions — 2026-12-19

## Status and source

Current owner-agreed planning direction, with explicitly open scene architecture questions. Source: Game Simulation scene discussion on 2026-12-19, including physical instance relationships, the owner's objection to shelf tipping as an engine-driving use case, and explicit correction that the direct-overhead Zombie survival game rotates assets freely. Reviewed against PR #29 at `fbfe6172183c582304f3130c12348f00f51d7f18`, following [metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md), [asset bench integration](asset-bench-integration-2026-12-19.md) and [extended 2D appearance](extended-2d-appearance-2026-12-19.md). No runtime experiments, asset productions, physical intersection tests or animation feasibility checks were performed. Research only; no implementation authority.

## Agreed: physically meaningful world, sprite-oriented interactions

The owner identified a scope risk: an operation that is simple in a 3D rendering/physics engine may require a combinatorial set of sprite appearances in our engine. For example, tipping a stocked shelf would need suitable representations of the shelf, its individual contents in changing orientations and their composition. An asset bench coordinated animation experiment is evidence of offline production capability, not a game requirement or proof that arbitrary runtime physics is feasible.

Keep extended 2D. Spatial position and elevation, physical occupied volumes, support, containment and interaction semantics are valuable because they enable gameplay, not because they permit general 3D physics. Introduce physical interactions based on actual game needs and practical sprite production capabilities.

Favor explicit gameplay state transitions with authored visual representations and, where useful, authored motion. A closed/open door changes physical occupancy and passage; the animation represents that transition rather than determining gameplay truth by its pixels. Smooth movement and animation interpolation remain possible. Whether authoritative geometry must evolve through intermediate states for a particular interaction remains open.

| Interaction | Current research scope |
|---|---|
| Position, move, remove, pick up and place objects | Core use cases |
| Elevation, freely rotate horizontally, attach/detach | Core spatial capabilities; gameplay restrictions can apply |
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

## Candidate foundations for next discussion (not decided contracts)

- Reusable immutable model definitions (geometry, materials, spatial interfaces, sprite productions) versus mutable physical instances (identity, transform, condition, relevant state). Share geometry where practical; do not assume one part equals one entity.
- Distinguish physical instance, render instance, game simulation entity and spatial region. Important open question: whether all placed physical objects are ordinary ECS entities, or whether static/decorative instances can be represented more economically. Do not choose an ECS or persistence architecture here.
- Spatial support, transform parenting, containment, attachment, carrying, equipment, room membership and ownership have distinct consequences. A cup on a table, items inside a fridge and a fridge's articulated door need not follow the same transforms. A move, pick-up or drop may change relationships without changing item identity. Investigate relationship constraints and query/command semantics with game cases rather than assume a universal parent ID.
- Reuse resolved bench spatial interfaces (support and placement regions, openings, containment volumes and interaction anchors) where actual export permits. Fit, free space and support are physical questions; locks, access, ownership, work and inventory rules are game policy. Export capabilities require later verification.
- Physical item identity across placement, carrying, storage and retrieval is a promising basis. Not every stored item needs an active world transform, collision volume, render instance or ECS entity. Visible stock on a shelf versus abstract backpack storage illustrates the unresolved physical/abstract storage boundary.
- Distinguish persistent object state, loaded spatial instances, active simulation entities and visible render instances. Loading and unloading must not be assumed to discard changes; actual persistence, stable identity, streaming and fidelity contracts remain open.

Next decision surfaces: instance/entity identity and authority; transform relationships; placement/support/containment; physical versus abstract storage; discrete articulation occupancy and appropriate authored representations; persistence and streaming. Continue sprite composition independently under the extended-2D boundary. These are discussion topics, not a milestone sequence.

Last assessed: 2026-12-19. Revalidate upon concrete scene/asset export, camera, projection, direction/animation registration, ECS or spatial/persistence decisions and representative workload evidence. Authority impact: research only; no existing implementation contracts or milestones changed.
