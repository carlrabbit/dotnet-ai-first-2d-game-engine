import { fromArrayBuffer } from "geotiff";
import { readFileSync } from "node:fs";

/** North-up grid in EPSG:3750; row 0 is the northern edge. */
export type Grid = { width: number; height: number; cell: number; west: number; north: number };
export type Raster = Grid & { data: Float32Array };

export async function readGeoTiff(path: string) {
  const b = readFileSync(path);
  const tif = await fromArrayBuffer(b.buffer.slice(b.byteOffset, b.byteOffset + b.byteLength) as ArrayBuffer);
  const img = await tif.getImage();
  const [bands] = [(await img.readRasters()) as any];
  const [west, north] = img.getOrigin();
  const [rx, ry] = img.getResolution();
  return {
    width: img.getWidth(), height: img.getHeight(), cell: rx!, cellY: ry!, west: west!, north: north!,
    data: Float32Array.from(bands[0]), geoKeys: img.getGeoKeys(), noData: img.getGDALNoData(),
  };
}
export const cellCentre = (g: Grid, col: number, row: number) => [g.west + (col + 0.5) * g.cell, g.north - (row + 0.5) * g.cell];
export const cellAt = (g: Grid, e: number, n: number) => {
  const col = Math.floor((e - g.west) / g.cell), row = Math.floor((g.north - n) / g.cell);
  return col < 0 || row < 0 || col >= g.width || row >= g.height ? -1 : row * g.width + col;
};
