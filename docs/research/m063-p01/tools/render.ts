// bun render.ts [map id ...]   Thematic maps as SVG (local data store) and PNG (review/maps).
import { Resvg } from "@resvg/resvg-js";
import { join } from "node:path";
import { features, loadStack } from "./lib/stack.ts";
import { MapView, legend, page, rgb, type Label, type LegendItem, type RGB } from "./lib/map.ts";
import { bboxOf, geomArea, pointsOf, type BBox } from "./lib/geom.ts";
import { fromLocal } from "./lib/frame.ts";
import { dataPath, readJson, REVIEW, save } from "./lib/store.ts";
import { ELEVATION_BANDS, THEMES, bandOf } from "./themes.ts";
import { CANDIDATES } from "./candidates.ts";
import { summarize } from "./lib/tabulate.ts";
import { locate } from "./sample.ts";

const s = await loadStack();
const summary = summarize(s);
const lock = readJson(join(REVIEW, "..", "sources.lock.json"));
const retrieved = lock.coastline.retrieved as string;
const coast = features("coastline").map((f) => f.geometry);
const geoms = (id: string, keep: (p: any) => boolean = () => true) => features(id).filter((f) => keep(f.properties)).map((f) => f.geometry);
const watercourses = () => geoms("nhd_flowlines", (p) => p.fcode !== 56600); // 56600 is NHD coastline
const theme = (id: string) => THEMES.find((t) => t.id === id)!;

const b = bboxOf(coast);
const EXTENT: BBox = [b[0] - 700, b[1] - 700, b[2] + 700, b[3] + 700];
const W = 2200, MAP_W = 1640, LX = 1730, LW = 430, TOP = 100;
const view = () => new MapView(60, TOP, MAP_W, EXTENT);

// Hillshade (sun from the north-west) reused as a multiplier over every island-wide base.
const shade = new Float32Array(s.land.length).fill(1);
for (let r = 1; r < s.height - 1; r++)
  for (let c = 1; c < s.width - 1; c++) {
    const i = r * s.width + c;
    const dx = (s.elevation[i + 1]! - s.elevation[i - 1]!) / (2 * s.cell), dn = (s.elevation[i - s.width]! - s.elevation[i + s.width]!) / (2 * s.cell);
    const len = Math.hypot(dx, dn, 1), light = (dx * 0.5 - dn * 0.5 + 0.707) / len;
    shade[i] = Math.max(0.55, Math.min(1.18, 0.55 + 0.64 * Math.max(0, light)));
  }
const lit = (c: RGB, i: number, amount = 1): [number, number, number] => c.map((v) => Math.min(255, v * (1 + (shade[i]! - 1) * amount))) as RGB;
const SEA = "#dcebf2";
function base(m: MapView, color: (i: number) => RGB, amount = 0.9) {
  m.add(`<rect x="${m.x}" y="${m.y}" width="${m.width}" height="${m.height}" fill="${SEA}"/>`);
  return m.raster(s, (i) => (s.land[i] ? lit(color(i), i, amount) : null));
}
const themed = (m: MapView, id: string, none: string | null = null, amount = 0.6) => {
  const colors = theme(id).classes.map((c) => rgb(c[1])), empty = none ? rgb(none) : null;
  m.add(`<rect x="${m.x}" y="${m.y}" width="${m.width}" height="${m.height}" fill="${SEA}"/>`);
  if (!empty) m.polygons(coast, 'fill="url(#hatch)"'); // unknown / unmapped coverage stays visibly hatched
  return m.raster(s, (i) => { if (!s.land[i]) return null; const k = s.themes[id]![i]!; return k ? lit(colors[k - 1]!, i, amount) : empty ? lit(empty, i, amount) : null; });
};
const outline = (m: MapView) => m.polygons(coast, 'fill="none" stroke="#31586b" stroke-width="1.6"');
const themeLegend = (id: string): LegendItem[] => theme(id).classes.map(([label, color]) => ({ label, color }));

