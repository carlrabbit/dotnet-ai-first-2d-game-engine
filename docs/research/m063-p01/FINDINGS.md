# M063 P01 — Lānaʻi reference atlas acquisition investigation

Non-authoritative planning research, executed 2026-12-27 for [M063](../../milestones/MILESTONE-063-geography-bench.md) P01. It does not implement the Geography Bench, and M063 stays `draft`.

**Soil correction (2026-12-27):** the remaining soil gap was closed from the official NRCS Box distribution.

**Follow-up (2026-12-27):** the targeted gaps from review of `eefefeb` were worked: the owner-supplied Community Plan, island-wide land cover, soil attributes and the reporting corrections. Sections below include the results. Unaffected acquisition and analysis were not repeated.

## 1. Verdict

Lānaʻi works as a reference atlas. The state GIS alone supplies a numeric 10 m DEM and 41 island vector layers that co-register well, all small enough to hold in memory. It covers terrain, names, roads and facilities, land use, plantation history, climate zones and water.

Status of the three P01 gaps:

1. **County Community Plan: closed.** The owner supplied the complete 2016 plan with its adopting ordinance and map book ([digest](review/data/community_plan.md)). Later amendments are unknown.
2. **Island-wide land cover: closed, with limits.** The Carbon Assessment of Hawaii layers cover the island. They are a compiled and modelled classification with latest edits in 2014, not a current field survey.
3. **NRCS soil names and properties: closed.** All 58 map units now have names, composition and properties from NRCS SSURGO published 2026-10-01 ([unit table](review/data/soil_mapunits.csv)).

## 2. Review artifacts

| Map | Content |
|---|---|
| [01 topography](review/maps/01-topography.png) | DEM, contours, watercourses, GNIS names |
| [02 settlement and infrastructure](review/maps/02-settlement-infrastructure.png) | roads, harbours, airport, facilities, town zoning inset |
| [03 agriculture history](review/maps/03-agriculture-history.png) | pineapple 1937 and 1978–80; 2015/2020 commercial agriculture |
| [04 soils and land rating](review/maps/04-soils-land-rating.png) | NRCS unit symbols, Land Study Bureau rating, ALISH |
| [05 climate and water](review/maps/05-climate-water.png) | moisture zones, rainfall, watercourses, aquifers |
| [06 vegetation and reserves](review/maps/06-vegetation-reserves.png) | upland survey, preserves, wetlands, unknown coverage |
| [07 regional overview](review/maps/07-regional-overview.png) | state districts, plantation footprint, candidate locations |
| [08 candidate locations](review/maps/08-candidate-locations.png) | eight local views |
| [09 land cover](review/maps/09-land-cover.png) | Carbon Assessment general units, island-wide (new) |
| [10 habitat status](review/maps/10-habitat-status.png) | degree of disturbance, island-wide (new) |
| [11 soil surface texture](review/maps/11-soil-surface-texture.png) | top horizon of the largest component (new) |
| [12 soil capability](review/maps/12-soil-capability.png) | NRCS non-irrigated capability class (new) |

Tables: [soil map units](review/data/soil_mapunits.csv), [community plan digest](review/data/community_plan.md), [area summaries](review/data/area_summaries.md), [alignment checks](review/data/alignment.md), [source inventory](review/data/source_inventory.md), [candidate measurements](review/data/candidates.json), [tool output examples](review/data/examples.md), [dependencies and licences](review/data/dependencies.md). Exact URLs, checksums, editions and attributions: [sources.lock.json](sources.lock.json).

## 3. Geography

Land area is 365.4 km², about 27 × 22 km. The highest DEM cell is 1,031 m (Lānaʻihale) and the mean is 316 m. 53% of the island slopes 8° or less; 21% slopes more than 15°. 91% is mapped as lava flows.

Moisture is the strongest island-wide contrast: Arid 45%, Very Dry 31%, Moderately Dry 17%, mesic or wetter 7%. About 86% of the mesic and wetter ground is above 600 m, on the ridge. Only two rainfall isohyets (25″ and 35″) are published for the island; gauges read 13″ at Kaumālapaʻu to 37″ near the ridge, from records that end in different years.

### Land cover

