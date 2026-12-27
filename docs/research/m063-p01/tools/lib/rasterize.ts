// Even-odd scanline fill of polygons onto a grid (cell-centre rule). Enables area tables and cross-tabs
// across any two layers without polygon boolean operations.
import type { Grid } from "./raster.ts";
import { polygonsOf } from "./geom.ts";

export function fill(grid: Grid, geometry: any, paint: (index: number) => void) {
  for (const poly of polygonsOf(geometry)) {
    let lo = Infinity, hi = -Infinity;
    for (const p of poly[0]!) { lo = Math.min(lo, p[1]!); hi = Math.max(hi, p[1]!); }
    const r0 = Math.max(0, Math.floor((grid.north - hi) / grid.cell)), r1 = Math.min(grid.height - 1, Math.ceil((grid.north - lo) / grid.cell));
    for (let row = r0; row <= r1; row++) {
      const y = grid.north - (row + 0.5) * grid.cell, xs: number[] = [];
      for (const ring of poly)
        for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
          const [ax, ay] = ring[i] as [number, number], [bx, by] = ring[j] as [number, number];
          if (ay > y !== by > y) xs.push(ax + ((y - ay) / (by - ay)) * (bx - ax));
        }
      xs.sort((a, b) => a - b);
      for (let k = 0; k + 1 < xs.length; k += 2) {
        const c0 = Math.max(0, Math.ceil((xs[k]! - grid.west) / grid.cell - 0.5));
        const c1 = Math.min(grid.width - 1, Math.floor((xs[k + 1]! - grid.west) / grid.cell - 0.5));
        for (let col = c0; col <= c1; col++) paint(row * grid.width + col);
      }
    }
  }
}
