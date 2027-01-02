# Resolved terrain content — exchange v1

Binding M062/M063 planning contract; implementation delivered by respective milestones. Geography is planar X/Z; model Y is placement only. Authoring DSL, geographic elevation, composition algorithms and source maps remain outside runtime.

A UTF-8 JSON manifest rooted at its containing directory has schemaVersion: 1 and required arrays definitions, placements, contexts, materials, restrictions, connections. IDs are nonempty case-sensitive strings, unique within their respective identity domain. All coordinates are signed integer centimetres (Int32); yaw finite degrees in [0,360). X/Z horizontal, Y up. Example (package directories illustrative):
```json
{
 "schemaVersion":1,
 "definitions":[{"id":"grass","packages":{"top":"assets/grass_top","iso":"assets/grass_iso"}}],
 "placements":[{"id":"p1","definition":"grass","x":0,"y":0,"z":0,"yaw":0}],
 "contexts":["ground","upper"],
 "materials":[{"context":"ground","material":"grass","minX":0,"minZ":0,"maxX":100,"maxZ":100}],
 "restrictions":[{"context":"ground","minX":100,"minZ":0,"maxX":200,"maxZ":100}],
 "connections":[{"id":"stairs","from":{"context":"ground","x":100,"z":150,"y":0},"to":{"context":"upper","x":200,"z":150,"y":100},"bidirectional":true}]
}
```
Definitions reference existing producer package directories relative to manifest root, no rooted or escaping paths. Profiles top (90 degrees) and iso (35 degrees) are required for milestone fixtures; runtime loads requested profile only, validates its actual package and camera compatibility. Definitions shared, placements static visual instances; no implied physical body or obstruction. Independent mutable bodies remain M059 authority. Packages use existing producer pin and registered origin/depth conventions. No runtime source geometry or height lookup.

Regions are half-open rectangles with min < max on each axis. Multiple rectangles compose a region. Restrictions union within context; different material IDs may not overlap with positive area within same context; same-material overlap allowed. Missing material returns absent, missing restriction false, neither implies traversal permission. Contexts are explicit, may overlap spatially; ground is required. Connections preserve direction, endpoints and model placement Y for optional presentation; no automatic pathfinding or implied terrain elevation. No endpoint walkability inference. Material identifiers are opaque game-authored IDs. Reject unknown references, duplicates, malformed required fields, invalid numeric values, unsupported schema, invalid extents and unsafe paths before publishing any scene. Empty arrays allowed except contexts. Runtime may compact IDs and build derived indexes. No runtime dependency on bench or TypeScript. No public compatibility promise; coordinate changes between milestones through planner. M062 owns consumer and fixture validation, M063 owns authoring and export conformance; M063 need not exist to execute M062.

