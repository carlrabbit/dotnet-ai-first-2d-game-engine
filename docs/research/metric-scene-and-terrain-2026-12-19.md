# Metric scene and authored terrain patches — 2026-12-19 / 2026-12-20

## Owner decision — 2026-12-27: planar geography and model elevation

Geography is a flat X/Z plane. Geographic elevation, slope and seam constraints are authoring inputs only; resolved terrain is registered model placements plus authored material regions, binary navigation restrictions and explicit connections. Model Y remains meaningful for placement and rendering, including floors, bridges and tunnels. Navigation is planar within an applicable context; distinct contexts may share X/Z, and connections express traversal without geometric slope inference. Context identity and traversal implementation belong to the navigation milestone. No runtime terrain heightfield, elevation/slope lookup, support-surface reconstruction or elevation-banded obstruction maps. Earlier conflicting terrain elevation/support proposals below are superseded; general model placement elevation remains unchanged.


## Status and source

Owner-agreed research direction for both Zombie survival and Farm-Punk, following the [asset bench integration discussion](asset-bench-integration-2026-12-19.md). Source: the owner's Game Simulation discussion of scene management, centimetre-scale positioning, elevation, heightfield terrain, terrain authoring/appearance, material production, independent vegetation and the closing terrain decisions on 2026-12-19; previous world/map research inspected at engine PR #29 revision `ce89c48fa9c4a25e14a0249d1a48e2724e45ce8d`. This is a selective planning record, not a runtime specification or a ready milestone. No new rendering experiments, asset bench productions, physics or navigation tests were performed.

**Superseding follow-up (2026-12-20):** The owner reopened terrain after the animation discussion and agreed to general physical elevation combined with constrained/derived terrain patches using authored sprite models. Source: Game Simulation discussion of flat versus elevated terrain, constraint- and patch-driven authoring, boundary compatibility, materials and depth. Reviewed against PR #29 at `a0739a0f1263c1075fdf99fdf57fa8e5fae200df`. The former heightfield-only directly rendered stepped-face preference is superseded; its rationale remains in Git history. Physical elevation, metric scene semantics, material separation and independent vegetation are retained. The new direction is planning research, not a demonstrated production capability.

The two major follow-up areas after adopting rich physical models are scene management and sprite composition (including clothing that cannot be baked as every possible combination). The owner wants to resolve scene management first, starting with the foundation and terrain. The parallel [extended 2D appearance discussion](extended-2d-appearance-2026-12-19.md) now records the agreed sprite/variant/composition and procedural artwork boundary; detailed composition and animation playback contracts remain open.

## Metric physical scene

The owner favors close alignment with the asset bench's physical spatial semantics: discrete positions at 1 cm precision, metric dimensions and physical elevation. The game world is spatially three-dimensional while presentation remains 2D. Distinct objects can occupy the same horizontal coordinates at different elevations, as in multistory buildings, bridges or cartons supported above ground on a pallet. Logical floors or rooms are semantic regions, not the fundamental elevation coordinate.

The engine should consume resolved physical facts where useful rather than derive physical dimensions from sprite pixels. This does not require the engine to read TypeScript, depend on Blockbench at runtime or adopt the bench's internal data structures. The existing game-controlled/offline production and hybrid physical composition/game-prefab boundary still applies.

Candidate implementation principles consistent with this direction:

- Favor compact projected footprints with elevation/support information for placement; no full resolved voxel geometry import by default. Centimetre precision is not a mandate to allocate one voxel per cubic centimetre. One cubic metre alone contains one million such cells.
- Distinguish physical occupancy from gameplay collision/traversability policy. Materials, support surfaces, openings and anchors can contribute to spatial queries, but a curtain and a concrete wall need not block movement identically. Export requirements are still to be verified against bench contracts.
- Keep physical/spatial instance hierarchy, transform parenting, support and containment, game ownership, rendering and entity identity distinct. The same carton removed from a pallet retains its identity.
- Use derived spatial and navigation structures at workload-appropriate resolutions rather than centimetre-grid pathfinding. Simulation fidelity, streaming and render grouping need not share one resolution.
- Provide common queries over terrain and model geometry: occupied volume, nearest support below a point, available surfaces at a horizontal coordinate, intersections and contacted material, for eventual use by placement, movement, navigation and interaction.

