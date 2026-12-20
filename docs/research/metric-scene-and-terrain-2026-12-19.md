# Metric scene and voxel terrain — 2026-12-19

## Status and source

Owner-agreed research direction for both Zombie survival and Farm-Punk, following the [asset bench integration discussion](asset-bench-integration-2026-12-19.md). Source: the owner's Game Simulation discussion of scene management, centimetre-scale positioning, elevation, heightfield terrain, terrain authoring/appearance, material production, independent vegetation and the closing terrain decisions on 2026-12-19; previous world/map research inspected at engine PR #29 revision `ce89c48fa9c4a25e14a0249d1a48e2724e45ce8d`. This is a selective planning record, not a runtime specification or a ready milestone. No new rendering experiments, asset bench productions, physics or navigation tests were performed.

The two major follow-up areas after adopting rich physical models are scene management and sprite composition (including clothing that cannot be baked as every possible combination). The owner wants to resolve scene management first, starting with the foundation and terrain. The parallel [extended 2D appearance discussion](extended-2d-appearance-2026-12-19.md) now records the agreed sprite/variant/composition and procedural artwork boundary; detailed composition and animation playback contracts remain open.

## Metric physical scene

The owner favors close alignment with the asset bench's physical spatial semantics: discrete positions at 1 cm precision, metric dimensions and physical elevation. The game world is spatially three-dimensional while presentation remains 2D. Distinct objects can occupy the same horizontal coordinates at different elevations, as in multistory buildings, shelves or bridges. Logical floors or rooms are semantic regions, not the fundamental elevation coordinate.

The engine should consume resolved physical facts where useful rather than derive physical dimensions from sprite pixels. This does not require the engine to read TypeScript, depend on Blockbench at runtime or adopt the bench's internal data structures. The existing game-controlled/offline production and hybrid physical composition/game-prefab boundary still applies.

Candidate implementation principles consistent with this direction:

- Store occupied volumes compactly using cuboids, sparse representations or hierarchies where suitable; centimetre precision is not a mandate to allocate one voxel per cubic centimetre. One cubic metre alone contains one million such cells.
- Distinguish physical occupancy from gameplay collision/traversability policy. Materials, support surfaces, openings and anchors can contribute to spatial queries, but a curtain and a concrete wall need not block movement identically. Export requirements are still to be verified against bench contracts.
- Keep physical/spatial instance hierarchy, transform parenting, support and containment, game ownership, rendering and entity identity distinct. The same can removed from a shelf retains its identity.
- Use derived spatial and navigation structures at workload-appropriate resolutions rather than centimetre-grid pathfinding. Simulation fidelity, streaming and render grouping need not share one resolution.
- Provide common queries over terrain and model geometry: occupied volume, nearest support below a point, available surfaces at a horizontal coordinate, intersections and contacted material, for eventual use by placement, movement, navigation and interaction.

No full 3D rigid-body physics or voxel mesh runtime is implied. The preferred starting convention is bench-aligned Y-up with X/Z horizontal, integer centimetre positions and meaningful model pivots. Free horizontal yaw is an agreed scene capability (especially for the direct-overhead Zombie survival game); optional quarter-turn structural snapping is game/placement policy, not an engine restriction. Production-time size configuration remains a candidate. General pitch/roll and rigid-body dynamics are not initial use cases; physical orientation and available sprite directions remain separate. See [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md). Investigate sparse instances referencing shared volume definitions, with a chunked broad-phase index and detailed geometry queries where needed. Actual occupancy storage, movement derivation and limited transform dependencies remain undecided. The 2026-12-20 scene follow-up settled persistent identity independent of active processing, heterogeneous world storage, typed gameplay relationships and optional independent physical positioning; worn items are primarily sprite composition, not transform children.

## Terrain: heightfield only, voxel appearance

The owner prefers a heightfield rather than volumetric or hybrid volumetric terrain. Complex formations (overhangs, caves, tunnels, cliffs with overhangs) and artificial structures (bridges, stairs, floors) are model instances, reusing the richer physical model system rather than adding a second general geometry system.

