# Milestone — Geography Bench

**ID:** M063
**State:** draft
**Type:** feature

Placeholder only; no implementation authorization. AI-first textual DSL and iterative authoring primitives materialize resolved model placements and planar semantic regions. Consume the shared [M062 exchange contract](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/planning/m062-terrain-runtime-consumption/docs/greenfield/terrain-content.md). M062 owns runtime consumer; M063 owns authoring and export conformance. Reconcile contract changes with M062; no runtime heightfield. Full bench planning remains separate.

## Exchange contract snapshot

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

Consumer implementation and planner corrections accepted in PR #41. Runtime behavior and measured limits are documented in the linked operative contract; exchange v1 unchanged. Reconcile against integration branch after M062 merge.

## M064 exchange reconciliation — 2026-12-27

The following v2 extension supersedes v1 export version in the snapshot above; all other fields and semantics remain. M064 owns consumer, M063 owns authoring/export. Shared planning authority: https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/planning/m064-navigation-and-movement/docs/greenfield/navigation-planning.md

Keep all v1 fields and meanings. Version 2 adds required navigationDomains array. Each entry is {id, context, polygons:[{outer:[{x,z},...], holes:[[ {x,z},...],...]}]}. IDs unique within manifest; context references existing context; coordinates signed Int32 cm. Each ring implicitly closes, has >=3 distinct vertices, nonzero area, no repeated closing point, zero-length edge or self-intersection. Accept either winding and normalize. Holes strictly inside shell, disjoint and non-touching; separate polygons of one domain may touch or overlap and are unioned, point contact never creates traversable portal. Empty domains array permitted; each declared domain has nonempty polygons. Different domains may overlap. No inferred walkability from materials or placements. Domain id is game-selected, not an actor class; one domain belongs to one context, a traversal profile selects domains per context. Existing restrictions apply within their context; game-specific domain geometry can express different positive extents but restrictions remain universal within that context. If a drone must ignore ground restrictions it uses a distinct context. Connections remain v1 facts; profile policy selects permitted connections and endpoint domains. No mesh, clearance, cost or runtime actor state exported. M064 consumer accepts v1 for existing rendering/semantic use but v1 supplies no positive domains and navigation cannot infer any; v2 malformed geometry fails atomically. M063 exports v2. No bench prerequisite for M064; hand-authored resolved fixtures.