No full 3D rigid-body physics or voxel mesh runtime is implied. The preferred starting convention is bench-aligned Y-up with X/Z horizontal, integer centimetre positions and meaningful model pivots. Free horizontal yaw is an agreed scene capability (especially for the direct-overhead Zombie survival game); optional quarter-turn structural snapping is game/placement policy, not an engine restriction. Production-time size configuration remains a candidate. General pitch/roll and rigid-body dynamics are not initial use cases; physical orientation and available sprite directions remain separate. See [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md). Investigate sparse instances referencing shared volume definitions, with a chunked broad-phase index and detailed geometry queries where needed. Actual occupancy storage, movement derivation and limited transform dependencies remain undecided. The 2026-12-20 scene follow-up settled persistent identity independent of active processing, heterogeneous world storage, typed gameplay relationships and optional independent physical positioning; worn items are primarily sprite composition, not transform children.

## Agreed terrain direction: general elevation, constrained authored representations

Separate physical scene elevation, natural ground elevation and terrain rendering. Multistory buildings, bridges, pallets and other elevated model surfaces do not require a terrain heightfield. Flat ground is a valid baseline, especially for the directly overhead zombie game; a potentially oblique Farm-Punk landscape may benefit more visibly from hills, valleys and terraces. Both games retain physical elevation. A heightfield can be valuable authoring input even when its unconstrained geometry is unsuitable for sprite-based presentation.

Use a general elevation system with ground represented by compatible authored terrain patches or flat material regions. The bench provides physical model/surface descriptions and produced sprites; the game resolves geographic intent against available representations. Do not require a general geometry-based runtime terrain renderer, terrain meshes, arbitrary volumetric excavation or dynamic elevation deformation. Cliffs, ramps, plateaus, complex formations and structures can use the same physical asset and sprite composition mechanisms as other scene objects. Specialized terrain storage and world authoring remain possible; no entity per patch or ground sample is required. Preserve the voxel appearance preference; exact slope discretization remains open.

Two complementary modes may coexist:
- **Constraint-driven:** define desired elevations, slopes, materials, geographic features and explicit local constraints; derive/select compatible patches.
- **Patch-driven:** explicitly place and configure authored patches; derive the corresponding ground elevation and surfaces.

A desired heightfield is prospective authoring data, not a competing authoritative physical world. Once resolved, actual patch surfaces determine elevation/support; do not retain mismatching physical and visual profiles as independent truths. Flat terrain can remain ordinary material regions without unnecessarily producing a unique large sprite for every flat area. Determine concrete storage, sampling, resolution and representation from actual workloads; the former illustrative uniform 25 cm samples and 10 cm steps are not retained defaults.

Game tooling owns geographic definition, deterministic procedural operations, explicit local overrides, patch selection/validation, preview and inspection. The bench owns physical models, appearance and offline production. Prefer selection from available produced variants, with configurable new bench productions during development where useful; runtime uses already produced assets. Neither universal random-world generation nor a general-purpose island editor in the bench is implied.

## Patch boundaries and compatibility

Prefer simple boundary elevation profiles expressed relative to a registered patch origin. A matching seam needs compatible physical elevations along the entire shared edge, not merely at its endpoints. Start with constant-height edges, straight inclined edges (potentially with consistent voxel-stepped sampling), and explicit cliff/step formations for intentional discontinuities. Avoid arbitrary edge geometry until demonstrated necessary.

Different patch dimensions may share a boundary under common alignment: a 10 m flat patch can border two 5 m patches if the profiles agree over each shared segment. Exact grid, edge sampling, tolerances, rotation rules and handling of unmatched/intentional vertical faces remain open. Free physical yaw in the overhead game remains supported; terrain-specific orientation and alignment restrictions can apply to ensure compatibility.

A configurable slope model might support 30–60 degrees at production time, while produced sprites represent individual configured profiles (e.g. 30, 45, 60 degrees). Select a compatible produced representation rather than assuming a single image has arbitrary physical slope geometry. Exact variant spacing, acceptable visual approximation and fit policy remain open; the numbers are illustrative only.

Candidate useful metadata: physical footprint, elevation/support profile, boundary elevations, compatible orientations, slope/configuration identity, surface material and registered color/depth representation. Reuse generic physical model metadata where practical; no new schema or claim of current bench export support is made.

