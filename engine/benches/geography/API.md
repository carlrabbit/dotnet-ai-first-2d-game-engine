# API summary

| Module | Main members |
|---|---|
| `frame.ts` | `toAtlas`, `toSite`, `toEngine`, `fromEngine`, `fromProjected`, `centimetres` |
| `geometry.ts` | `Shape` (`rect`, `circle`, `polygon`, `corridor`, `union`, `difference`, `intersection`, `buffer`), `quantize` |
| `grid.ts` | `Grid` (`fill`, `replace`, `assign`, `flatten`, `grade`, `smooth`, `select`, `measure`, `aspect`) |
| `atlas.ts` | `verifyRestore`, `Atlas.open`, `loadElevation`, `elevation`, `features`, `featureAt` |
| `catalog.ts` | `hv05`, `openCatalog`, `readPackage`, `verifyReceipt`, `profileProblems`, `groundMask`, `StaleRevision` |
| `place.ts` | `regionAt`, `align`, `meets`, `footprint`, `overlaps`, `supportedBy`, `distribute`, `transitionOf` |
| `scene.ts` | `Composer`, `Scene`, `unsatisfied`, `digestOf` |
| `materialize.ts` | `materialize`, `edited`, `recompose` |
| `lower.ts` | `lower`: polygons to centimetre rectangles by cell centre; reports area difference; conflicts throw |
| `export.ts` | `manifestOf`, `checksOf`, `exportScene` (recovers, stages beside the target, verifies, then replaces), `recoverExport`, `isCompleteExport` |
| `maps.ts` | `mapsOf`: reference, intent, composition, semantic and per role physical maps, north up |

Geometry is never repaired silently: invalid topology, a part lost to quantization and touching rings are
errors. Catalog and export paths are confined to their roots.

`footprint` and `overlaps` are conservative tests of evaluated bounds, not exact outlines. `supportedBy`
tests the evaluated polygon of a horizontal support face on an unrotated placement and refuses other support
geometry. `recoverExport` repairs an interrupted replacement, which is two renames and not atomic.
