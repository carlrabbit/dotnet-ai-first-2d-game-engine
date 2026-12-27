# Milestone — Geography Bench

**ID:** M063
**State:** draft
**Type:** feature

Placeholder only; no implementation authorization. AI-first textual DSL and iterative authoring primitives materialize resolved model placements and planar semantic regions. Consume the shared [M062 exchange contract](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/planning/m062-terrain-runtime-consumption/docs/greenfield/terrain-content.md). M062 owns runtime consumer; M063 owns authoring and export conformance. Reconcile contract changes with M062; no runtime heightfield. Full bench planning remains separate.

## Owner-approved scope — 2026-12-27

Develop the Geography Bench inside the engine repository, using TypeScript/Bun and a typed textual DSL with inspectable declarations, discoverable primitives, ordinary programmatic composition, and editable regional materialization. No separate bench repository, custom parser, persistent server or mandatory GUI. Keep source geography and algorithms outside runtime.

Lānaʻi is the first persistent reference atlas, shared by runnable bench examples and independent Zombie Survival and Farm-Punk geographic starting points. Prioritize contextual knowledge (settlements, economy, historical land use, infrastructure, geographic features, soils, agriculture, water, vegetation and climate) over survey precision. Approximate 4K elevation is a reasonable starting scale, not a mandatory resolution. Preserve provenance, dates, source CRS/datum, uncertainty, licensing and acquisition instructions; distinguish real observations, historical facts and fictional interpretations. Keep reference atlas independent of game edits; no silent propagation into materialized content. Generic primitives must not assume Lānaʻi, but no second island or universal importer is required.

Provide independently resolved geographic layers, named regions, selections, transformations, constraints, composition and inspection. Textual source references binary raster data where appropriate; support regional refinement without mandatory fine-resolution island-wide storage. Exact storage and library choices remain technical planning decisions. Geographic intent is not runtime elevation authority. Produce intermediate reproducible human-readable thematic maps and overlays (legends, scale, labels, extent, orientation), including reference, game-design and resolved composition/semantic views, before expensive sprite production. Native captures complement maps after production.

Use small planner–implementer authoring examples to establish operative best practices, following the sprite bench modeling/review guidance. Discover existing models and inspect actual interfaces before requesting new ones. Geography briefs describe required landscape capabilities; model authors own reusable physical design. Demonstrate genuine initial model production, composition, meaningful model refinement and targeted reproduction; validate affected placements/interfaces and preserve explicitly materialized regions. Distinguish geography, model, production and tooling deficiencies. Candidate examples: coastal transition, rocky hillside, settlement preparation with navigation contexts/connections. Exact sizes and model families are not prescribed. Provide concise authoring, API/discovery, model integration and review guidance and reusable task prompts grounded in runnable examples, without duplicating the general project guide.

Export exchange v2, including explicit planar materials, restrictions, contexts, connections and positive navigation domains; no inferred walkability, runtime heightfield or exported navigation mesh. Validate actual produced output using M062/M064 consumers and existing sprite producer pin. No full island production or complete game-world design required. Deliver independent editable game starting points, not two completed worlds.

## Planning investigation backlog (not execution authorization)

1. Verify authoritative Lānaʻi source datasets, coverage, formats, dates, licensing and reproducible acquisition. Prefer official county community plan and statewide GIS, supplemented by authoritative demographic/economic sources. Select a modest elevation raster; do not require LiDAR.
2. Select coordinate normalization, raster/vector storage, geometry and map rendering libraries; establish concrete DSL/introspection and materialization contracts with examples.
3. Inspect pinned sprite bench catalog, production and inspection APIs; identify actual model gaps and define small briefs and refinement evidence.
4. Reconcile M062/M064 operative consumer source and validation, including polygon and rectangle lowering semantics, asset paths, profiles and failure behavior.
5. Establish repository layout, guide-aligned milestone obligations, representative workloads, durable tests, review artifacts and explicit exclusions; perform planner critical review before readiness.

## P01 — Reference atlas acquisition investigation (planner-delegated)

This is bounded planning research, not authorization to implement the Geography Bench. Planner selects sources and reviews compact evidence; implementer performs actual acquisition, extraction, normalization and analysis locally. Temporary GIS/Python tooling is allowed and does not establish permanent dependencies.

Source shortlist:
- County community plan and amendments: https://www.mauicounty.gov/1685/Lanai-Community-Plan-Update — settlements, infrastructure, history, land use, development and economic context.
- State GIS catalog: https://planning.hawaii.gov/Gis/Download-Gis-Data-Expanded/ and https://geoportal.hawaii.gov/ — coastline, elevation, Maui roads, vegetation/land cover, water/watersheds, rainfall/climate, infrastructure and named features. Prefer modest numeric DEM, not LiDAR or color-only hillshade as numeric elevation. Contours: https://geodata.hawaii.gov/arcgis/rest/services/Elevation/MapServer/4.
- NRCS soil polygons: https://geodata.hawaii.gov/arcgis/rest/services/Terrestrial/MapServer/42 — retain map-unit keys and relevant descriptive attributes; obtain associated soil interpretations where available, do not infer suitability from names alone.
- Historical ALUM 1978–1980: https://geoportal.hawaii.gov/datasets/HiStateGIS%3A%3Aagricultural-land-use-maps-alum/about; 2020 agricultural baseline via state catalog; metadata https://files.hawaii.gov/dbedt/op/gis/data/aglanduse_2020.pdf. Use corrected editions; metadata documents prior offsets and WGS84 versus NAD83/UTM distribution differences.
- Economic/demographic context: https://www.medb.org/maui-sectors/lanai/ and its underlying Census/DBEDT sources. Preserve observation dates, uncertainty and small-population suppression; distinguish planning proposals from observed infrastructure.

Acquire only relevant island subsets where possible; use paginated spatial service queries or island-specific downloads. Verify coverage, CRS, units, vertical datum where relevant, licensing and redistribution per source; record exact URLs, edition/retrieval dates, checksums, extraction/conversion steps, data sizes and missing information. Do not silently substitute imagery for numeric elevation, or fill unknown categories with guesses. Keep original facts distinct from game interpretations. Record local metric frame and inspect overlays for alignment. Report source conflicts rather than silently correcting them.

Deliver two tiers: (1) durable atlas data/provenance and reproducible acquisition scripts, with large raw/intermediate files excluded from Git and a documented local acquisition location; commit compact reusable source artifacts only when redistribution permits; (2) planner-facing compact evidence in the M063 planning branch: source inventory, regional descriptions, economy/infrastructure relationships, coverage/quality/size report, and legible thematic maps for topography/named features, settlement/roads/infrastructure, soils/agriculture (historical and newer), vegetation/climate/water, and a combined regional overview. Include legends, scale, north, dates and unknown coverage. Target 1600–2400 px overview maps and a review collection under 25 MB where practical; not hard gates. No bulk dataset upload required for planner review. Include candidate small landscape locations and model requirements inferred from evidence, not completed game designs.

Report actual tools/commands, failures, acquisition limitations, retained artifact locations, and recommendations for permanent raster/vector storage and map primitives based on observed data. No production model creation, permanent bench framework, runtime changes or full island composition in P01. Planner reviews findings before selecting technical architecture. This investigation may be delegated independently while M063 remains draft; no milestone implementation authorization.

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