The owner also prefers a consistent voxel look for terrain, rather than making the games an art experiment. The working physical/visual design is a discrete heightfield with horizontal cell tops and exposed vertical step faces. Each horizontal terrain cell has one ground elevation; additional surfaces at the same horizontal position come from model instances.

World placement precision, terrain sample spacing and terrain elevation increments are independent. Favor uniform, world-configurable terrain sampling rather than adaptive resolution. Exact values remain open (25 cm horizontal samples and 10 cm steps are suggested initial investigation values, not fixed defaults). At the illustrative 32 pixels/metre production scale, a 25 cm horizontal cell spans eight unprojected pixels; the actual scale/profile remains game-dependent. Quantized surfaces may require movement smoothing or explicit traversal of larger steps; this is a later movement design issue, not permission to change physical terrain to smooth geometry.

A tunnel below an ordinary solid heightfield would be obstructed by ground. Prefer an authored lowered terrain region covered by physical models to preserve the single-elevation invariant; reserve terrain exclusion footprints as a fallback if representative structures cannot be authored convincingly this way. Model covers must match adjoining terrain appearance. Avoid arbitrary subsurface voids and general underground excavation. Exact solid-ground/exclusion semantics are open; above-ground model-based passages require no such exception.

## Authoring and appearance

Replace the historical sprite-first terrain-authoring assumption with physical-first terrain plus independently authored appearance. Sprites and material productions remain useful downstream; no mandate to render terrain as a mesh or to abandon sprites.

| Authoring concern | Working ownership and direction |
|---|---|
| Elevation and geography | Game-side procedural, code-based authoring with explicit local overrides; define coastline, hills, valleys, terraces, road/river profiles, flattened construction sites. |
| Surface material distribution | Game-side spatial fields for grass, soil, sand, asphalt, stone etc.; independent of elevation. |
| Appearance | Flat surface-local textures for tops and exposed sides, produced through reusable bench material/surface authoring; seeded variants where useful. No required relief, normal maps, baked vegetation or advanced material graph. |
| Physical details | Rocks, buildings and other physical objects use configured bench model instances. Vegetation is an independent simulation concern; purely cosmetic surface variation need not create entities. |
| Environmental/game-specific fields | Separate from elevation; ground sound and movement properties for Zombie survival; cultivation, moisture and fertility where useful to Farm-Punk. Sampling need not be identical. |
| World tools | Game development tooling owns geographic definition, resolved terrain data, procedural operations, preview and structural verification; the bench is not a general island editor. |

Representative operations include raise/lower, flatten, terrace, carve and assign material; model/vegetation population can be coordinated by world authoring. Lowering terrain is preferred to an exclusion operation. These express desired terrain features rather than manually painting every tile. Deterministic generation and local explicit overrides can support handcrafted island regions as readily as procedural ones; no requirement that either game use a fully randomly generated world. Preserve the earlier agent-friendly semantic operations, reproducible source, headless inspection and optional visual review without requiring GUI painting.

Distinguish authored initial world, resolved heightfield/material fields, and persistent runtime changes as a working design. Cultivation, path creation and foundation preparation motivate investigating runtime changes; supported operations, persistence and save compatibility remain to be defined.

## Materials and vegetation: agreed simplification

The owner explicitly rejected the need for relief maps or complex terrain detailing: flat textures are adequate for the directly overhead Zombie survival and Farm-Punk requires a vegetation simulation anyway, including grass. Preserve the separation between generic physical material identity, authored surface appearance and game-side application of terrain surfaces. Do not introduce a competing material authoring stack in the engine.

- Use bench-authored flat top and exposed-side textures in surface-local coordinates. Select and distribute authored texture variants where useful; texture repetition/patch size need not equal physical terrain cell size (e.g. a 2 m patch may span multiple 25 cm samples). Texture output, seamless boundaries, scale and lighting compatibility require an actual production investigation; no current bench contract is claimed.
- Start with discrete material boundaries: straight boundaries for engineered surfaces, deterministic irregular edges for natural transitions. Avoid material-pair autotile combinations or complex blending; exact authoring and variation methods remain open.
- Keep gameplay interpretation separate from physical descriptors: materials can inform ground-contact sound, movement and agricultural behavior without embedding these rules in bench models. Use surface material and optional independent soil fields initially; no general geological strata or subsurface resource model is justified.
- Surface appearance can reflect state via simple variant selection or cheap visual modifiers when useful (e.g. wet/dry soil or cultivation). Do not prescribe runtime shaders or a combinatorial texture catalog.

