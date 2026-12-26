# World, Map, Terrain, and Procedural Authoring — Conversation-Led Reconstruction

## Status

Historical authoring context with the spatial/terrain direction updated by [metric scene and authored terrain patches](metric-scene-and-terrain-2026-12-19.md) (2026-12-20). Non-authoritative. The new note supersedes the earlier sprite/tile-first terrain assumption and the proposed roadmap dependency on M049; semantic authoring, deterministic generation and structural inspection principles below remain relevant.

## Question

How should world/map/terrain authoring support both agentic development and the settlement game, and which early ideas remain useful?

## Original authoring problem

Traditional map editors assume a human visually paints a world.

That is a poor primary interface for an agent.

The desired direction was instead:

```text
structured world specification
+ deterministic authoring operations
+ semantic metadata
+ machine-readable inspection
+ optional visual preview
```

The agent should be able to construct and validate a playable map without relying primarily on pixel-coordinate GUI automation.

## Semantic map authoring

Early candidate operations included concepts such as:

- create map from mask/data;
- paint semantic regions;
- place markers;
- define walkability/collision;
- define terrain rules;
- define spawn/interaction locations;
- preview;
- path-check;
- validate.

The exact command names are historical examples, not current API commitments.

The durable principle is that map authoring should expose meaningful semantic operations.

## Visual appearance versus semantic meaning

A recurring discussion concerned the difference between:

```text
this tile is walkable
```

and:

```text
this visual depicts grass with flowers / a butterfly / dirt edge / water detail
```

The first is gameplay semantics.

The second is visual/semantic content description.

These should not be conflated.

Map/world planning should preserve explicit layers such as:

- gameplay terrain semantics;
- navigation/collision/access;
- region/biome/environment identity;
- presentation/material/tileset selection;
- decorative visual semantics;
- authored markers/points of interest;
- procedural-generation provenance.

## Agent-generated semantic metadata

An important early insight was that the AI agent itself may be the strongest practical semantic tagger available for raw 2D assets.

For raw tiles/images, the likely workflow is:

```text
raw source
→ machine/agent observation
→ proposed semantic tags/regions/roles
→ validation
→ human review where ambiguity matters
→ reusable semantic metadata
```

This avoids requiring a human to manually annotate every visual detail.

The current asset pipeline later made candidate identity/provenance much stricter; future map/tileset authoring should build on that rather than invent a separate informal tagging model.

## Structured data over hidden editor state

Map source-of-truth should remain:

- schema validated;
- diffable;
- stable-ID based;
- inspectable;
- deterministic;
- reproducible;
- independent of editor-specific binary state.

Visual editors/previews may exist, but they should operate on semantic project authority.

## Procedural generation

Procedural world generation was repeatedly identified as a strong post-product-shell direction, but not yet made authoritative.

The likely agentic value is high because generated worlds can be:

- reproduced from seed;
- validated structurally;
- regenerated cheaply;
- tested over many seeds;
- described semantically;
- inspected without manual authoring.

Future planning should resolve:

- authored versus generated versus hybrid worlds;
- deterministic seed/fingerprint semantics;
- region topology;
- biome/terrain constraints;
- resource placement;
- infrastructure suitability;
- traversal/connectivity guarantees;
- spawn/settlement suitability;
- validation over many seeds;
- save compatibility when generation rules change.

## Headless world inspection

A world-generation system is not agent-friendly if correctness can only be judged from screenshots.

Useful structural evidence should include:

- map/region dimensions;
- terrain/biome distribution;
- connectivity graph;
- inaccessible areas;
- resource counts/distribution;
- spawn/settlement viability;
- path distances;
- region adjacency/portals;
- water/food/infrastructure opportunities;
- authored/procedural provenance;
- deterministic world fingerprint.

Visual captures remain useful for aesthetic review, not semantic proof.

## Camera and scale

Earlier roadmap discussions grouped camera/world presentation with terrain/map work.

Future planning should keep these concerns distinct:

- world semantic coordinates;
- region topology;
- detailed grid/world coordinates;
- camera/view transform;
- UI/tool coordinates;
- screen coordinates.

Camera behavior should not become world authority.

This follows the same separation already used by input/rendering and workbench tooling.

## Terrain transitions and readability

The paused roadmap included terrain transitions and map-presentation overhaul.

The product need is not merely prettier tiles.

The world should make operationally important differences legible:

- traversable versus blocked;
- resource-rich versus depleted;
- farmland/buildable areas;
- infrastructure zones;
- region boundaries;
- environmental constraints;
- designation overlays.

Aesthetic terrain blending should remain downstream of semantic terrain truth.

## Relationship to assets

World/map authoring should consume approved presentation content through the canonical asset pipeline where applicable.

Do not let map files bind arbitrarily to raw asset-home paths or workbench-session state.

M049 was previously considered a technical predecessor for audiovisual map integration. Reassess it under the new asset bench integration direction; it is not an approved prerequisite. Terrain uses general metric elevation with constrained/derived bench-produced terrain patches and ordinary flat material regions. Geographic heightfield constraints may drive selection during authoring, but resolved patch surfaces define physical ground. Use shared sprite composition rather than a dedicated geometry renderer. Vegetation is a separate simulation concern, not baked terrain relief; use discrete material boundaries rather than a combinatorial autotile system.

## Likely future planning split

When resumed, this direction may be healthier as several coherent capabilities rather than one giant feature:

```text
semantic world/map model
→ deterministic/procedural generation
→ structural inspection/validation
→ player-facing map presentation
→ asset-backed terrain/biome presentation
```

The exact milestone decomposition remains open.

## Superseded or narrowed ideas

Treat as historical examples rather than commitments:

- exact early CLI names;
- YAML-heavy authoring examples;
- editor-like tile painting as the default agent workflow;
- assuming map semantics can be inferred permanently from filenames;
- treating screenshots as sufficient map validation.

## Related current authority

- runtime spatial/grid contracts;
- region/fidelity contracts;
- render projection;
- asset candidate/promotion authority;
- product shell/camera/input authority;
- `docs/research/feature-roadmap-reconstruction.md`

## Freshness

Reconstructed through 2026-12-10; forward terrain direction reconciled 2026-12-20.

Revalidate before planning the next terrain/world-generation feature milestone.