Carbon Assessment general units (map 09): alien dry forest 128 km² (mostly the detailed unit kiawe dry forest and shrubland), alien dry grassland 90 km², alien dry shrub 67 km², native dry shrub 33 km², native wet forest 13 km², developed 14 km², bare 7 km², agriculture 0.5 km². 40.6 km² of the 68.4 km² of 1978–80 pineapple land is now classed dry grassland, 12.0 km² dry shrubland and 6.0 km² dry forest. Habitat status (map 10): native dominated 27 km², native and alien mix 238 km², heavily disturbed 77 km², bare or under 5% vegetation 23 km².

### Soils

Source: NRCS SSURGO, survey area HI970 version 21 (established 2026-09-11, published 2026-10-01), mapped at 1:24,000. All values are modern survey records, not the 1972 publication.

- **Surface texture** (largest component, top horizon; map 11): very or extremely stony 140 km² (38%), silty clay loam 94, silty clay 82, bedrock 26, clay 15, sand or sandy loam 7.
- **Common units:** very stony land, plain and eroded (rVS, rVT2; about 33,000 acres together), rock land, Koele–Badland complex, rock outcrop, then the Molokai, Lahaina, Waihuna and Uwala series on the plateau and basin.
- **Drainage:** 51 of 58 units well drained, 4 excessively, 1 poorly (Olokui, on the wet summit), 2 not recorded.
- **Agriculture** (non-irrigated capability class; map 12): class 3, 72 km²; class 4, 60; class 6, 6; class 7, 191; class 8, 36. No class 1 or 2. 23 units are prime farmland if irrigated; none is prime without it.
- **Building and roads:** the dominant component is rated very limited for local roads in 52 units and somewhat limited in 5. These are screening ratings, not engineering findings.

**Reading the table.** Columns starting `mu_` are NRCS map-unit aggregates (`muaggatt`): drainage and hydrologic group are the dominant condition, slope is the dominant component's, available water storage (cm, to 25 or 150 cm) is a component-weighted average, and bedrock depth (cm) is the shallowest among components of at least 15%. Columns starting `dom_` describe the largest component only; `surf_` is that component's top horizon (representative value). Ratings at the end are also the largest component's. Blank means NRCS records no value, not zero. A recorded bedrock depth exists for 15 units, surface stone cover for 7.

**Ambiguities.**
- In complexes one value can hide the rest. Koele–Badland (KRL, 7–70% slopes) is class 3 although 30% of it is badland.
- NRCS's `muacres` column disagrees with its own polygons for MmA (1,978 against 265 acres), PoB and water. Polygon areas are used.

**Correspondence with the atlas geometry.** 58 of 58 MUKEYs and symbols match. On a 10 m grid 99.48% of 90,311 compared acres carry the same unit in the NRCS polygons and the state layer; 10 acres are in only one of them. The geometry was not replaced.

### Regions

These names are descriptive labels written for this investigation, not administrative areas.

| Region | What the data shows |
|---|---|
| Central plateau and town | Lānaʻi City at about 500 m on gentle ground: a tight street grid with business, public, park, residential and one industrial zone. |
| Pālāwai Basin and Miki | Flat (94% ≤ 3° in the sampled circle), Very Dry, former pineapple, state Agricultural district. The airport lies on its western side. |
| Lānaʻihale ridge | Steep, dissected, Conservation district, the only wet ground, the only field-surveyed native forest and nearly all the native wet forest in the 2014 classification. Reached by the 4WD Munro Trail. |
| Northeast shore and gulches | Arid coast below deep gulches; narrow Rural strip; Keōmuku Highway descends to it, then a 4WD shore track. |
| East shore (Keōmuku–Lōpā) | Arid low shore with fishponds and an Urban-district strip although little is mapped as built. |
| Northwest plateau and Kānepuʻu | Dry, gently sloping, Conservation, TNC dryland preserve fragments, 4WD tracks only. |
| South coast (Mānele–Hulopoʻe) | Resort, small-boat harbour, golf, beach, Manele CDP. |
| Southwest sea cliffs and Kaumālapaʻu | Cliffed arid coast; the commercial harbour sits in a notch, linked to town by Kaumālapaʻu Highway. |

## 4. History, economy and infrastructure

Observed or published facts, with their dates:

- **Plantation footprint:** 54.2 km² in 1937, 68.4 km² in 1978–80 (50.5 km² common to both). The Community Plan and county report both give 18,000 acres (72.8 km²), consistent with the later figure. The operation ended in 1992. These are separate surveys with their own definitions, not a time series of one measure.
- **Earlier land uses (plan, appendix 1.1):** sheep and goat ranching from the 1860s, sugar at Maunalei–Keōmuku in 1898–1901, a ranch until 1951, then pineapple; resorts from 1990–91.
- **Mapped categories differ by date.** 1976 USGS land cover: cropland and pasture 69.6 km². 1978–80 ALUM: pineapple 68.4 km². 2015 and 2020 surveys: commercial crops 0.26 and 0.42 km². 2014 Carbon Assessment: agriculture 0.46 km². Land the crop surveys do not record is not thereby shown to be unused.
- **After pineapple:** 2020 commercial agriculture is 0.42 km². 64.4 km² of the 1978–80 fields is still in the state Agricultural district. That land rates D (50.2 km²) or C (13.7 km²); the island has no A or B land.
- **Ownership:** about 98% of the island has been held by one owner (Larry Ellison / Pūlama Lānaʻi) since 2012. About 117 km of the 184 km road network is recorded as private or company-owned.
- **Population (decennial):** 3,091 (1950), 2,115 (1960), 2,119 (1980), 2,426 (1990), 3,193 (2000), 3,135 (2010), 3,367 (2020). The two census places hold 3,339 of the 2020 total, nearly all in Lānaʻi City.
- **Employment (ACS 2023 five-year estimates, MEDB chart, total 1,636):** accommodation, food, arts and entertainment 712; professional and business 263; education and health 240; public administration 134; construction 107; agriculture, forestry, fishing and mining 30; the rest 150.
- **Visitors by air (chart reading, approximate):** peak about 105,000 (1997), about 84,000 (2019), about 18,000 (2020), about 68,000 (2022–23).
- **Infrastructure:** one airport; one commercial harbour (Kaumālapaʻu) and one small-boat harbour (Mānele); one K–12 school; a critical access hospital; police and fire stations; three wastewater facilities; two golf courses; two resort hotels (213 and 96 units), one 11-unit hotel and seven small vacation rentals. The county report says the water system is privately owned.
- **Community statements, not measurements:** the report's focus group lists one barge a week, scarce affordable housing, a single-employer economy and limited aquifer recharge as concerns.
- **Water (plan):** one aquifer in two sub-aquifers, 3 MGD sustainable yield each; 1.8 MGD pumped in 2013, mostly leeward; Mānele about 1.0 MGD of it.
- **Pressures (plan):** axis deer and mouflon, strawberry guava and erosion around Lānaʻihale; one barge a week; the landfill forecast to fill by 2029.
- **Proposals, not observed:** the plan's growth areas total 1,975 acres: expansion and a university site mainly west of Lānaʻi City, industrial land at Miki Basin, and smaller areas at Mānele and Kaumālapaʻu. The operator projects up to about 6,000 residents. The county report also mentions a 100-acre agriculture park and a 200-acre industrial park.

Relationships useful to both games: freight enters at Kaumālapaʻu and passengers at the airport and Mānele, all converging on one town by the Kaumālapaʻu and Mānele roads. Food, fuel and materials are therefore import dependencies. The large flat idle plantation land sits between the town, airport and harbour, while water and the ridge watershed are the binding constraint. This paragraph is inference.

## 5. Data quality and source conflicts

