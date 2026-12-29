# Model integration

Geography reads published schema 3 packages: bounds, regions (support faces and attachment frames) and
ground maps. It states no physical fact of its own. A package's local +X is east and +Z south; production
profile `hv05` (22√2 px/m, elevation asin(7/11), azimuth 315, depth -16..16), one neutral orientation.
Turned modules are separate packages.

Requests for new or changed assets go to the producer as a separate delivery. Never edit producer output or
source from here.

## Deficiency classes

| Class | Found in M063 |
|---|---|
| Reference | 10 m elevation cells and no vertical datum; road centre lines carry no width. |
| Composition | Square material patches and lots overlapping a wall in first drafts; corrected here. |
| Asset | No water surface or shore edge; cliff faces only south (and one west module), so escarpments are straight and east to west. |
| Tooling | No diagonal transition tiles, so the coast adjusts its lattice; no terrain height at runtime. |

## Refinement handoff: coastal water

- **Purpose:** show the sea beside the basalt shore and mark where walking ends.
- **Dimensions:** flat surface modules 2 x 2 m (and optionally 4 x 4 m), top at y 0; shore edges covering
  the straight, corner and inner cases of `ground_basalt`, in four turns.
- **Interfaces:** edges meet `ground_basalt_a`-`d` on the 0.5 m lattice without gaps or overlap; phase
  windows as the ground families.
- **Environment:** daylight under the existing world lighting; shallow rocky coast.
- **Production contract:** `hv05`, schema 3, color and depth, one view; a `solid` ground map is not required
  for water, which carries no vision or movement geometry. Animation is not requested.
- **Representative use:** `examples/coast.ts`, region `sea` (its unmet preference "the sea has a water
  surface" is the acceptance signal).

The model author owns decomposition. On delivery: adopt the revisions, place the modules in region `sea`,
export and verify. Materialized declarations elsewhere are unaffected.
