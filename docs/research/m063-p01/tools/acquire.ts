// bun acquire.ts [--force] [id ...]   Fetch Lānaʻi subsets into the local data store and write the lock file.
import { DOCUMENTS, LAYERS } from "./sources.ts";
import { pdfPages } from "./lib/pdf.ts";
import { layerInfo, queryAll, STATE_GIS } from "./lib/arcgis.ts";
import { dataPath, download, readJson, save, saveJson, sha256, TOOLS } from "./lib/store.ts";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

const force = process.argv.includes("--force");
const only = process.argv.slice(2).filter((a) => !a.startsWith("--"));
const lockPath = join(TOOLS, "..", "sources.lock.json");
const lock: Record<string, any> = existsSync(lockPath) ? readJson(lockPath) : {};
const today = new Date().toISOString().slice(0, 10);
const strip = (s?: string) => (s ?? "").replace(/<[^>]+>/g, " ").replace(/\s+/g, " ").trim();

// Island envelope from the coastline itself, padded 200 m.
const probe = await queryAll("Terrestrial", 3, [0, 0, 2_000_000, 4_000_000], "isle='Lanai'");
let e = [Infinity, Infinity, -Infinity, -Infinity];
const walk = (c: any): void => {
  if (typeof c[0] === "number") e = [Math.min(e[0]!, c[0]), Math.min(e[1]!, c[1]), Math.max(e[2]!, c[0]), Math.max(e[3]!, c[1])];
  else c.forEach(walk);
};
walk(probe.features[0]!.geometry.coordinates);
const envelope = [e[0]! - 200, e[1]! - 200, e[2]! + 200, e[3]! + 200].map(Math.round);

for (const s of LAYERS) {
  if (only.length && !only.includes(s.id)) continue;
  const rel = `vector/${s.id}.geojson`;
  if (!force && existsSync(dataPath(rel)) && lock[s.id]) continue;
  try {
    const info = await layerInfo(s.service, s.layer);
    const fc = await queryAll(s.service, s.layer, envelope, s.where);
    const text = JSON.stringify(fc);
    save(dataPath(rel), text);
    lock[s.id] = {
      name: info.name, theme: s.theme, role: s.role,
      url: `${STATE_GIS}/${s.service}/MapServer/${s.layer}`, where: s.where ?? "1=1", envelope3750: envelope,
      retrieved: today, features: fc.features.length, bytes: Buffer.byteLength(text), sha256: sha256(text), file: rel,
      attribution: strip(info.copyrightText), description: strip(info.description).slice(0, 1200),
    };
    console.log(s.id.padEnd(20), String(fc.features.length).padStart(5), "features", (Buffer.byteLength(text) / 1024).toFixed(0), "kB");
  } catch (err) {
    console.error(s.id, "FAILED", String(err));
    lock[s.id] = { failed: String(err), retrieved: today };
  }
}

// Elevation: numeric F32 export snapped to the source 10 m grid so no resampling occurs.
if (!only.length || only.includes("dem")) {
  const dem = `${STATE_GIS}/SoH_Imagery/USGS_10m_DEM_Elevation/ImageServer`;
  const info = (await (await fetch(dem + "?f=json")).json()) as any;
  const { xmin, ymin } = info.extent;
  const snap = (v: number, o: number, up: boolean) => o + (up ? Math.ceil : Math.floor)((v - o) / 10) * 10;
  const bb = [snap(envelope[0]!, xmin, false), snap(envelope[1]!, ymin, false), snap(envelope[2]!, xmin, true), snap(envelope[3]!, ymin, true)];
  const width = Math.round((bb[2]! - bb[0]!) / 10), height = Math.round((bb[3]! - bb[1]!) / 10);
  const params = new URLSearchParams({
    bbox: bb.join(","), bboxSR: "3750", imageSR: "3750", size: `${width},${height}`, format: "tiff",
    pixelType: "F32", interpolation: "RSP_NearestNeighbor", f: "image",
  });
  const got = await download(`${dem}/exportImage?${params}`, "raster/usgs10m_lanai.tif", undefined, force);
  lock.dem = {
    name: "USGS 10 m DEM (state image service)", theme: "topography", url: dem, request: got.url, retrieved: got.retrieved,
    bytes: got.bytes, sha256: got.sha256, file: got.rel, width, height, bbox3750: bb, cellSize: 10,
    serviceDescription: strip(info.description), attribution: strip(info.copyrightText),
  };
  console.log("dem", width, "x", height, got.bytes, "bytes");
}
for (const [rel, url] of DOCUMENTS) {
  if (only.length && !only.includes("docs")) break;
  try {
    const got = await download(url, rel, undefined, force);
    lock[rel] = { url, retrieved: got.retrieved, bytes: got.bytes, sha256: got.sha256, file: rel };
    if (rel.endsWith(".pdf")) save(got.path.replace(/pdf$/, "txt"), (await pdfPages(got.path)).map((t, i) => `=== page ${i + 1}\n${t}`).join("\n"));
  } catch (err) {
    console.error(rel, "FAILED", String(err));
    lock[rel] = { url, failed: String(err), retrieved: today };
  }
}
saveJson(lockPath, lock);
