// The single place where source attributes become map classes. Labels follow the service renderers / metadata.
import { existsSync } from "node:fs";
import { dataPath, readJson } from "./lib/store.ts";

export type Theme = { id: string; layer: string; title: string; dated: string; classes: [label: string, color: string][]; classOf: (p: Record<string, any>) => string | null; blank?: string };

const byMap = (field: string, map: Record<string, string>) => (p: Record<string, any>) => map[String(p[field])] ?? null;
const same = (field: string, labels: [string, string][]) => byMap(field, Object.fromEntries(labels.map(([l]) => [l, l])));

const moisture: [string, string][] = [["Arid", "#d9a066"], ["Very Dry", "#e6c27a"], ["Moderately Dry", "#ece3a1"], ["Seasonal Mesic", "#b9d98b"], ["Moist Mesic", "#72bf8a"], ["Moderately Wet", "#3f9aa8"], ["Very Wet", "#2c6c9e"]];
const geology: [string, string][] = [["Lava flows", "#b9aca4"], ["Cinder and spatter", "#c9695a"], ["Pit craters from which little lava issue", "#8e5a78"], ["Breccia filling eroded pit craters", "#a9789a"], ["Tuffaceous sandstone", "#d0b46a"], ["Fossiliferous breccia", "#e0c98f"], ["Consolidated sand", "#eadfa8"], ["Sand and gravel", "#f3e79b"], ["Manmade fill", "#777777"]];

const cahGeneral: [string, string][] = [["Native Wet Forest", "#0b5d3b"], ["Native Wet Shrub", "#3a8f6a"], ["Native Mesic Forest", "#2f8f46"], ["Native Mesic Shrub", "#7fbf6a"], ["Native Dry Forest", "#a3c45a"], ["Native Dry Shrub", "#c9d94a"], ["Alien Wet Forest", "#6b4c9a"], ["Alien Wet Shrub", "#8a6fb5"], ["Alien Wet Grassland", "#ab97cc"], ["Alien Mesic Forest", "#8c5a3c"], ["Alien Mesic Shrub", "#b07d55"], ["Alien Mesic Grassland", "#d2a679"], ["Alien Dry Forest", "#c0683f"], ["Alien Dry Shrub", "#e09a5f"], ["Alien Dry Grassland", "#f0d28c"], ["Agriculture", "#e0559a"], ["Developed", "#6f6f6f"], ["Bare Ground", "#cfc8bd"], ["Water", "#2a7fbf"]];
const cahBiome: [string, string][] = ["Dry Forest", "Dry Shrubland", "Dry Grassland", "Mesic Forest", "Mesic Shrubland", "Mesic Grassland", "Wet Forest", "Wet Shrubland", "Wet Grassland", "Wetland", "Agriculture", "Developed", "Not Vegetated"].map((l) => [l, "#888888"]);
const cahHabitat: [string, string][] = [["Native Dominated", "#1f7a46"], ["Native / Alien Mix", "#d8c46a"], ["Heavily Disturbed", "#b5651d"], ["Bare or <5% Vegetation", "#b9b4ad"]];
const lulc: [code: string, label: string, color: string][] = [["11", "Residential", "#c2607a"], ["12", "Commercial and services", "#d9534f"], ["14", "Transportation / utilities", "#8e6bb0"], ["17", "Other urban or built-up", "#999999"], ["21", "Cropland and pasture", "#e8c56a"], ["24", "Other agricultural land", "#e8a33d"], ["31", "Herbaceous rangeland", "#d9d9a0"], ["32", "Shrub and brush rangeland", "#b0a86a"], ["33", "Mixed rangeland", "#c4bd80"], ["42", "Evergreen forest land", "#2f7a46"]];

