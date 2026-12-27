// Co-registered analysis grid: every layer on the native DEM grid, so they can be tabulated against each other.
import { readGeoTiff, type Grid } from "./raster.ts";
import { fill } from "./rasterize.ts";
import { dataPath, readJson } from "./store.ts";
import { THEMES, type Theme } from "../themes.ts";

export type Stack = Grid & {
  elevation: Float32Array; slope: Float32Array; land: Uint8Array;
  /** 0 = not mapped by that source; otherwise 1-based index into theme.classes. */
  themes: Record<string, Uint8Array>;
};
export const features = (id: string): any[] => readJson(dataPath("vector", `${id}.geojson`)).features;

export async function loadStack(): Promise<Stack> {
  const dem = await readGeoTiff(dataPath("raster", "usgs10m_lanai.tif"));
  const { width: w, height: h, cell, west, north, data: elevation } = dem;
  const grid: Grid = { width: w, height: h, cell, west, north };
  const land = new Uint8Array(w * h);
  for (const f of features("coastline")) fill(grid, f.geometry, (i) => (land[i] = 1));
  const slope = new Float32Array(w * h);
  for (let r = 1; r < h - 1; r++)
    for (let c = 1; c < w - 1; c++) {
      const i = r * w + c;
      if (!land[i]) continue;
      // Horn 3x3; sea cells are 0 m in the source, which is the right neighbour value at a sea cliff.
      const z = (dr: number, dc: number) => elevation[i + dr * w + dc]!;
      const dx = (z(-1, 1) + 2 * z(0, 1) + z(1, 1) - z(-1, -1) - 2 * z(0, -1) - z(1, -1)) / (8 * cell);
      const dy = (z(-1, -1) + 2 * z(-1, 0) + z(-1, 1) - z(1, -1) - 2 * z(1, 0) - z(1, 1)) / (8 * cell);
      slope[i] = (Math.atan(Math.hypot(dx, dy)) * 180) / Math.PI;
    }
  const themes: Record<string, Uint8Array> = {};
  for (const t of THEMES) themes[t.id] = paintTheme(grid, t, land);
  return { ...grid, elevation, slope, land, themes };
}

export function paintTheme(grid: Grid, theme: Theme, land: Uint8Array) {
  const out = new Uint8Array(grid.width * grid.height);
  const index = new Map(theme.classes.map(([label], i) => [label, i + 1]));
  for (const f of features(theme.layer)) {
    const label = theme.classOf(f.properties);
    if (label === null) continue;
    const k = index.get(label);
    if (!k) throw new Error(`${theme.id}: class "${label}" missing from themes.ts`);
    fill(grid, f.geometry, (i) => land[i] && (out[i] = k));
  }
  return out;
}