| Finding | Evidence | Handling |
|---|---|---|
| Two habitat-status values conflict | The Carbon Assessment habitat layer marks 27 km² native dominated; the `habitat_status` attribute on its land-cover layer marks 49 km². | Habitat layer mapped; conflict stated on map 10. |
| Surveyed and modelled vegetation differ | Of 6.6 km² the 1989 survey calls mesic native-tree forest, the Carbon Assessment calls 5.4 km² native wet forest. Much of its 1989 dry native shrub is classed alien. | Both kept, dated; neither treated as current observation. |
| Plan growth acreage | Text says about 2,500 acres; Table 9.2 totals 1,975. | Table used. |
| Stream permanence conflicts | DAR (2008) marks 280 km perennial. NHD (2022) records no perennial flowline; it has 729 km intermittent. The county report cites a lack of surface water; the Community Plan maps streams as intermittent. | Maps show NHD watercourses with no perennial flow. |
| 1989 vegetation levels disagree | The medium level marks 11 km² "Unknown" where the general level names units, and gives "scattered" for a unit the general level calls closed or open forest. | General level used. |
| A GNIS point is misplaced | "Keomuku (historical)" is plotted beside Kōʻele, about 10 km west of Keōmuku Beach on the east shore. | Historical entries are not labelled. |
| Hospital size conflicts | The county report says both 24 beds and 14 staffed beds; the state facility layer says capacity 4. | Not reconciled; do not use a bed count. |
| Labour figures differ by series | 2021: report job count 1,600 (excludes agriculture); MEDB labour force chart about 2,000. | Different measures; keep separate. |
| 2020 population | Decennial 3,367; ACS 2,888. | Use decennial for counts. |
| DEM vertical datum | Neither the image service nor the metadata found states it. | Record as unknown; heights are relative planning values. |
| Historical pineapple layer | Metadata says final QA/QC was not performed; its outline is visibly generalised. | Shown as an outline only. |
| 2015/2020 offset | Metadata says the earlier 3–12 m offset was corrected by republishing. | Current service editions used. |

**Alignment** ([details](review/data/alignment.md)): GNIS latitude/longitude transformed with proj4 differs from served EPSG:3750 geometry by 1.5–1.6 m, so NAD83(HARN) ≈ WGS84 is adequate here and axis order is confirmed. The whole-cell search between coastline and DEM sea level fits best with the DEM sampled 10 m west of the coastline position (reported by the tool as -10 m east, 0 m north), not at zero. The magnitude is one cell, which is the resolution of the search; zero shift scores only 1.9% worse, and the two sources differ in date and method. Exact co-registration is not established. The 1983 contours differ from the DEM by a median of 0.1 m (10–90%: −2.4 to 2.6 m, maximum 28 m). All 14,786 road vertices fall on land. Raster and exact vector areas agree within 0.003 km². The plan's 2013 state land use acreage matches the 2020 layer to 0.01 km² in all four districts.

The DEM has 1.11 km² of positive elevation outside the 1983 coastline and 24 zero cells inside it. The coastline is used as the land mask.

## 6. Acquisition failures and gaps

| Source | Exact failure | Impact | Proposed narrow alternative |
|---|---|---|---|
| `https://www.mauicounty.gov/1685/Lanai-Community-Plan-Update` | HTTP 403, Cloudflare browser challenge. Not bypassed. | Resolved by the owner-supplied plan. Amendments after 2016 not checked. | None needed now. |
| NRCS Soil Data Access and Web Soil Survey hosts | Earlier attempts: connection refused or timed out. Not retried. | None now: superseded by the Box distribution. | None. |
| `https://www.nrcs.usda.gov/.../gridded-soil-survey-geographic-gssurgo-database` | HTTP 403 to `curl` and to a separate web-fetch service. | The distribution page itself was never read, so its link to the Box folder is not confirmed. The folder is served from `nrcs.app.box.com` and owned by "FPAC Box Environment", a USDA account. | Planner may confirm the link in a browser. |
| `https://api.census.gov/data/2023/acs/acs5/profile` | 302 to `missing_key.html`. | No direct ACS tables or margins of error. | Owner supplies a key or exports DP03/DP05; no credentials were used. |
| `files.hawaii.gov/.../{rainfall,isohyet,vegetation,dem,usgs10mdem}.pdf` | 404 (guessed names), then 429 for further requests. | DEM, moisture, ALISH and rain gauge metadata not read. | Fetch the exact links in each layer description later. |

**Soil route used.** The Box `SSURGO` folder offers Hawaiʻi as a gSSURGO file geodatabase (26 MB compressed) and an SQLite GeoPackage (43 MB compressed, 158 MB database). No island-only file was offered there. The GeoPackage was chosen because Bun reads SQLite without a new dependency; Windows `tar` extracted the `.7z`. It covers all Hawaiʻi survey areas; only HI970 rows are used. The planner should confirm that this 43 MB state file is not a "large statewide download" in the milestone's sense. The 1972 survey fallback (Internet Archive `usda-islandsHI1972`) was found but not downloaded.

Also not acquired: temperature, wind and evapotranspiration; power, water-supply and telecom networks; cultural and archaeological sites; building footprints; parcels; bathymetry; DBEDT tables directly (values come through MEDB and the county report); PacIOOS (not needed). The only statewide files are the soil archive above and the state layers clipped to Lānaʻi by query.

