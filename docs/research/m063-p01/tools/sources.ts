// Declarative registry of everything acquired from the state GIS. Other sources are listed in acquire.ts.
export type LayerSource = { id: string; theme: string; service: string; layer: number; where?: string; role: string };

export const LAYERS: LayerSource[] = [
  { id: "coastline", theme: "base", service: "Terrestrial", layer: 3, where: "isle='Lanai'", role: "island outline / clip mask" },
  { id: "contours100ft", theme: "topography", service: "Elevation", layer: 4, role: "independent elevation cross-check" },
  { id: "geology", theme: "topography", service: "Terrestrial", layer: 28, role: "geologic units (USGS 2007)" },
  { id: "place_names", theme: "names", service: "HistoricCultural", layer: 2, role: "GNIS names" },
  { id: "ahupuaa", theme: "names", service: "HistoricCultural", layer: 1, role: "historic land divisions" },

  { id: "roads", theme: "infrastructure", service: "Transportation", layer: 5, role: "county road centerlines" },
  { id: "trails", theme: "infrastructure", service: "Terrestrial", layer: 34, role: "Na Ala Hele trails" },
  { id: "harbors_commercial", theme: "infrastructure", service: "Infrastructure", layer: 1, role: "commercial harbor" },
  { id: "harbors_small", theme: "infrastructure", service: "Infrastructure", layer: 2, role: "small boat harbor" },
  { id: "airports", theme: "infrastructure", service: "Infrastructure", layer: 13, role: "airport" },
  { id: "schools", theme: "infrastructure", service: "Infrastructure", layer: 7, role: "public school" },
  { id: "hospitals", theme: "infrastructure", service: "Infrastructure", layer: 5, role: "hospital" },
  { id: "doh_buildings", theme: "infrastructure", service: "Infrastructure", layer: 3, role: "health department buildings" },
  { id: "wastewater", theme: "infrastructure", service: "Infrastructure", layer: 29, role: "wastewater treatment plants" },
  { id: "golf", theme: "infrastructure", service: "Infrastructure", layer: 14, role: "golf courses" },
  { id: "police", theme: "infrastructure", service: "EmergMgmtPubSafety", layer: 5, role: "police" },
  { id: "fire", theme: "infrastructure", service: "EmergMgmtPubSafety", layer: 7, role: "fire station" },
  { id: "hotels", theme: "economy", service: "BusinessEconomy", layer: 2, role: "hotels" },
  { id: "cdp", theme: "economy", service: "Census", layer: 28, role: "2020 census designated places" },

  { id: "slud", theme: "landuse", service: "ParcelsZoning", layer: 20, role: "state land use districts" },
  { id: "zoning", theme: "landuse", service: "ParcelsZoning", layer: 33, role: "county zoning" },
  { id: "reserves", theme: "landuse", service: "Terrestrial", layer: 1, role: "reserves and preserves" },

  { id: "soils", theme: "soils", service: "Terrestrial", layer: 42, role: "NRCS soil map units (mukey)" },
  { id: "alum1980", theme: "agriculture", service: "LandUseLandCover", layer: 5, role: "ALUM 1978-1980 commodities" },
  { id: "ag2015", theme: "agriculture", service: "LandUseLandCover", layer: 4, role: "2015 agricultural baseline" },
  { id: "ag2020", theme: "agriculture", service: "LandUseLandCover", layer: 19, role: "2020 agricultural land use" },
  { id: "pineapple1937", theme: "agriculture", service: "LandUseLandCover", layer: 22, role: "pineapple lands 1937" },
  { id: "alish", theme: "agriculture", service: "LandUseLandCover", layer: 2, role: "agricultural lands of importance (ALISH)" },

  { id: "lsb", theme: "agriculture", service: "LandUseLandCover", layer: 3, role: "Land Study Bureau productivity ratings 1965-1972" },
  { id: "lesa", theme: "agriculture", service: "LandUseLandCover", layer: 1, role: "LESA important agricultural lands 1986" },

  { id: "vegetation_general", theme: "vegetation", service: "LandUseLandCover", layer: 9, role: "Jacobi 1989 upland vegetation, general" },
  { id: "vegetation_medium", theme: "vegetation", service: "LandUseLandCover", layer: 10, role: "Jacobi 1989 upland vegetation, medium" },
  { id: "cah_landcover", theme: "vegetation", service: "LandUseLandCover", layer: 16, role: "Carbon Assessment of Hawaii land cover (modelled/compiled, island-wide)" },
  { id: "cah_habitat", theme: "vegetation", service: "LandUseLandCover", layer: 17, role: "Carbon Assessment of Hawaii habitat status" },
  { id: "lulc1976", theme: "landuse", service: "LandUseLandCover", layer: 11, role: "USGS GIRAS land use / land cover 1976" },
  { id: "moisture", theme: "climate", service: "LandUseLandCover", layer: 6, role: "moisture zones" },
  { id: "rain_isohyets", theme: "climate", service: "Climate", layer: 13, role: "mean annual rainfall isohyets (in)" },
  { id: "rain_gauges", theme: "climate", service: "Climate", layer: 27, role: "rain gauges" },
  { id: "streams", theme: "water", service: "FreshWater", layer: 1, role: "DAR streams" },
  { id: "nhd_flowlines", theme: "water", service: "FreshWater", layer: 10, role: "NHD flowlines" },
  { id: "nhd_waterbodies", theme: "water", service: "FreshWater", layer: 19, role: "NHD waterbodies" },
  { id: "nhd_points", theme: "water", service: "FreshWater", layer: 9, role: "NHD points (wells, springs, tanks)" },
  { id: "aquifers", theme: "water", service: "FreshWater", layer: 3, role: "DLNR aquifers" },
  { id: "watersheds", theme: "water", service: "FreshWater", layer: 8, role: "surface water hydrologic units" },
  { id: "wetlands", theme: "water", service: "Terrestrial", layer: 39, role: "wetlands" },
];

// Non-GIS documents: [local path, URL]. PDFs also get a .txt extraction. Chart images are read by eye (no OCR).
const META = "https://files.hawaii.gov/dbedt/op/gis/data";
const MEDB = "https://www.medb.org/wp-content/uploads";
export const DOCUMENTS: [string, string][] = [
  ...["alum", "aglanduse_2020", "coastline", "cntrs100", "pineapple_historical", "veg", "soils"].map((n): [string, string] => [`docs/metadata/${n}.pdf`, `${META}/${n}.pdf`]),
  ["docs/economy/medb_lanai.html", "https://www.medb.org/maui-sectors/lanai/"],
  ["docs/economy/ceds_2022.pdf", `${MEDB}/Documents/CEDS_Report_2022_Maui_County_Final.pdf`],
  ...["population", "employment-by-industry", "annual-visitor-arrivals", "average-civilian-workforce", "home-sales"].map((n): [string, string] => [`docs/economy/Lanai-${n}.png`, `${MEDB}/2025/01/Lanai-${n}.png`]),
];
