// bun inspect.ts [id ...]   Schema, CRS, coverage and value domains of the local layers and DEM.
import { LAYERS } from "./sources.ts";
import { bboxOf, geomArea, geomLength } from "./lib/geom.ts";
import { dataPath, readJson } from "./lib/store.ts";
import { readGeoTiff } from "./lib/raster.ts";
import { existsSync } from "node:fs";

const only = process.argv.slice(2);
for (const { id } of LAYERS) {
  if (only.length && !only.includes(id)) continue;
  const path = dataPath("vector", `${id}.geojson`);
  if (!existsSync(path)) { console.log(`\n## ${id}: not acquired`); continue; }
  const fc = readJson(path);
  const fs = fc.features as any[];
  console.log(`\n## ${id}: ${fs.length} features, ${[...new Set(fs.map((f) => f.geometry?.type))]}, crs=${fc.crs?.properties?.name ?? "as requested (3750)"}`);
  if (!fs.length) continue;
  console.log("bbox", bboxOf(fs.map((f) => f.geometry)).map(Math.round).join(" "),
    "area km2", (fs.reduce((a, f) => a + geomArea(f.geometry), 0) / 1e6).toFixed(2),
    "length km", (fs.reduce((a, f) => a + geomLength(f.geometry), 0) / 1e3).toFixed(1));
  for (const key of Object.keys(fs[0].properties)) {
    const values = fs.map((f) => f.properties[key]);
    const filled = values.filter((v) => v !== null && v !== "" && v !== " ");
    if (!filled.length) continue;
    const distinct = [...new Set(filled)];
    console.log(`  ${key} [${filled.length}/${fs.length}]`, distinct.length <= 30 || id === "place_names" && key === "feature_class" ? JSON.stringify(distinct) : `${distinct.length} distinct, e.g. ${JSON.stringify(distinct.slice(0, 5))}`);
  }
}
if (!only.length || only.includes("dem")) {
  const d = await readGeoTiff(dataPath("raster", "usgs10m_lanai.tif"));
  let min = Infinity, max = -Infinity, zero = 0, bad = 0;
  for (const v of d.data) { if (!Number.isFinite(v) || v < -1000) bad++; else { if (v === 0) zero++; min = Math.min(min, v); max = Math.max(max, v); } }
  console.log(`\n## dem ${d.width}x${d.height} cell ${d.cell}x${d.cellY} origin ${d.west},${d.north}`, "geoKeys", JSON.stringify(d.geoKeys), "noData", d.noData,
    "min", min, "max", max, "zeroCells", zero, "invalid", bad);
}
