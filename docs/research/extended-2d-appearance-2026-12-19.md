# Extended 2D rendering and appearance composition — 2026-12-19

## Status and source

Owner-agreed planning direction for Zombie survival and Farm-Punk, following [asset bench integration](asset-bench-integration-2026-12-19.md) and [metric scene and voxel terrain](metric-scene-and-terrain-2026-12-19.md). Source: the owner's Game Simulation discussion of sprite composition, effects, variants, procedural detailing, the rendering boundary, and final simplification on 2026-12-19. Reviewed against PR #29 at `44ac2c8c803e7fba80374a379d856678ae90c335`. This records decisions for future planning, not an operative runtime contract or implementation milestone. No new rendering experiments or bench capability checks.

## Extended 2D, not a 3D engine

The owner explicitly chose extended 2D; a 3D version would be a different project. Rich metric physical models are authoring inputs and a source of simulation metadata, not a reason to introduce runtime model rasterization. The simulation may remain spatially three-dimensional (physical elevation, occupancy, support and placement) while presentation remains sprite-oriented.

- Game-controlled, bench-executed offline production owns geometry, perspective-specific appearance, rigging/IK, and sampled motion. Runtime consumes produced sprites, registration, depth and appropriate metadata, not the voxel authoring stack.
- General depth-aware sprite composition and conventional 2D lighting are within scope. Depth solves visibility; it does not imply reconstruction of physical pixel positions for lighting. Do not design around normal channels, surface correspondence channels, PBR, deferred 3D lighting or general native mesh/skeletal rendering. Reconsider individual techniques only through an explicit game-driven decision.
- Terrain follow-up (2026-12-20): the former heightfield-only rendering direction is superseded by general elevation resolved through authored terrain patches and flat material regions. Use the same registered sprite/depth composition as other model instances; shared material conventions and discrete boundaries, independent vegetation and production-side seam handling. See [metric scene and authored terrain patches](metric-scene-and-terrain-2026-12-19.md). No dedicated runtime geometry renderer is required.

**Rotation follow-up:** Free horizontal rotation is required for the overhead Zombie survival game. In direct overhead projection, rotate registered sprite data coherently about its pivot; verify sampling, depth and lighting compatibility. For oblique projections, select appropriate produced directions rather than assuming planar sprite rotation represents yaw. General pitch/roll and arbitrary physical tipping cascades are not initial use cases. See [physical scene instances and extended-2D interactions](physical-scene-instances-2026-12-19.md).

**Equipment clarification, 2026-12-20:** Worn items are primarily composed sprites driven by persistent equipment state and compatible authored character motion, not independent spatial instances with physical transforms/collision. Held items and articulated parts likewise may be visual components; independent positioning/identity is justified only by gameplay. See [physical scene instances](physical-scene-instances-2026-12-19.md). Renderer registration/anchors are not a general-purpose scene graph.

## Four shared appearance capabilities

| Capability | Purpose |
|---|---|
| Sprite composition | Combine registered sprite components with depth/visibility handling; ordinary layers, independently produced overlays, clothing, equipment, articulated parts and assemblies use the same underlying primitives. |
| Variant selection | Choose compatible authored representations based on parameters, deterministic variation and simulation state. |
| Visual modifiers | Lightweight 2D operations such as masked recoloring, opacity and visibility masks, preserving authored appearance. |
| Dynamic effects | Runtime temporal/spatial behavior of authored effect images and animation sequences, particle emission/movement/lifetime, and 2D lighting. |

These are general rendering capabilities for characters, animals/plants, items, buildings, machinery and terrain rather than separate renderer subsystems for each domain. They do not determine the domain's gameplay state.

A sprite is a produced visual representation; a variant is an alternative compatible representation; a composition combines representations. An overlay is simply another sprite component in a composition, not a separate architectural abstraction. A dirty shirt may be produced as a whole replacement sprite or as a compatible dirt component; decide the production granularity from visual quality, reuse, compatibility and memory requirements. Nested composition and whether composed assets have the same renderer interface as single sprites remain open.

## Procedural selection, not runtime procedural artwork

The owner questioned the value of copying bench procedural detailing. Even dirt requires the appropriate physical surfaces and the current game's perspective, and should remain coherent across direction/animation changes. Generating convincing cracks, stains, torn fabric and other condition artwork from flat sprite pixels would reproduce authoring capabilities using less information.

**Agreed:** no dedicated procedural detailing/artwork-generation subsystem in the engine. Keep procedural appearance authoring in the bench; use engine-side selection, composition and simple visual modifiers to express state and variation. No wholesale port of bench geometry, scattering or surface-detail algorithms. Seeded selection and weighted distribution of authored alternatives are useful independently of artwork generation.

| Example | Production responsibility | Runtime responsibility |
|---|---|---|
| Clothing and equipment | Compatible body/garment/tool sprites and sampled motion; perspective-correct dirt, wear or torn variants/layers | Select outfit, condition, frame/direction, compose and optionally recolor via masks |
| Cupboard | Configurable physical model, articulated door motion, damaged/dirty/paintable appearances | Choose appearance from state, play motion, compose pieces |
| Terrain | Produce configured patches, flat surface textures and useful variants | Select/compose resolved patch sprites and flat regions, change allowed material/condition as gameplay requires |
| Fire, smoke, dust | Author effect sprites and/or animation sequences | Emit and move particles, vary lifetime, opacity, placement, and conventional 2D light as appropriate |

A crack image does not change physical occupancy; damage that produces a real opening needs appropriate simulation geometry/state and a corresponding produced representation. Game logic determines when state changes; rendering resolves the visible result. Stable seeds/traits may avoid storing generated appearance textures per individual. Horde crowd shader/aggregation research remains valid as a 2D representation and distribution problem, not a requirement to generate new physical surface artwork.

The restriction is on runtime artwork generation, not procedural world authoring, terrain height/material assignment, distribution of authored objects/vegetation or particle behavior. Those remain valid game-side capabilities. The bench owns artwork; the game chooses what, where and when to display.

**Animation follow-up, 2026-12-20:** See [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md): compatible body/clothing components share a motion timeline. Independent interaction participants use concurrent playback by default and optional explicitly compatible authored synchronization, led by motion rather than object categories. No runtime pose generation or exact physical contact requirement.

## Remaining research

- Registration and depth encoding/comparison across parts and independent world instances; equal-depth precedence, visibility/coverage (including underlying body under clothing), compatibility and synchronized direction/frame playback.
- Asset production and variant/part compatibility contracts, mask/recolor support and actual bench output capabilities; no claim that additional channels or particular variants already exist.
- Composition representation, atlas/storage costs, cache vs per-frame assembly, batching, dense horde and settlement workloads; evaluate with representative productions.
- Dynamic effects definitions, conventional 2D light and shadow techniques, transparency/depth and visual quality; no algorithm or renderer selected.
- Separate game-side mappings from persistent condition, equipment, growth/aging and gameplay state to authored appearances. Scene management, vegetation and game mechanic details remain their own discussions.

Last assessed: 2026-12-20 (animation direction follow-up). Revalidate when actual production contracts, camera/projection, rendering technology or game-derived visual requirements change, or representative integration evidence becomes available. Authority impact: research only; no existing implementation contracts or milestones changed.