export const THEMES: Theme[] = [
  { id: "moisture", layer: "moisture", title: "Moisture zone", dated: "Price et al. 2012", classes: moisture, classOf: same("moisturezone", moisture) },
  { id: "geology", layer: "geology", title: "Geologic unit (rock type)", dated: "USGS 2007 (after Stearns 1940)", classes: geology, classOf: same("rock_type", geology) },
  { id: "slud", layer: "slud", title: "State land use district", dated: "December 2020", classes: [["Conservation", "#7fae7a"], ["Agricultural", "#e8d9a0"], ["Rural", "#d8a95f"], ["Urban", "#c2607a"]], classOf: byMap("ludcode", { C: "Conservation", A: "Agricultural", R: "Rural", U: "Urban" }) },
  { id: "alum1980", blank: "not recorded as pineapple", layer: "alum1980", title: "ALUM commodity", dated: "1978-1980", classes: [["Pineapple", "#e8a33d"]], classOf: byMap("commodity", { P: "Pineapple" }) },
  { id: "pineapple1937", blank: "not recorded as pineapple (layer QA incomplete)", layer: "pineapple1937", title: "Pineapple land", dated: "1937", classes: [["Pineapple 1937", "#c97b2d"]], classOf: () => "Pineapple 1937" },
  { id: "ag2015", blank: "no commercial crop recorded", layer: "ag2015", title: "Agricultural baseline 2015", dated: "imagery 2011-2013", classes: [["Diversified Crop", "#4f9d4a"], ["Flowers / Foliage / Landscape", "#c45fb0"]], classOf: (p) => p.cropcatego ?? null },
  { id: "ag2020", blank: "no commercial crop recorded", layer: "ag2020", title: "Agricultural land use 2020", dated: "imagery 2018-2020", classes: [["Diversified Crop", "#4f9d4a"], ["Flowers / Foliage / Landscape", "#c45fb0"]], classOf: (p) => p.crops_2020 ?? null },
  { id: "lsb", layer: "lsb", title: "Land Study Bureau overall productivity (A best)", dated: "1965-1972", classes: [["A", "#1f7a3a"], ["B", "#67ab4f"], ["C", "#b6d36b"], ["D", "#ead48a"], ["E", "#cdb8a0"]], classOf: (p) => (/^[A-E]$/.test(p.type) ? p.type : null) },
  { id: "alish", layer: "alish", title: "Agricultural lands of importance (ALISH)", dated: "1977", classes: [["Prime", "#2e7d4f"], ["Unique", "#8a5fbf"], ["Other", "#c7b15c"]], classOf: byMap("agtype", { "1": "Prime", "2": "Unique", "3": "Other" }) },
  { id: "vegetation", blank: "not surveyed (unknown)", layer: "vegetation_general", title: "Upland vegetation, general level (surveyed area only)", dated: "survey 1976-1981, published 1989", classes: [["Wet ohia forest (W:Me,nt)", "#1f6b3a"], ["Mesic native-tree forest (M:nt)", "#4f9a55"], ["Dry native shrub, scattered (D:ns)", "#c4b86a"], ["Surveyed, unit unassigned", "#cbbfd8"], ["Not vegetated", "#b5b5b5"]], classOf: byMap("code", { "W:Me,nt(tf-ns)": "Wet ohia forest (W:Me,nt)", "M:nt(ns)": "Mesic native-tree forest (M:nt)", "D:(ns)": "Dry native shrub, scattered (D:ns)", "M:UNASSIGNED UNITS": "Surveyed, unit unassigned", "W:UNASSIGNED UNITS": "Surveyed, unit unassigned", "NOT VEGETATED": "Not vegetated" }) },
  { id: "reserves", blank: "no reserve recorded", layer: "reserves", title: "Reserve / preserve", dated: "March 2026", classes: [["Game management area", "#cfa15a"], ["TNC preserve", "#3c8c5a"], ["Wildlife sanctuary", "#5b8fc0"]], classOf: byMap("type", { gma: "Game management area", tnc: "TNC preserve", ws: "Wildlife sanctuary" }) },
  { id: "cah_general", layer: "cah_landcover", title: "Carbon Assessment land cover, general unit (compiled/modelled map)", dated: "v3 era, latest edits 2014", classes: cahGeneral, classOf: same("general_lc_unit", cahGeneral) },
  { id: "cah_biome", layer: "cah_landcover", title: "Carbon Assessment biome unit", dated: "latest edits 2014", classes: cahBiome, classOf: same("biome_unit", cahBiome) },
  { id: "cah_habitat", layer: "cah_habitat", title: "Carbon Assessment habitat status", dated: "v3.4, September 2014", classes: cahHabitat, classOf: same("description", cahHabitat) },
  { id: "lulc1976", layer: "lulc1976", title: "USGS land use / land cover", dated: "1976", classes: lulc.map(([, l, c]): [string, string] => [l, c]), classOf: byMap("landcover", Object.fromEntries(lulc.map(([k, l]) => [k, l]))) },
];

