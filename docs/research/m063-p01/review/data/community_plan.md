# Lānaʻi Community Plan 2016: digest for the atlas

Read from the owner-supplied PDF (kept outside Git; checksum under `owner/community_plan` in `../../sources.lock.json`). Page numbers are PDF pages. `tools/cp_extract.ts` reproduces the text and page images. The text layer drops punctuation, so figures here were read from page images.

## Identity and limits

- Cover: "Lānaʻi Community Plan 2016", County of Maui (p. 3). 198 pages: 13 chapters, appendices and a map book (maps dated 1/21/2016).
- Front matter: Ordinance 4343, Bill 67 (2016), adopting the plan and repealing the 1998 plan (pp. 1–2). This copy is marked "Draft 1"; no enactment date or signature was seen on those pages. Later amendments are unknown.
- The plan states policy and proposals. Its "planned" and "proposed" items are not observed conditions.
- Its maps are page images without coordinates. They were read, not georeferenced or digitised.

## Facts relevant to the atlas

| Topic | Plan statement | PDF page | Against atlas data |
|---|---|---:|---|
| Size and summit | 140.5 sq mi (363.9 km²); Lānaʻihale 3,366 ft (1,026 m) | 19 | Coastline area 365.4 km²; highest DEM cell 1,031 m |
| Climate | under 10 in/yr on lowland coasts, 30–40 in above 2,000 ft; strong trades raise evaporation and erosion on the north and east | 14 | Consistent with arid coasts and wet ridge |
| Rainfall | Lānaʻi City 28.3 in, airport 15.6 in, Mānele 15 in | 81 | Adds station values; period not stated on that page |
| Landform | broad shield volcano; Pālāwai Basin is a remnant caldera, its rim forming the Lānaʻihale ridge | 14 | New context for the basin and ridge |
| Water | one aquifer, two sub-aquifers, 3 MGD sustainable yield each; 1.8 MGD pumped in 2013, mostly leeward; Mānele about 1.0 MGD | 59 | New; state layer gives boundaries only |
| Vegetation | most vegetation outside the two forest conservation areas is non-native; Lānaʻihale 3,588 ac (2,300 fenced), Kānepuʻu 590 ac | 33 | Agrees with the Carbon Assessment broadly |
| Pressures | axis deer and mouflon, strawberry guava, erosion (upwards of 2,200 tons a year around Lānaʻihale) | 33, 180 | New context |
| Settlement | about 3,100 residents, mainly Lānaʻi City; 98% single owner; no permanent settlement on the windward and northern side | 103 | Agrees with census places |
| Zoning | most land is interim-zoned and needs rezoning | 104 | County zoning layer is a weak guide to intended use |
| History | sheep and goat ranching from the 1860s; sugar at Maunalei–Keōmuku 1898–1901; Dole bought the island 1922; city built from 1923; ranch closed 1951; 18,000 ac of pineapple; resorts 1990–91; pineapple ended 1992 | 179–181 | Adds the ranching and sugar periods |

## Planned growth (Table 9.2, p. 109; not built as of the plan)

| Area | Acres | Where (from Maps 9.3–9.6) |
|---|---:|---|
| Lānaʻi City: mixed-use expansion 546, university 524, parks and drainage 346, rural 50, film studios 22 | 1,488 | mainly west of town; Paliamano Gulch linear park; studios south-east |
| Airport and Miki Basin: airport 46, light industrial 100, heavy industrial 100 | 246 | south-east side of the runway, along Miki Road |
| Mānele: mixed-use (Mānele Mauka) 105, rural 76 | 181 | by the Kaupili–Mānele Road junction; above Poʻopoʻo |
| Kaumālapaʻu: mixed-use 50, heavy industrial 10 | 60 | at the harbour and just inland |
| **Total** | **1,975** | |

The text on p. 104 says "approximately 2,500 acres"; the table totals 1,975.

## Map book index

| Page | Map | Useful content |
|---:|---|---|
| 164 | 3.1 Environment | dryland and wet forest, critical habitat, sanctuaries |
| 165 | 3.2 Natural resources | forest, ALISH soils, quarry, game management area |
| 166 | 5.1 Cultural and historic | ahupuaʻa, trails, cemeteries, Keōmuku village site, Kaunolū |
| 167 | 7.1 Infrastructure and utilities | three wells, pump station, power plant, solar farm, landfill, quarries, wastewater, treated-water areas |
| 168–170 | 7.2–7.4 Transport | road ownership and class, ferry and air routes, proposed roads |
| 171 | 8.1 Public facilities | school, library, post office, parks, treatment plants |
| 172 | 9.1 State land use | |
| 173–177 | 9.2–9.6 Community plan land use | designations island-wide and by growth area |

Map 3.2's forest layer is the 1976 USGS land cover, and its soils layer is ALISH (p. 162), so neither is newer evidence than the state layers.

## Checks

- Table 9.1 (p. 103) state land use district acreage matches the 2020 state layer to 0.01 km² in all four districts (`alignment.md`).