## 7. Coverage, size, licensing

- Local, outside Git, in `../m063-geography-data` (override with `M063_DATA`): vectors 68 MB (contours 24 MB of it), DEM 16 MB, documents 4 MB, SVG maps 21 MB. Committed review set: 23 MB.
- Follow-up additions: three state layers (about 26 MB, nearly all Carbon Assessment), the plan PDF (17.8 MB) and its extracted page images, all outside Git (`docs/` is now 155 MB). The three layers were re-acquired into an empty directory with identical checksums.
- Soil correction: 43 MB archive, 220 MB with extraction, outside Git. A clean run of `soils.ts` downloaded the archive again and reproduced the unit table and lock entry byte for byte. NRCS replaces this file periodically; the script stops if the checksum changes.
- Reproduction: a second acquisition into an empty directory gave byte-identical results for all 57 checksummed downloads and layers (same day, same service editions).
- **Licensing:** the state download page says its contents are public domain, without warranty. No layer acquired states its own redistribution terms, so **no raw vector or raster data is committed**. Attribution is preserved per layer in the lock file. USGS, NRCS, USFWS and Census material is US federal work. The 2020 agriculture layer asks for acknowledgement of Perroy & Collier (2021); cite Giambelluca et al. (2013) for rainfall and Price et al. (2012) for moisture zones. MEDB and county report text and charts are not committed; only stated facts appear here. The Community Plan is a county publication; no redistribution statement was checked, so neither the PDF nor its map images are committed. The Carbon Assessment layers carry a USGS, US Forest Service and University of Hawaiʻi credit and no stated redistribution terms.

- **Source archive:** the acquired source editions are preserved in the owner's private Drive; contents, checksums and restore steps are in [ARCHIVE.md](ARCHIVE.md).

## 8. Candidate landscape locations and model requirements

Measured circles are in [candidates.json](review/data/candidates.json). Model requirements are inferences from terrain and land-use evidence. Nothing was checked against imagery or the sprite catalogue, and no model was made.

| Id | Location | Measured | Landscape capabilities a model author would need |
|---|---|---|---|
| A | Hulopoʻe–Mānele coast | 1–51 m, mostly ≤ 8°, sand, cinder, lava, fossil breccia | water edge, sand beach, rock shelf, low cliff, breakwater, road, dry shrub |
| B | Kaumālapaʻu harbour | 0–90 m, 40% at 15–30° | cliff faces at several heights, quay, switchback road, fill |
| C | Lōpā east shore | 1–72 m, arid | flat shore, fishpond wall, shallow water, 4WD track, dry gulch |
| D | Maunalei Gulch mouth | 1–57 m, half ≤ 3°, alluvium and sand | gravel fan, dry streambed, shore road, scrub |
| E | Dry slope by Hii Flats trail (**replaced**) | 420–573 m, 78% over 15°, moderately dry, alien dry shrub and grass | rocky slopes, ledges, gully, scrub, contouring 4WD track |
| F | Kōʻele, town north edge | 494–555 m, 93% ≤ 8° | graded ground, roads and junctions, building pads, gully crossing, lawn and tree edges |
| G | Pālāwai Basin | 334–359 m, 94% ≤ 3° | field soil, furrows, field tracks, fences, drainage, small farm structures |
| H | Kānepuʻu uplands | 509–542 m, flat | dry forest patches, bare red ground, preserve fence, 4WD track |

**Correction to E.** The P01 choice (600–800 m, east-north-east of town) is not a rocky hillside: the Carbon Assessment classes 73% of it native wet forest, and the 1989 survey already showed native forest there. It was replaced by a dry slope found by searching road-side circles for slopes over 15° with shrub, grass or bare cover. That choice still rests on classified cover and slope; no rock outcrop data or imagery was checked.

The plan places Lānaʻi City's expansion west of town on former plantation land, which is an alternative to F for settlement preparation with planned connections.

For M063's three example types: **coastal transition** A (C is a simpler variant), **rocky hillside** E, **settlement preparation with navigation contexts and connections** F. G is the natural Farm-Punk starting point.

## 9. Exploratory tools

From [tools/](tools/), with Bun 1.4.5:

```sh
bun install --frozen-lockfile
bun acquire.ts                      # layers, DEM, documents; --force to refetch
bun inspect.ts [layer ...]          # schema, CRS, coverage, value domains
bun sample.ts point "Lānaʻihale"    # or lon,lat or local x,z
bun sample.ts region "Pālāwai Basin" 900
bun summarize.ts                    # area and cross-layer tables
bun overlay.ts                      # alignment and consistency checks
bun candidates.ts
bun render.ts [map-id ...]          # SVG to the data store, PNG to review/maps
bun inventory.ts                    # source inventory and licences
bun cp_extract.ts [first last]      # text and page images from the supplied plan
bun soils.ts                        # NRCS soil archive, unit table, geometry check (run before summarize/render)
```

**Local frame:** EPSG:3750 (NAD83(HARN) / UTM 4N) minus E 700 000, N 2 290 000; x east, z north, metres. It is a translation only. Engine axis direction and handedness are not decided.

**Method:** every polygon layer is scanline-filled onto the native DEM grid (6.1 million cells; load about 3 s, about 290 MB resident). Area tables and cross-tabs are then simple loops. Rendering takes a few seconds per map.

**Limitations:** no automated tests; no type check was run (no `tsc` available, and Bun does not type-check). Raster summaries lose features thinner than 10 m, including narrow wetlands. Point sampling ignores lines and points except the nearest road and stream. Label placement is greedy and drops colliding names. Soil ratings and attributes were joined by key and not independently checked against a published report.

**Disposition:**

| Tool | Assessment |
|---|---|
| `lib/arcgis`, `lib/store`, `lib/frame`, `lib/raster`, `lib/rasterize`, `lib/tabulate`, `lib/geom` | Reuse candidates; small and generic apart from the origin constant. |
| `lib/map`, `lib/png` | Reuse as a starting point; add tests and better label handling. |
| `sources.ts`, `themes.ts`, `lib/stack` | Keep the declarative idea; redesign as typed atlas layer declarations (class, date, provenance, unknown). |
| `render.ts`, `candidates.ts`, `overlay.ts`, `inventory.ts` | One-off investigation scripts; keep for reference, do not promote. |

Packages: `geotiff`, `proj4`, `@resvg/resvg-js` and `@turf/boolean-point-in-polygon` did real work. `@turf/intersect` was used once, to validate the raster method. `pdfjs-dist` was used only for documents; its bundled JPEG 2000 decoder reads the plan's scanned pages, and `@resvg/resvg-js` downscales them, so no new dependency or native PDF tool was needed. `@turf/area`, `bbox` and `centroid`, `shapefile` and `fflate` were not installed. `@turf/area` is spherical and must not be used on projected coordinates.

## 10. Recommendations for the permanent bench

1. **Raster:** keep the 10 m DEM GeoTIFF as the referenced source, outside Git with a checksum. No tiling or finer island-wide data is needed: the grid fits in memory. Derive slope and class grids on demand; cache them as typed arrays only if profiling calls for it.
2. **Vector:** keep acquired GeoJSON in native EPSG:3750 as the traceable source and apply the frame translation on read. Drop the contour layer from the atlas after this review, since the DEM supersedes it. Convert to integer centimetres only at exchange export.
3. **Layer model:** each layer should carry source, edition date, observation date, class mapping, and an explicit unknown state distinct from "none". Vegetation, soils and 2020 agriculture each mean something different by an empty cell.
4. **Sources of truth:** keep observed layers read-only. Put game interpretations, and resolutions of source conflicts, in separate authored overlays that cite the layer they reinterpret.
5. **Map primitives:** an extent-to-pixel view, class raster, polygon, line and symbol layers, hatched unknown, labels, legend, scale bar, north arrow and local grid were sufficient. SVG with resvg needs no other rendering dependency.
6. **Geometry operations:** raster cross-tabulation plus point-in-polygon covered every analysis here. Add polygon boolean operations only when materialization needs vector output.

## 11. Decisions for the planner

1. Is the 43 MB Hawaiʻi soil archive acceptable under the large-download rule? It is already held outside Git and can be deleted if not.
2. Is the 2014 Carbon Assessment enough as the atlas vegetation base, with the 1989 survey kept as dated evidence?
3. Should plan growth areas be digitised into an authored overlay? That needs georeferencing the plan's map images, which was not done.
4. Is excluding raw data from Git acceptable, or should redistribution terms be confirmed so compact layers can be committed?
