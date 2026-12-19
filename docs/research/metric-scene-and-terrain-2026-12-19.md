# Metric scene and voxel terrain — 2026-12-19

## Status and source

Owner-agreed research direction for both Zombie survival and Farm-Punk, following the [asset bench integration discussion](asset-bench-integration-2026-12-19.md). Source: the owner's Game Simulation discussion of scene management, centimetre-scale positioning, elevation, heightfield terrain and terrain authoring/appearance on 2026-12-19; previous world/map research inspected at engine PR #29 revision `ce89c48fa9c4a25e14a0249d1a48e2724e45ce8d`. This is a selective planning record, not a runtime specification or a ready milestone. No new rendering experiments, asset bench productions, physics or navigation tests were performed.

The two major follow-up areas after adopting rich physical models are scene management and sprite composition (including clothing that cannot be baked as every possible combination). The owner wants to resolve scene management first, starting with the foundation and terrain. Detailed sprite composition and animation playback remain separate future discussions.

## Metric physical scene

The owner favors close alignment with the asset bench's physical spatial semantics: discrete positions at 1 cm precision, metric dimensions and physical elevation. The game world is spatially three-dimensional while presentation remains 2D. Distinct objects can occupy the same horizontal coordinates at different elevations, as in multistory buildings, shelves or bridges. Logical floors or rooms are semantic regions, not the fundamental elevation coordinate.

The engine should consume resolved physical facts where useful rather than derive physical dimensions from sprite pixels. This does not require the engine to read TypeScript, depend on Blockbench at runtime or adopt the bench's internal data structures. The existing game-controlled/offline production and hybrid physical composition/game-prefab boundary still applies.

Candidate implementation principles consistent with this direction:

- Store occupied volumes compactly using cuboids, sparse representations or hierarchies where suitable; centimetre precision is not a mandate to allocate one voxel per cubic centimetre. One cubic metre alone contains one million such cells.
- Distinguish physical occupancy from gameplay collision/traversability policy. Materials, support surfaces, openings and anchors can contribute to spatial queries, but a curtain and a concrete wall need not block movement identically. Export requirements are still to be verified against bench contracts.
- Keep physical/spatial instance hierarchy, transform parenting, support and containment, game ownership, rendering and entity identity distinct. The same can removed from a shelf retains its identity.
- Use derived spatial and navigation structures at workload-appropriate resolutions rather than centimetre-grid pathfinding. Simulation fidelity, streaming and render grouping need not share one resolution.
- Provide common queries over terrain and model geometry: occupied volume, nearest support below a point, available surfaces at a horizontal coordinate, intersections and contacted material, for eventual use by placement, movement, navigation and interaction.

No full 3D rigid-body physics or voxel mesh runtime is implied. Axis convention (bench Y-up vs engine elevation convention), rotations, actual occupancy storage, transform/attachment semantics and movement derivation remain undecided.

## Terrain: heightfield only, voxel appearance

The owner prefers a heightfield rather than volumetric or hybrid volumetric terrain. Complex formations (overhangs, caves, tunnels, cliffs with overhangs) and artificial structures (bridges, stairs, floors) are model instances, reusing the richer physical model system rather than adding a second general geometry system.

The owner also prefers a consistent voxel look for terrain, rather than making the games an art experiment. The working physical/visual design is a discrete heightfield with horizontal cell tops and exposed vertical step faces. Each horizontal terrain cell has one ground elevation; additional surfaces at the same horizontal position come from model instances.

World placement precision, terrain sample spacing and terrain elevation increments are independent. Exact values remain open (e.g. 25 cm horizontal samples and 10 cm steps were merely illustrations). Quantized surfaces may require movement smoothing or explicit traversal of larger steps; this is a later movement design issue, not permission to change physical terrain to smooth geometry.

A tunnel below an ordinary solid heightfield would be obstructed by ground. Candidate solutions are a lowered terrain region covered by physical models, or terrain exclusion footprints with model-provided surfaces. Avoid adding arbitrary subsurface voids to the heightfield as the default. Exact solid-ground and exclusion semantics are open; above-ground model-based passages require no such exception.

## Authoring and appearance

Replace the historical sprite-first terrain-authoring assumption with physical-first terrain plus independently authored appearance. Sprites and material productions remain useful downstream; no mandate to render terrain as a mesh or to abandon sprites.

| Authoring concern | Working ownership and direction |
|---|---|
| Elevation and geography | Game-side procedural, code-based authoring with explicit local overrides; define coastline, hills, valleys, terraces, road/river profiles, flattened construction sites. |
| Surface material distribution | Game-side spatial fields for grass, soil, sand, asphalt, stone etc.; independent of elevation. |
| Appearance | Investigate reusable bench-authored voxel surface/material models and productions: top and exposed-side appearances, deterministic variations, procedural detail, compatible scale/lighting and physical descriptors. |
| Physical details | Trees, rocks, buildings and interactive objects use configured bench model instances; purely cosmetic surface variation need not create entities. |
| Environmental/game-specific fields | Separate from elevation; ground sound and movement properties for Zombie survival; cultivation, moisture and fertility where useful to Farm-Punk. Sampling need not be identical. |
| World tools | Game development tooling owns geographic definition, resolved terrain data, procedural operations, preview and structural verification; the bench is not a general island editor. |

Representative operations include raise/lower, flatten, terrace, carve, assign material, exclude and populate. These express desired terrain features rather than manually painting every tile. Deterministic generation and local explicit overrides can support handcrafted island regions as readily as procedural ones; no requirement that either game use a fully randomly generated world. Preserve the earlier agent-friendly semantic operations, reproducible source, headless inspection and optional visual review without requiring GUI painting.

Distinguish authored initial world, resolved heightfield/material fields, and persistent runtime changes as a working design. Cultivation, path creation and foundation preparation motivate investigating runtime changes; supported operations, persistence and save compatibility remain to be defined.

## Rendering and follow-up questions

Generate visible top and exposed vertical faces from adjacent height samples. Candidate rendering paths are direct rendering of simple stepped geometry with compatible surface appearances, or generated/baked 2D terrain chunks carrying registered color/depth. Neither is selected. Evaluate against the same physical truth, projection and depth-registration requirements as independently positioned object sprites; elevation alone does not solve world occlusion.

Open research:
- Coordinate-axis conversion, terrain cell spacing/elevation increments, chunking and sparse physical occupancy representation.
- Exact terrain exclusion/solid-ground policy for basements and tunnels; support/placement and traversability rules.
- Terrain material composition and transitions between paths, grass, soil, beaches etc. without combinatorial hand-authored transition sprites.
- Bench production/export of reusable top/side appearance and relevant material metadata; no claim that this contract exists today.
- Direct rendering vs generated color/depth chunks, affected rebuilds, registration, performance and visibility.
- Runtime terrain modification and persistence, terrain authoring API, validation and workbench preview.
- Subsequent scene topics: physical instance transforms, hierarchy/relationships, streaming, sprite composition for clothing/equipment, independent animation playback and world depth compositing.

Last assessed: 2026-12-19. Revalidate when coordinate, terrain, material, rendering or scene import contracts are selected, or representative integration evidence becomes available. Authority impact: research only; existing runtime/terrain specs, active milestones and renderer choice unchanged.