const names = (classes: string[], filter: (n: string) => boolean = () => true): Label[] =>
  classes.flatMap((cls) => features("place_names").filter((f) => f.properties.feature_class === cls && filter(f.properties.feature_name) && !/historical/i.test(f.properties.feature_name))
    .map((f) => ({ at: pointsOf(f.geometry)[0]!, text: f.properties.feature_name as string, dot: true, italic: cls === "Bay" || cls === "Harbor" })));
const major = ["Lānaʻihale", "Lānaʻi City", "Hulopoʻe Bay", "Mānele Bay", "Kaumalapau Harbor", "Maunalei Gulch", "Pālāwai Basin", "Kaunolū Bay", "Polihua Beach", "Kaiolohia Bay", "Lōpā Beach", "Miki", "Kānepuʻu", "Kaʻena Point", "Keanapapa Point", "Puʻumanu", "Mānele Cone"];
const majorLabels = () => major.flatMap((n) => features("place_names").filter((f) => f.properties.feature_name === n).slice(0, 1)
  .map((f) => ({ at: pointsOf(f.geometry)[0]!, text: n, dot: true, bold: n === "Lānaʻi City", size: n === "Lānaʻi City" || n === "Lānaʻihale" ? 20 : 17 })));

const FOOT = (sources: string) => [
  `Sources: ${sources}. Retrieved ${retrieved}. Frame: NAD83(HARN) / UTM 4N (EPSG:3750) minus E 700 000, N 2 290 000; grid labels in local km.`,
  "Planning reference, not a survey or legal boundary. Hatching = not mapped / unknown by that source. Full inventory and licences: sources.lock.json and FINDINGS.md.",
];
const emit = (name: string, width: number, height: number, svg: string) => {
  save(dataPath("maps", `${name}.svg`), svg);
  const out = new Resvg(svg, { font: { loadSystemFonts: true, defaultFontFamily: "Segoe UI" } }).render().asPng();
  save(join(REVIEW, "maps", `${name}.png`), out);
  console.log(name.padEnd(28), `${width}x${height}`, (out.length / 1024 / 1024).toFixed(2), "MB");
};
const single = (name: string, title: string, subtitle: string, m: MapView, items: LegendItem[], sources: string) => {
  const height = TOP + m.height + 110;
  emit(name, W, height, page(W, height, title, subtitle, m.svg() + legend(LX, TOP, LW, items), FOOT(sources)));
};