Version 2 adds positive navigation domains and nothing else; see [navigation](navigation.md#exchange-version-2). The runtime accepts 1 to 3, and version 1 supplies no domain.

## Exchange version 3

Version 2 plus two required arrays, either of which may be empty. Everything else keeps its meaning, and versions 1 and 2 load as before with no physical content.

```json
{
 "physicalDefinitions":[{"id":"cliff-face","package":"assets/cliff-survey","timeIndex":0,"orientationIndex":0,"bakedYaw":0,
   "roles":{"vision":{"map":"ground","minY":0,"maxY":3},"movement":null}}],
 "physicalPlacements":[{"id":"cliff-001","definition":"cliff-face","x":1200,"y":0,"z":800,"yaw":90}]
}
```

IDs are unique within each array; placements refer only to physical definitions and need no visual placement. Package paths are confined like visual ones. Indices are nonnegative, `bakedYaw` in [0, 360) and equal to the sample's rotation. A null role is explicitly empty; otherwise it names a produced map and a local interval in metres with `minY < maxY`. Several contributions are several placements.

`TerrainContent.Load` checks these declarations only and opens no package. `TerrainPhysicalLoader.Load` resolves and validates them, all or nothing; see [knowledge and perception](knowledge-perception.md#static-physical-content). A host that only renders does not call it, so a rendered scene is not evidence that its physical content is valid.

## Runtime consumption (M062)

Implemented by [M062](../milestones/MILESTONE-062-terrain-runtime-consumption.md). The exchange format above is unchanged; this section states what the runtime does with it.

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Simulation/Terrain` | `TerrainContent`: headless, immutable ingestion and planar semantic queries. |
| `src/Engine.Multimedia/Rendering/StaticSpriteField.cs` | Generic view-indexed static sprites; no terrain-specific renderer path. |
| `src/Engine.Viewer/TerrainScene.cs`, `TerrainDemo.cs` | Host: profile loading and camera checks; the scripted walker as an ordinary physical body. |
| `tests/fixtures/terrain`, `tests/fixtures/production/terrain.ts` | Produced packages at the pinned producer, hand-authored `scene.json`, provenance. |

Run from `engine/` in PowerShell 7.

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet test --project tests/Engine.Viewer.Tests/Engine.Viewer.Tests.csproj -c Release
dotnet run -c Release --project src/Engine.Viewer -- capture --scene terrain-overhead --out ../artifacts/greenfield/m062/capture/overhead --frames 11
dotnet run -c Release --project src/Engine.Viewer -- capture --scene terrain-oblique --out ../artifacts/greenfield/m062/capture/oblique --frames 11
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- terrain --out ../artifacts/greenfield/m062/terrain-measurement.json
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- --filter '*TerrainBenchmarks*' --job short --artifacts ../artifacts/greenfield/m062/benchmarkdotnet
tests/fixtures/production/regenerate-terrain.ps1
```

### Loading and semantics

- `TerrainContent.Load(manifestPath)` returns the whole content or throws `terrain.invalid`. It checks every declared package path for confinement, in every profile, without opening packages.
- `TerrainScene.Load(manifestPath, profile)` then loads the requested profile of **every** definition, used or not, one copy per directory. Elevation and pixel scale are read from the packages and must agree (M063). `top` and `iso` additionally require 90 and 35 degrees and default to azimuth 0; any other profile name (such as `hv05`) takes its camera from the packages, with the azimuth of the first package's first produced direction, which every package of an oblique view must have. Content without definitions states no view: `top` and `iso` then use 40 pixels per unit, other profiles need an explicit view (`scene.view.required`). A failure yields no scene. Package and compatibility failures keep their `asset.*` and `scene.*` codes.
- Readings of the contract that an exporter should match: the required `ground` is a context of that name; every property shown in the example is required, including `bidirectional`; unknown properties are ignored; a repeated JSON property is refused; package paths use forward slashes without `.` or `..` segments.
- `TerrainContent.ManifestSha256` is the hash of the manifest file. A [save](persistence.md) does not require it: a save made on changed, extended or reordered terrain loads when the contexts and connections it uses still exist. A game that needs exactly the same content declares it with `SaveDeclaration.Map`. The tile packages are for drawing and are not part of the hash.
- `TryGetMaterial` and `IsRestricted` take a context id and a point in centimetres. Each context has its own bounding-box trees, so identical X/Z in two contexts never mix. A `TerrainContextId` belongs to the content instance that issued it: any other content, including a second load of the same manifest, refuses it with `terrain.invalid`. Keep context names, not ids, across loads. Warmed queries allocate nothing.
- Placements are content, not entities. There is no terrain body, height, slope, support, path or walkability.

### Authoring and export conformance (M063)

[Geography Bench](../../engine/benches/geography/GEOGRAPHY.md) authors exchange version 3 content and its package closure. `Engine.Viewer verify --manifest FILE --checks FILE` loads such a manifest with the terrain, scene and physical loaders and runs its declared route and segment expectations; `capture --scene manifest` renders it natively.

The Geography Bench consumes already produced packages and their physical metadata, not producer source or execution. Geographic elevation and slope are authoring inputs only; runtime content remains explicit placements, semantic regions, navigation domains and physical contributions. The hv05 landscape profile uses approximately 31.1126983722 px/m, 39.5211963586° elevation and 315° azimuth; it is an adopted asset profile, not a global game camera requirement.

### Selection

`StaticSpriteField` is built once for one azimuth, elevation and pixel scale; target and zoom are free. It indexes the rectangle each sprite can draw on the camera's view plane (produced crop offsets and sizes, scale, yaw), so height and oblique projection are covered without a ground-plane assumption. Each sprite is filed once by rectangle centre; a query reaches out by the largest half extent, then tests each candidate's rectangle.

The index projects in double precision, while `Camera` projects in single precision relative to its target, and the two can differ by many pixels when large oblique components cancel to a small screen position. Each test therefore allows 2 px plus 16 x 2^-24 of the sprite's distance from the target, summed per axis with the absolute basis components, and the same relative amount of the window and sprite extents. Cell traversal uses that bound for the farthest position in the field, the final test the sprite's own. Selection may keep sprites just off screen; it does not drop drawn ones. Near the target the addition is far below a pixel (under 0.1 px at 1 km and 40 px per unit, at zoom one); at 10,000 km it is hundreds of pixels, so more is selected there. Positions are already single precision when they reach the field, so hosts still choose an origin for drawing precision as before. A view covering more cells than are occupied walks all sprites. A frame takes one field, beside any number of ordinary instances; depth normalization then covers only what was submitted.

### Measurements

2026-12-27, Intel Core i7-8650U, UHD Graphics 620, Windows 11 build 26300, .NET 10.0.15, Release, Direct3D 12, 640x480. Shared machine; times are diagnostic. One module per square metre from four definitions (about 90% grass and dirt, 10% rocks and stairs), a material and a restriction rectangle per 10 x 10 m.

| | top 10k | top 100k | iso 10k | iso 100k |
|---|---|---|---|---|
| Local view examined / submitted | 625 / 221 | 625 / 223 | 1123 / 392 | 1123 / 395 |
| Retained content alone | 0.65 MB | 7.2 MB | 0.65 MB | 7.2 MB |
| Retained scene (content, field, decoded packages) | 1.5 MB | 14.9 MB | 2.1 MB | 15.5 MB |
| Allocated by frame capacity warmup, once | 102 KB | 102 KB | 237 KB | 237 KB |
| Atlas textures / instance buffer | 128 KiB / 20 KiB | 128 KiB / 20 KiB | 2 MiB / 40 KiB | 2 MiB / 40 KiB |
| Live GPU objects / draws | 11 / 1 | 11 / 1 | 11 / 1 | 11 / 1 |
| Zoomed out to 0.05, submitted | 10,000 | 77,031 | 10,000 | 100,000 |

Over 1,200 warmed local frames (selection, preparation and submission, panning) the measuring thread allocated 0 B with no collections. The process-wide counter read 0 B in most runs and up to 12 KB in one, from other threads. BenchmarkDotNet selection plus preparation for the iso local view: 106 us and no allocation at both 10k and 100k.

Re-run after the review corrections, on Direct3D 12 and Vulkan: examined and submitted counts unchanged in every column, 0 B on the measuring thread over the warmed frames with no collections, no BenchmarkDotNet allocation (about 110 us). The table's other figures are unchanged within tens of bytes for retention. Manifest load took about 0.06 to 0.09 s at 10k and 0.23 to 0.33 s at 100k.

### Limitations

- Zoomed out, submissions grow with what is visible; there is no level of detail, aggregation or streaming. 100,000 visible sprites are 8 MB of instance data per frame.
- The field is immutable and fixed to its view; changing azimuth builds another.
- Static placements show frame 0; there is no terrain animation.
- Oblique yaw selects the nearest available produced direction (eight in the original fixtures). Interface-critical terrain uses matching produced directions and explicitly authored turned configurations. Eligible static unrotated, unscaled placements on the production lattice use common production-space registration (M063; see [multimedia](multimedia.md)); free placements remain legal and may differ by a pixel at silhouettes.
- A moved ordinary object is submitted as before, through a `SpriteInstance` record that the host creates, which allocates; the zero budget covers static selection, preparation and submission, with ordinary instances the host keeps.
- Symbolic links inside the content directory are not rejected.
- Selection over-includes far from the camera target, by the numerical allowance above.
