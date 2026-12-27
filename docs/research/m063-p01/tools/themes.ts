// The single place where source attributes become map classes. Labels follow the service renderers / metadata.
export type Theme = { id: string; layer: string; title: string; dated: string; classes: [label: string, color: string][]; classOf: (p: Record<string, any>) => string | null };

const byMap = (field: string, map: Record<string, string>) => (p: Record<string, any>) => map[String(p[field])] ?? null;
const same = (field: string, labels: [string, string][]) => byMap(field, Object.fromEntries(labels.map(([l]) => [l, l])));

const moisture: [string, string][] = [["Arid", "#d9a066"], ["Very Dry", "#e6c27a"], ["Moderately Dry", "#ece3a1"], ["Seasonal Mesic", "#b9d98b"], ["Moist Mesic", "#72bf8a"], ["Moderately Wet", "#3f9aa8"], ["Very Wet", "#2c6c9e"]];
const geology: [string, string][] = [["Lava flows", "#b9aca4"], ["Cinder and spatter", "#c9695a"], ["Pit craters from which little lava issue", "#8e5a78"], ["Breccia filling eroded pit craters", "#a9789a"], ["Tuffaceous sandstone", "#d0b46a"], ["Fossiliferous breccia", "#e0c98f"], ["Consolidated sand", "#eadfa8"], ["Sand and gravel", "#f3e79b"], ["Manmade fill", "#777777"]];

export const THEMES: Theme[] = [
  { id: "moisture", layer: "moisture", title: "Moisture zone", dated: "Price et al. 2012", classes: moisture, classOf: same("moisturezone", moisture) },
  { id: "geology", layer: "geology", title: "Geologic unit (rock type)", dated: "USGS 2007 (after Stearns 1940)", classes: geology, classOf: same("rock_type", geology) },
  { id: "slud", layer: "slud", title: "State land use district", dated: "December 2020", classes: [["Conservation", "#7fae7a"], ["Agricultural", "#e8d9a0"], ["Rural", "#d8a95f"], ["Urban", "#c2607a"]], classOf: byMap("ludcode", { C: "Conservation", A: "Agricultural", R: "Rural", U: "Urban" }) },
  { id: "alum1980", layer: "alum1980", title: "ALUM commodity", dated: "1978-1980", classes: [["Pineapple", "#e8a33d"]], classOf: byMap("commodity", { P: "Pineapple" }) },
  { id: "pineapple1937", layer: "pineapple1937", title: "Pineapple land", dated: "1937", classes: [["Pineapple 1937", "#c97b2d"]], classOf: () => "Pineapple 1937" },
  { id: "ag2015", layer: "ag2015", title: "Agricultural baseline 2015", dated: "imagery 2011-2013", classes: [["Diversified Crop", "#4f9d4a"], ["Flowers / Foliage / Landscape", "#c45fb0"]], classOf: (p) => p.cropcatego ?? null },
  { id: "ag2020", layer: "ag2020", title: "Agricultural land use 2020", dated: "imagery 2018-2020", classes: [["Diversified Crop", "#4f9d4a"], ["Flowers / Foliage / Landscape", "#c45fb0"]], classOf: (p) => p.crops_2020 ?? null },
  { id: "lsb", layer: "lsb", title: "Land Study Bureau overall productivity (A best)", dated: "1965-1972", classes: [["A", "#1f7a3a"], ["B", "#67ab4f"], ["C", "#b6d36b"], ["D", "#ead48a"], ["E", "#cdb8a0"]], classOf: (p) => (/^[A-E]$/.test(p.type) ? p.type : null) },
  { id: "alish", layer: "alish", title: "Agricultural lands of importance (ALISH)", dated: "1977", classes: [["Prime", "#2e7d4f"], ["Unique", "#8a5fbf"], ["Other", "#c7b15c"]], classOf: byMap("agtype", { "1": "Prime", "2": "Unique", "3": "Other" }) },
  { id: "vegetation", layer: "vegetation_general", title: "Upland vegetation, general level (surveyed area only)", dated: "survey 1976-1981, published 1989", classes: [["Wet ohia forest (W:Me,nt)", "#1f6b3a"], ["Mesic native-tree forest (M:nt)", "#4f9a55"], ["Dry native shrub, scattered (D:ns)", "#c4b86a"], ["Surveyed, unit unassigned", "#cbbfd8"], ["Not vegetated", "#b5b5b5"]], classOf: byMap("code", { "W:Me,nt(tf-ns)": "Wet ohia forest (W:Me,nt)", "M:nt(ns)": "Mesic native-tree forest (M:nt)", "D:(ns)": "Dry native shrub, scattered (D:ns)", "M:UNASSIGNED UNITS": "Surveyed, unit unassigned", "W:UNASSIGNED UNITS": "Surveyed, unit unassigned", "NOT VEGETATED": "Not vegetated" }) },
  { id: "reserves", layer: "reserves", title: "Reserve / preserve", dated: "March 2026", classes: [["Game management area", "#cfa15a"], ["TNC preserve", "#3c8c5a"], ["Wildlife sanctuary", "#5b8fc0"]], classOf: byMap("type", { gma: "Game management area", tnc: "TNC preserve", ws: "Wildlife sanctuary" }) },
];

export const ELEVATION_BANDS: [label: string, upTo: number, color: string][] = [
  ["0-50 m", 50, "#cfe0b4"], ["50-200 m", 200, "#e4e2ad"], ["200-400 m", 400, "#e6cf8f"], ["400-600 m", 600, "#d4ab72"], ["600-800 m", 800, "#b7875f"], [">800 m", Infinity, "#8f6a55"],
];
export const SLOPE_BANDS: [label: string, upTo: number, color: string][] = [
  ["0-3° (flat)", 3, "#f4f1de"], ["3-8° (gentle)", 8, "#e2d6a0"], ["8-15° (rolling)", 15, "#d9a86c"], ["15-30° (steep)", 30, "#b8684c"], [">30° (cliff)", Infinity, "#6e3b3b"],
];
export const bandOf = (bands: [string, number, string][], v: number) => bands.findIndex(([, hi]) => v < hi);