Vegetation is separate from terrain, not a terrain appearance modifier or baked protrusion. The games share a potential vegetation foundation (distribution, species, density, height, appearance, removal), with different gameplay demands. Farm-Punk needs vegetation growth, condition and agriculture; Zombie survival can use ground textures alone where grass has no gameplay significance, and independent vegetation for meaningful concealment, movement and noise. A grassland texture describes ground appearance, not simulated tall grass. Perception should query physical vegetation density/height and character posture as needed, not infer concealment from rendered pixels.

Candidate representations are spatial vegetation fields for dense grass/weeds and individual physical/simulation instances for plants with meaningful identity, such as trees and crops. No entity per blade of grass is implied. Representation, growth, interaction and rendering are subsequent vegetation research, not finalized terrain contracts.

## Remaining terrain boundaries

- Water: favor separate authored water regions/surface elevation or field, independent of terrain and vegetation. Depth derives from water elevation relative to underlying ground; no fluid, tide, wave or flood simulation is required initially. Extent, rivers and gameplay behavior remain open.
- Terrain modification: distinguish elevation, surface material and environmental/game fields; watering or cultivating should not automatically rebuild geometry. Query relevant scene occupancy before changing ground and allow game-side accept/reject policy (e.g. initially reject lowering beneath a building; vegetation may respond independently). No structural stress simulation. Persist changes relative to authored world as a candidate; exact granularity and storage remain open.
- Chunking: large islands motivate chunked terrain storage/access, but terrain storage, render chunks, spatial indexing and loaded/background simulation regions need not share boundaries or sizes. Select them from actual workloads.
- Visibility: raised terrain may occlude objects in an oblique view. General scene visibility and shared depth registration, not a special terrain-only visibility system, should address this.

The terrain direction is sufficiently settled for current research. The scene discussion continues with physical instances and spatial relationships (placement, support, attachment, containment, articulation and movement); sprite composition is a parallel discussion and vegetation remains its own later decision surface. This is a discussion order, not an implementation milestone sequence.

## Rendering and follow-up questions

Generate visible top and exposed vertical faces from adjacent height samples. Candidate rendering paths are direct rendering of simple stepped geometry with compatible surface appearances, or generated/baked 2D terrain chunks carrying registered color/depth. Direct rendering is the preferred initial investigation candidate: regular top/side faces and potential coalescing of compatible adjacent faces, with straightforward affected updates. Neither path is selected as implementation. Evaluate against the same physical truth, projection and depth-registration requirements as independently positioned object sprites; elevation alone does not solve world occlusion.

Open research:
- Confirm bench-aligned axis convention, exact transform rules, terrain cell spacing/elevation increments, chunking and sparse physical occupancy representation.
- Exact terrain exclusion/solid-ground policy for basements and tunnels; support/placement and traversability rules.
- Concrete discrete material boundary/variation operations and surface texture production, without combinatorial hand-authored transition sprites; no advanced relief rendering research required.
- Bench production/export of reusable top/side appearance and relevant material metadata; no claim that this contract exists today.
- Direct rendering vs generated color/depth chunks, affected rebuilds, registration, performance and visibility.
- Runtime terrain modification and persistence, terrain authoring API, validation and workbench preview; water fields and vegetation mechanics/representation when their own design discussions occur.
- Subsequent scene topics: physical instance transforms, hierarchy/relationships, streaming, sprite composition for clothing/equipment, independent animation playback and world depth compositing.

Last assessed: 2026-12-19. Revalidate when coordinate, terrain, material, rendering or scene import contracts are selected, or representative integration evidence becomes available. Authority impact: research only; existing runtime/terrain specs, active milestones and renderer choice unchanged.