// NRCS attributes by MUKEY, written by soils.ts. Dominant component only for texture; map-unit aggregate for capability.
const soilRows = new Map<string, Record<string, any>>(
  existsSync(dataPath("soil", "mapunit_table.json")) ? readJson(dataPath("soil", "mapunit_table.json")).table.map((r: any) => [r.mukey, r]) : [],
);
const textureClass = (t: string | undefined) =>
  !t ? "No horizon data" : /stony silty/i.test(t) ? "Very or extremely stony" : /bedrock/i.test(t) ? "Bedrock" : /sand/i.test(t) ? "Sand or sandy loam" : /muck/i.test(t) ? "Muck" : /gravelly clay|^clay$/i.test(t) ? "Clay" : t;
THEMES.push(
  { id: "soil_texture", blank: "outside soil survey", layer: "soils", title: "NRCS surface texture, dominant component", dated: "SSURGO published 2026-10-01", classes: [["Clay", "#8c4a32"], ["Silty clay", "#c47f4e"], ["Silty clay loam", "#e3b779"], ["Clay loam", "#efd9a7"], ["Sand or sandy loam", "#f2e65c"], ["Very or extremely stony", "#8f8f8f"], ["Bedrock", "#4f4a46"], ["Muck", "#3f7f5f"], ["No horizon data", "#d9cfe3"]], classOf: (p) => (soilRows.has(String(p.mukey)) ? textureClass(soilRows.get(String(p.mukey))!.surf_texture) : null) },
  { id: "soil_capability", blank: "outside soil survey", layer: "soils", title: "NRCS non-irrigated land capability class (map unit)", dated: "SSURGO published 2026-10-01", classes: [["3 severe limitations", "#8fbf5a"], ["4 very severe limitations", "#e3d36a"], ["6 generally unsuited to cultivation", "#e0a050"], ["7 unsuited; grazing and similar", "#bf6a3c"], ["8 no commercial plant production", "#7a3f35"], ["Not classified", "#c9c9c9"]], classOf: (p) => { const c = soilRows.get(String(p.mukey))?.mu_capability_nonirrigated; return !soilRows.has(String(p.mukey)) ? null : ({ "3": "3 severe limitations", "4": "4 very severe limitations", "6": "6 generally unsuited to cultivation", "7": "7 unsuited; grazing and similar", "8": "8 no commercial plant production" } as Record<string, string>)[c] ?? "Not classified"; } },
);

export const ELEVATION_BANDS: [label: string, upTo: number, color: string][] = [
  ["0-50 m", 50, "#cfe0b4"], ["50-200 m", 200, "#e4e2ad"], ["200-400 m", 400, "#e6cf8f"], ["400-600 m", 600, "#d4ab72"], ["600-800 m", 800, "#b7875f"], [">800 m", Infinity, "#8f6a55"],
];
export const SLOPE_BANDS: [label: string, upTo: number, color: string][] = [
  ["0-3° (flat)", 3, "#f4f1de"], ["3-8° (gentle)", 8, "#e2d6a0"], ["8-15° (rolling)", 15, "#d9a86c"], ["15-30° (steep)", 30, "#b8684c"], [">30° (cliff)", Infinity, "#6e3b3b"],
];
export const bandOf = (bands: [string, number, string][], v: number) => bands.findIndex(([, hi]) => v < hi);