const maps: Record<string, () => void> = {
  "01-topography": () => {
    const m = view(), colors = ELEVATION_BANDS.map((x) => rgb(x[2]));
    base(m, (i) => colors[bandOf(ELEVATION_BANDS, s.elevation[i]!)]!, 1);
    m.lines(geoms("contours100ft", (p) => p.contour % 500 === 0), 'stroke="#6b4a32" stroke-width="0.9" stroke-opacity="0.65"');
    m.lines(watercourses(), 'stroke="#2f7fb5" stroke-width="0.9"');
    outline(m);
    m.labels([...majorLabels(), ...names(["Summit"]), ...names(["Valley"]), ...names(["Bay", "Cape"])].map((l) => ({ size: 15, ...l })));
    single("01-topography", "Lānaʻi — topography and named features", "USGS 10 m DEM (hillshade + height bands); 500 ft contour lines from the state 100 ft contour layer", m, [
      { heading: "Elevation (m)" }, ...ELEVATION_BANDS.map(([label, , color]) => ({ label, color })),
      { heading: "Lines" }, { label: "500 ft contour (1983 30 m DEM)", line: "#6b4a32" }, { label: "Watercourse / gulch (NHD 2022)", line: "#2f7fb5" },
      { heading: "Read with care" }, { note: "Highest DEM cell 1031 m (Lānaʻihale). Height datum of the DEM is not stated by the service. NHD records these watercourses as intermittent; lines do not imply flowing water." },
      { note: "Labels are GNIS points placed greedily; names that would collide are omitted." },
    ], "USGS 10 m DEM; state 100 ft contours; NHD flowlines; GNIS (Nov 2026)");
  },

  "02-settlement-infrastructure": () => {
    const m = view();
    base(m, () => rgb("#e9e6dc"));
    m.polygons(geoms("cdp"), 'fill="#f0c36d" fill-opacity="0.25" stroke="#a9761c" stroke-width="1.5" stroke-dasharray="7 5"');
    m.polygons(geoms("airports"), 'fill="#8f8fb8" fill-opacity="0.8" stroke="#44446a"');
    m.lines(geoms("roads", (p) => /4WD|TRAIL|TR$/.test(`${p.fullname} ${p.streettype}`)), 'stroke="#8a6d52" stroke-width="1.6" stroke-dasharray="6 4"');
    m.lines(geoms("roads", (p) => !/4WD|TRAIL|TR$/.test(`${p.fullname} ${p.streettype}`)), 'stroke="#2b2b2b" stroke-width="2"');
    m.lines(geoms("trails"), 'stroke="#c0392b" stroke-width="2.5" stroke-dasharray="3 4"');
    outline(m);
    const pt = (id: string, shape: "circle" | "square" | "triangle" | "diamond", color: string) => { for (const g of geoms(id)) for (const p of pointsOf(g)) m.symbol(p, shape, color, 7); };
    pt("harbors_small", "diamond", "#1f6fb2"); pt("wastewater", "triangle", "#6f4e9c"); pt("golf", "circle", "#3f8f4a");
    m.symbol(locate("Kaumalapau Harbor"), "diamond", "#0b3d6b", 9);
    const road = (name: string, at: [number, number]) => ({ at: fromLocal(at), text: name, size: 15, italic: true });
    m.labels([...majorLabels(), road("Lanai Airport", [13200, 9800]), road("Kaumalapau Hwy", [12500, 11300]), road("Manele Rd", [18600, 8200]), road("Keomuku Hwy", [18400, 18000]), road("Munro Trail (4WD)", [20600, 14800]), road("Polihua Rd (4WD)", [8600, 19600])]);
    // Lānaʻi City inset: county zoning is the finest settlement fabric among the acquired layers.
    const c = locate("Lānaʻi City"), inset = new MapView(LX, TOP + 390, LW, [c[0] - 1100, c[1] - 1300, c[0] + 1100, c[1] + 1100]);
    const zone: [RegExp, string, string][] = [[/^R-|^A-|^PD/, "#f2c879", "Residential / apartment / project district"], [/^B-/, "#d9534f", "Business (country town)"], [/^M-/, "#8e6bb0", "Industrial"], [/^P-1/, "#6fa8dc", "Public / quasi-public"], [/^PK|^OS/, "#8cc08c", "Park / open space"], [/^H-/, "#e58fbf", "Hotel"], [/^AG/, "#e8e0a8", "Agriculture"], [/^RU/, "#d8a95f", "Rural"], [/^Road/, "#ffffff", "Road parcels"]];
    base(inset, () => rgb("#eeece4"), 0.5);
    for (const [re, color] of zone) inset.polygons(geoms("zoning", (p) => re.test(p.zone_dist)), `fill="${color}" stroke="#777" stroke-width="0.5"`);
    inset.lines(geoms("roads"), 'stroke="#333" stroke-width="1.2"');
    const mark: [string, "circle" | "square" | "triangle" | "diamond", string, string][] = [["schools", "square", "#1b4f9c", "School"], ["hospitals", "circle", "#c0392b", "Hospital"], ["police", "triangle", "#1a1a1a", "Police"], ["fire", "diamond", "#e05a00", "Fire"], ["hotels", "circle", "#b03a85", "Lodging"]];
    for (const [id, shape, color] of mark) for (const g of geoms(id)) for (const p of pointsOf(g)) inset.symbol(p, shape, color, 7);
    const items: LegendItem[] = [
      { label: "Road", line: "#2b2b2b" }, { label: "Road or track named 4WD / trail", line: "#8a6d52", dash: "6 4" }, { label: "Na Ala Hele trail", line: "#c0392b", dash: "3 4" },
      { label: "Census designated place (2020)", color: "#f6dfaf" }, { label: "Airport property", color: "#8f8fb8" },
      { label: "Harbor (dark: Kaumālapaʻu, commercial)", color: "#1f6fb2", shape: "diamond" }, { label: "Wastewater plant", color: "#6f4e9c", shape: "triangle" }, { label: "Golf course", color: "#3f8f4a", shape: "circle" },
      { note: "Road surface is not a source attribute; '4WD' is from the road name. Wells, power plant, solar farm, landfill and quarries are not plotted here: see Community Plan 2016 Map 7.1 (PDF page 167), which is not georeferenced." },
      { heading: "Inset: Lānaʻi City zoning" },
    ];
    const iy = TOP + 390 + inset.height + 45, height = Math.max(TOP + m.height + 110, iy + 470);
    const key = legend(LX, iy, LW, [...zone.slice(0, 8).map(([, color, label]) => ({ label, color })), ...mark.map(([, shape, color, label]) => ({ label, color, shape }))]);
    emit("02-settlement-infrastructure", W, height, page(W, height, "Lānaʻi — settlement, roads and infrastructure", "County road centrelines (April 2025), state facility points, 2020 census places, county zoning (July 2025)",
      m.svg() + inset.svg({ grid: 1000, scaleBar: 500, north: false }) + legend(LX, TOP, LW, items) + key, FOOT("Maui County roads and zoning via State GIS; state facility layers; Census 2020")));
  },

  "03-agriculture-history": () => {
    const m = view();
    themed(m, "alum1980", "#ebe8de");
    m.polygons(geoms("pineapple1937"), 'fill="none" stroke="#7a2e0e" stroke-width="3" stroke-dasharray="10 6"');
    m.lines(geoms("roads"), 'stroke="#555" stroke-width="0.9"');
    outline(m);
    m.labels(majorLabels());
    // Newer baselines are tiny: show them at readable scale.
    const nb = bboxOf(geoms("ag2020")), cx = (nb[0] + nb[2]) / 2, cy = (nb[1] + nb[3]) / 2;
    const inset = new MapView(LX, TOP + 420, LW, [cx - 2200, cy - 2200, cx + 2200, cy + 2200]);
    themed(inset, "ag2020", "#ebe8de");
    inset.lines(geoms("roads"), 'stroke="#555" stroke-width="1"');
    inset.polygons(geoms("ag2015"), 'fill="none" stroke="#111" stroke-width="2" stroke-dasharray="5 3"');
    inset.labels([{ at: locate("Lānaʻi City"), text: "Lānaʻi City", bold: true }]);
    const [mx, my] = m.px([cx - 2200, cy + 2200]);
    m.add(`<rect x="${mx}" y="${my}" width="${4400 * m.scale}" height="${4400 * m.scale}" fill="none" stroke="#111" stroke-width="2"/>`);
    const height = TOP + m.height + 110;
    const area = (id: string) => (features(id).reduce((a, f) => a + geomArea(f.geometry), 0) / 1e6);
    emit("03-agriculture-history", W, height, page(W, height, "Lānaʻi — plantation agriculture then and now", "Pineapple land 1937 and 1978-80 against commercial agriculture mapped from 2011-13 and 2018-20 imagery",
      m.svg() + inset.svg({ grid: 2000, scaleBar: 1000, north: false }) + legend(LX, TOP, LW, [
        { label: "Pineapple, ALUM 1978-80 (68.4 km²)", color: "#e8a33d" }, { label: `Pineapple land 1937 (${area("pineapple1937").toFixed(1)} km², QA not completed)`, line: "#7a2e0e", dash: "10 6" },
        { label: "Not recorded as pineapple in 1978-80", color: "#ebe8de" },
        { note: "ALUM records only pineapple on Lānaʻi; grazing classes exist in the schema but none are mapped here." },
        { heading: "Inset (black square): newer baselines" },
      ]) + legend(LX, TOP + 420 + inset.height + 40, LW, [
        { label: "Diversified crop, 2020 (0.38 km²)", color: "#4f9d4a" }, { label: "Flowers / foliage / landscape, 2020 (0.04 km²)", color: "#c45fb0" }, { label: "2015 baseline outline (0.26 km² total)", line: "#111", dash: "5 3" },
        { note: "The two inset surveys map commercial crops only. Uncoloured land is not recorded by them, which does not show it is unused (gardens, grazing, hunting). Categories are not comparable with the 1978-80 ALUM commodities. Pineapple operations ended 1992 (Community Plan 2016)." },
      ]), FOOT("ALUM 1978-80; Dept. of Health historical pineapple 1937; HDOA/UH Hilo agricultural baselines 2015 and 2020")));
  },

  "04-soils-land-rating": () => {
    const m = view();
    themed(m, "lsb");
    m.polygons(geoms("soils"), 'fill="none" stroke="#5a4634" stroke-width="0.6" stroke-opacity="0.7"');
    m.polygons(geoms("alish", (p) => p.agtype === "2"), 'fill="none" stroke="#6b2fa0" stroke-width="2.4"');
    outline(m);
    const units = new Map<string, any>();
    for (const f of features("soils")) { const k = f.properties.musym, a = geomArea(f.geometry); if (!units.has(k) || units.get(k).a < a) units.set(k, { a, f }); }
    const labelAt = (g: any) => { const bb = bboxOf([g]); return [(bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2]; };
    m.labels([...units].sort((a, b) => b[1].a - a[1].a).map(([k, v]) => ({ at: labelAt(v.f.geometry), text: k, size: 13 })));
    single("04-soils-land-rating", "Lānaʻi — soils and agricultural land rating", "NRCS map-unit polygons (Nov 2023 snapshot) over Land Study Bureau productivity 1965-72; ALISH 'Unique' 1977 outlined", m, [
      { heading: "LSB overall productivity (A best)" }, ...themeLegend("lsb"), { label: "Not rated (urban and other)", hatch: true },
      { heading: "Overlays" }, { label: "NRCS soil map-unit boundary", line: "#5a4634" }, { label: "ALISH 'Unique' agricultural land", line: "#6b2fa0" },
      { note: "No A or B land on the island: C 4.9%, D 22.6%, E 69.1%." },
      { heading: "Soil units" }, { note: "Letter codes are NRCS map-unit symbols. Names and properties: review/data/soil_mapunits.csv; see maps 11 and 12." },
    ], "NRCS gSSURGO via State GIS; Land Study Bureau 1965-72; ALISH 1977");
  },

  "11-soil-surface-texture": () => {
    const m = view();
    themed(m, "soil_texture");
    m.polygons(geoms("soils"), 'fill="none" stroke="#3d3128" stroke-width="0.5" stroke-opacity="0.6"');
    m.lines(geoms("roads"), 'stroke="#222" stroke-width="0.8" stroke-opacity="0.5"');
    outline(m);
    single("11-soil-surface-texture", "Lānaʻi — soils: surface texture", "Texture of the top horizon of each map unit's largest component; minor components are not shown", m, [
      { heading: "Surface texture" }, ...themeLegend("soil_texture"),
      { note: "NRCS SSURGO survey area HI970 version 21, published 2026-10-01, mapped at 1:24,000. Representative values for planning, not a site investigation." },
    ], "NRCS SSURGO 2026-10-01; soil polygons from State GIS; county roads");
  },

  "12-soil-capability": () => {
    const m = view();
    themed(m, "soil_capability");
    m.polygons(geoms("soils"), 'fill="none" stroke="#3d3128" stroke-width="0.5" stroke-opacity="0.6"');
    m.lines(geoms("roads"), 'stroke="#222" stroke-width="0.8" stroke-opacity="0.5"');
    outline(m);
    single("12-soil-capability", "Lānaʻi — soils: agricultural limitation", "NRCS non-irrigated land capability class of each map unit (dominant condition)", m, [
      { heading: "Capability class" }, ...themeLegend("soil_capability"),
      { note: "NRCS SSURGO survey area HI970 version 21, published 2026-10-01, mapped at 1:24,000. Representative values for planning, not a site investigation." },
    ], "NRCS SSURGO 2026-10-01; soil polygons from State GIS; county roads");
  },

  "05-climate-water": () => {
    const m = view();
    themed(m, "moisture", "#e4e4e4");
    m.polygons(geoms("aquifers"), 'fill="none" stroke="#333" stroke-width="1.6"');
    m.lines(watercourses(), 'stroke="#1f6fa8" stroke-width="1.1"');
    m.lines(geoms("rain_isohyets"), 'stroke="#9c1f5a" stroke-width="3"');
    m.polygons(geoms("nhd_waterbodies"), 'fill="#0b4f8a" stroke="#0b4f8a" stroke-width="3"');
    outline(m);
    const gauges = features("rain_gauges").filter((f) => f.properties.annavgin > 0);
    for (const f of gauges) m.symbol(pointsOf(f.geometry)[0]!, "circle", f.properties.stationsta === "Current" ? "#111" : "#fff", 6, f.properties.stationsta === "Current" ? "#fff" : "#111");
    for (const f of features("aquifers")) { const bb = bboxOf([f.geometry]); m.labels([{ at: [(bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2], text: `${f.properties.system} aquifer`, size: 15, color: "#333" }]); }
    m.labels(gauges.sort((a, b) => Number(b.properties.stationsta === "Current") - Number(a.properties.stationsta === "Current")).map((f) => ({ at: pointsOf(f.geometry)[0]!, text: `${Math.round(f.properties.annavgin)}″`, size: 14 })));
    m.labels(f_iso());
    function f_iso(): Label[] { return features("rain_isohyets").map((f) => ({ at: (f.geometry.type === "LineString" ? f.geometry.coordinates : f.geometry.coordinates[0])[0], text: `${f.properties.contour}″ isohyet`, size: 16, color: "#9c1f5a", bold: true })); }
    single("05-climate-water", "Lānaʻi — climate and water", "Moisture zones (2012), mean annual rainfall from the Rainfall Atlas (gauges and published isohyets), NHD watercourses, aquifer systems", m, [
      { heading: "Moisture zone" }, ...themeLegend("moisture").slice(0, 6),
      { heading: "Rainfall (inches per year)" }, { label: "Isohyets: outer 25″, inner 35″ (only two published)", line: "#9c1f5a" }, { label: "Gauge, current", color: "#111", shape: "circle" }, { label: "Gauge, discontinued", color: "#fff", shape: "circle" },
      { heading: "Water" }, { label: "Watercourse (NHD 2022: intermittent)", line: "#1f6fa8" }, { note: "DAR (2008) calls 280 km of these perennial; NHD records none as perennial. No perennial flow is shown." }, { label: "Aquifer system boundary", line: "#333" }, { label: "NHD waterbody (small reservoirs, ponds)", color: "#0b4f8a" },
      { note: "Temperature, wind, evapotranspiration and water-supply infrastructure were not acquired. Gauge records end at different years (1976 to present)." },
    ], "Price et al. 2012 moisture zones; Rainfall Atlas of Hawaiʻi 2011; DAR streams 2008; NHD 2022; DLNR aquifers");
  },

  "06-vegetation-reserves": () => {
    const m = view();
    themed(m, "vegetation");
    m.polygons(geoms("reserves", (p) => p.type === "gma"), 'fill="none" stroke="#a5661b" stroke-width="3" stroke-dasharray="14 6"');
    m.polygons(geoms("reserves", (p) => p.type === "tnc"), 'fill="#1f8a55" fill-opacity="0.45" stroke="#0f5232" stroke-width="2.5"');
    for (const g of geoms("reserves", (p) => p.type === "ws")) { const bb = bboxOf([g]); m.symbol([(bb[0] + bb[2]) / 2, (bb[1] + bb[3]) / 2], "diamond", "#2d6fae", 7); }
    m.polygons(geoms("wetlands", (p) => /Freshwater/.test(p.wetland_type)), 'fill="#2a7fbf" stroke="#2a7fbf" stroke-width="2"');
    outline(m);
    m.labels(majorLabels());
    single("06-vegetation-reserves", "Lānaʻi — vegetation, reserves and wetlands", "Upland vegetation survey (1976-81) covers only the ridge; reserves current to March 2026", m, [
      { heading: "Upland vegetation, general level" }, ...themeLegend("vegetation"), { label: "Not surveyed (94.5% of island)", hatch: true },
      { heading: "Management" }, { label: "Cooperative game management area", line: "#a5661b", dash: "14 6" }, { label: "Kānepuʻu preserve (TNC)", color: "#6fb894" }, { label: "Islet seabird sanctuary", color: "#2d6fae", shape: "diamond" },
      { label: "Freshwater wetland / pond (NWI)", color: "#2a7fbf" },
      { heading: "Read with care" }, { note: "The survey is 45-50 years old and its general and medium levels disagree for some units. Hatched means not surveyed, not bare. Island-wide compiled land cover is on maps 09 and 10." },
    ], "Jacobi 1989 (USFWS); DLNR reserves; National Wetlands Inventory 2024");
  },

  "07-regional-overview": () => {
    const m = view();
    themed(m, "slud", "#eeeeee", 0.8);
    m.polygons(geoms("alum1980", (p) => p.commodity === "P"), 'fill="#d9822b" fill-opacity="0.28" stroke="#a65a10" stroke-width="1.5"');
    m.lines(watercourses(), 'stroke="#1f6fa8" stroke-width="0.8"');
    m.lines(geoms("roads"), 'stroke="#2b2b2b" stroke-width="1.6"');
    outline(m);
    const regions: [string, number, number][] = [["NORTHWEST PLATEAU — Kānepuʻu", 8200, 21300], ["NORTHEAST SHORE & GULCHES", 21800, 20200], ["LĀNAʻIHALE RIDGE", 23500, 14300], ["EAST SHORE — Keōmuku–Lōpā", 24800, 9800], ["CENTRAL PLATEAU — town", 12700, 15200], ["PĀLĀWAI BASIN", 15400, 8300], ["SOUTHWEST SEA CLIFFS", 9400, 6700], ["SOUTH COAST — Mānele", 22600, 4300]];
    for (const c of CANDIDATES) {
      const p = locate(c.at), [x, y] = m.px(p);
      m.add(`<circle cx="${x}" cy="${y}" r="${Math.max(17, c.radius * m.scale)}" fill="#fff" fill-opacity="0.35" stroke="#b0003a" stroke-width="3.5"/><text x="${x}" y="${y + 9}" text-anchor="middle" font-size="25" font-weight="bold" fill="#b0003a">${c.id}</text>`);
    }
    m.labels(regions.map(([text, x, z]) => ({ at: fromLocal([x, z]), text, bold: true, size: 19, color: "#222" })));
    m.labels(majorLabels());
    single("07-regional-overview", "Lānaʻi — regional overview", "State land use districts (2020), 1978-80 pineapple footprint, roads, watercourses and candidate landscape locations A-H", m, [
      { heading: "State land use district" }, ...themeLegend("slud"),
      { heading: "Overlays" }, { label: "Pineapple 1978-80", color: "#e7b277" }, { label: "Road", line: "#2b2b2b" }, { label: "Watercourse (intermittent)", line: "#1f6fa8" },
      { heading: "Candidate locations (inferred, not designs)" }, ...CANDIDATES.map((c) => ({ note: `${c.id}  ${c.name} — ${c.kind}` })),
      { note: "Region names are descriptive labels written for this investigation, not administrative areas." },
    ], "State Land Use Commission 2020; ALUM; county roads; NHD; GNIS");
  },

  "08-candidate-locations": () => {
    const cw = 500, cols = 4, parts: string[] = [];
    CANDIDATES.forEach((c, i) => {
      const p = locate(c.at), half = Math.max(700, c.radius * 1.25);
      const m = new MapView(60 + (i % cols) * (cw + 40), 140 + Math.floor(i / cols) * (cw + 90), cw, [p[0] - half, p[1] - half, p[0] + half, p[1] + half]);
      const colors = ELEVATION_BANDS.map((x) => rgb(x[2]));
      base(m, (k) => colors[bandOf(ELEVATION_BANDS, s.elevation[k]!)]!, 1.2);
      // 10 m contour bands from the DEM: darken cells where the band changes to the east or south.
      m.raster(s, (k) => (s.land[k] && (Math.floor(s.elevation[k]! / 20) !== Math.floor(s.elevation[k + 1]! / 20) || Math.floor(s.elevation[k]! / 20) !== Math.floor(s.elevation[k + s.width]! / 20)) ? [90, 60, 40, 150] : null));
      m.polygons(geoms("nhd_waterbodies"), 'fill="#2a7fbf"');
      m.lines(watercourses(), 'stroke="#1f6fa8" stroke-width="2" stroke-dasharray="7 3"');
      m.lines(geoms("roads"), 'stroke="#111" stroke-width="2.6"');
      outline(m);
      const [x, y] = m.px(p);
      m.add(`<circle cx="${x}" cy="${y}" r="${c.radius * m.scale}" fill="none" stroke="#b0003a" stroke-width="3" stroke-dasharray="10 6"/>`);
      parts.push(`<text x="${m.x}" y="${m.y - 12}" font-size="19" font-weight="bold">${c.id}  ${c.name}</text>` + m.svg({ grid: 100000, scaleBar: 200, north: i % cols === cols - 1 }));
    });
    const width = 60 + cols * (cw + 40) + 20, height = 140 + 2 * (cw + 90) + 40;
    emit("08-candidate-locations", width, height, page(width, height, "Lānaʻi — candidate small landscape locations", "10 m DEM with 20 m contour steps, intermittent watercourses (dashed), roads; dashed circle = measured sample area. Colours as map 01.", parts.join(""), FOOT("USGS 10 m DEM; county roads; NHD")));
  },
  "09-land-cover": () => {
    const m = view();
    themed(m, "cah_general", null, 0.7);
    m.lines(geoms("roads"), 'stroke="#222" stroke-width="1"');
    outline(m);
    m.labels(majorLabels());
    const area = (label: string) => summary.cah_general!.find((r) => r.label === label)?.km2 ?? 0;
    single("09-land-cover", "Lānaʻi — island-wide land cover (Carbon Assessment of Hawaiʻi)", "Compiled from earlier land-cover maps and imagery, latest edits 2014. A modelled classification, not a field survey.", m, [
      { heading: "General unit (km²)" }, ...theme("cah_general").classes.filter(([l]) => area(l) >= 0.05).map(([label, color]) => ({ label: `${label}  ${area(label).toFixed(1)}`, color })),
      { heading: "Read with care" }, { note: "'Alien Dry Forest' on Lānaʻi is mostly the detailed unit 'Kiawe dry forest and shrubland' (121 km²). Units under 0.05 km² are omitted from this key. Native/alien labels are the source's; the 2016 Community Plan also says most vegetation outside the two forest conservation areas is non-native." },
    ], "USGS / USFS / University of Hawaiʻi Carbon Assessment land cover via State GIS");
  },

  "10-habitat-status": () => {
    const m = view();
    themed(m, "cah_habitat", null, 0.7);
    m.polygons(geoms("reserves", (p) => p.type === "tnc"), 'fill="none" stroke="#111" stroke-width="2.5"');
    m.lines(geoms("roads"), 'stroke="#222" stroke-width="1"');
    outline(m);
    m.labels(majorLabels());
    single("10-habitat-status", "Lānaʻi — habitat status (degree of disturbance)", "Carbon Assessment habitat status v3.4, September 2014", m, [
      { heading: "Status (km²)" }, ...theme("cah_habitat").classes.map(([label, color]) => ({ label: `${label}  ${summary.cah_habitat!.find((r) => r.label === label)!.km2.toFixed(1)}`, color })),
      { label: "Kānepuʻu preserve (TNC)", line: "#111" },
      { heading: "Conflict" }, { note: "The land-cover layer (map 09) carries its own habitat_status attribute that disagrees: it marks 49 km² native dominated against 27 km² here." },
    ], "Carbon Assessment of Hawaiʻi habitat status; DLNR reserves");
  },
};

const only = process.argv.slice(2);
for (const [id, draw] of Object.entries(maps)) if (!only.length || only.includes(id)) draw();
