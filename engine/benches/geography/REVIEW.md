# Reviewing a scene

Evidence lives in `<games>/Review/GeographyBench/M063/<scene>`: maps, `verify.json`, native captures and
registration reports for Direct3D 12 and Vulkan. `catalog.json`, `atlas-restore.json`,
`characterization.json` and `recomposition/` sit beside the scene folders. Nothing there is in Git.

Read in order:

1. `reference.png`: the facts and interpretations listed below the map.
2. `intent.png`: regions and each constraint, met or not.
3. `composition.png`, `semantic.png`, `physical-*.png`: what was placed, what is walkable and what is solid.
4. `verify.json`: every route and sight expectation as the engine answered it. A rendered picture is not
   evidence of physical validity.
5. `native-*/frame_0000.png`: how it looks. No human review is required by the milestone.

Compare a new export's `provenance.json` digest and inputs with the published one before replacing it.