Resolve patch compatibility during authoring/production where possible. Runtime uses resolved layouts, with any necessary gameplay-side placement validation for actual world changes. No requirement to continuously solve the whole terrain layout.

## Material continuity and vegetation

Preserve the distinction between physical material identity, visual appearance and game-specific interpretation. A grass-covered slope and flat grass surface can share the same gameplay material. Ground-contact movement/sound and independent soil/fertility/moisture fields need not follow sprite boundaries or share identical sampling.

Visual seams are a production compatibility concern: author common material definitions, palette, physical detail scale, orientation, production lighting and compatible boundary patterns. Seamless flat textures remain useful, especially for large flat regions. A world-space texture offset during bench production is a candidate only if actual seam evidence warrants it, not runtime procedural artwork. Prefer discrete material boundaries (straight engineered transitions, authored irregular natural transitions) rather than complex blending or a combinatorial library of all material pairs. Elevated patches can initially use one material or a small number of explicitly authored material regions.

No dedicated engine-side procedural detailing, relief or complex material renderer is needed. The bench owns the artwork; the game selects existing appearances and can use simple modifiers. Physical changes must continue to agree with selected visual representations.

Vegetation is separate from terrain, not a terrain appearance modifier or baked protrusion. The games share a potential vegetation foundation (distribution, species, density, height, appearance, removal), with different gameplay demands. Farm-Punk needs vegetation growth, condition and agriculture; Zombie survival can use ground textures alone where grass has no gameplay significance, and independent vegetation for meaningful concealment, movement and noise. A grassland texture describes ground appearance, not simulated tall grass. Concealment is independent gameplay/simulation state, not inferred from rendered pixels; density, height or posture can inform game-specific mechanics if needed, not graded or height-band obstruction maps. The [scene research](physical-scene-instances-2026-12-19.md) settles binary X/Z movement and vision masks, with explicit connectivity where needed between physical ground surfaces/levels.

Candidate representations are spatial vegetation fields for dense grass/weeds and individual physical/simulation instances for plants with meaningful identity, such as trees and crops. No entity per blade of grass is implied. Representation, growth, interaction and rendering are subsequent vegetation research, not finalized terrain contracts.

## Depth and sprite composition

Terrain participates in the same registered sprite color/depth pipeline as independent scene objects. Local depth plus the correct world placement/depth conversion, common projection/pixel density, origin registration and coverage are ordinary cross-asset compatibility concerns. In direct overhead projection, elevation principally affects depth, support and gameplay; in oblique projection, it also changes projected placement, visible surfaces and world occlusion. Do not assume planar sprite rotation represents yaw for oblique views.

Depth resolves ordinary occlusion; it does not repair incompatible physical boundaries, duplicated internal faces or baked lighting seams. Prefer production-time treatment of visible external surfaces and seam compatibility, with explicit cliff faces for abrupt changes. Producing adjacent patches together is an optional candidate when independent sprites cannot achieve convincing continuity; no mandatory combined bake or special renderer. Exact handling of internal shared faces, equal-depth ownership, sampling and coverage requires representative evidence.

## Remaining research and limits

- Verify representative productions (flat surfaces, slope, cliff, mixed sizes and a material transition) in both relevant projection profiles; inspect boundary agreement, depth overlap with independently placed objects/characters, texture continuity and authoring effort. No result or validation gate is asserted.
- Determine bench production/export support and concrete compatibility contracts, patch resolution and authoring/selection algorithms. No universal terrain solver or mandatory production expansion is selected.
- Water remains a separate candidate surface/region; depth can derive from resolved ground elevation. No fluid simulation requirement. Exact tunnels/basements, solid-ground and exclusion policy, and lowered-ground model-covered passages are still open.
- Runtime terrain modification is not an initial requirement. If gameplay later requires it, investigate compatible patch replacement and physical/state/persistence consequences; no general terrain deformation system. Material and vegetation state changes need not change elevation.
- Choose specialized storage, chunking, spatial queries, traversal, support and persistence according to workloads. Terrain storage, render groups, simulation regions and patch sizes need not align.

Last assessed: 2026-12-20. Revalidate upon concrete terrain/asset export, projection/depth, material, spatial/placement or world-authoring decisions and representative production evidence. Authority impact: research only; existing runtime/terrain specs, active milestones and renderer choice unchanged.
