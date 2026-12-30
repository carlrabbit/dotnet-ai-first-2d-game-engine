/**
 * The reference atlas: immutable observed and compiled sources, restored outside Git. Every read states
 * which layer it came from and what that layer can and cannot say. Nothing is written here.
 */
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fromArrayBuffer } from "geotiff";
import { fromProjected, toProjected, type AtlasPoint } from "./frame.ts";
import { sha256 } from "./random.ts";
import type { Sample } from "./grid.ts";
import type { LayerDeclaration } from "../declarations/reference.ts";

export type ManifestEntry = { path: string; bytes: number; sha256: string; edition?: string; retrieved?: string; attribution?: string; restriction?: string; url?: string };

/** Checks a restored copy against the committed archive manifest. Returns the files that differ. */
export function verifyRestore(data: string, manifest: string): { checked: number; bytes: number; bad: string[] } {
  const files: ManifestEntry[] = JSON.parse(readFileSync(manifest, "utf8").replace(/^\uFEFF/, "")).files;
  const bad: string[] = [];
  let checked = 0, bytes = 0;
  for (const file of files) {
    if (!file.path.startsWith("data/")) continue;
    const path = join(data, file.path.slice(5));
    checked++;
    if (!existsSync(path) || sha256(readFileSync(path)) !== file.sha256) bad.push(file.path);
    else bytes += file.bytes;
  }
  return { checked, bytes, bad };
}

export type Feature = { readonly properties: Record<string, any>; readonly lines: AtlasPoint[][]; readonly polygons: AtlasPoint[][][]; readonly points: AtlasPoint[]; readonly box: [number, number, number, number] };

export type Window = { readonly west: number; readonly south: number; readonly east: number; readonly north: number };

type Dem = { width: number; height: number; west: number; north: number; cell: number; data: Float32Array };

export class Atlas {
  private readonly vectors = new Map<string, Feature[]>();
  private dem?: Dem;

  private constructor(readonly data: string, readonly layers: ReadonlyMap<string, LayerDeclaration>) {}

  static open(data: string, layers: readonly LayerDeclaration[]): Atlas {
    for (const layer of layers) if (!existsSync(join(data, layer.file))) throw new Error(`atlas layer '${layer.id}' is missing: ${join(data, layer.file)}`);
    return new Atlas(data, new Map(layers.map((l) => [l.id, l])));
  }

  layer(id: string): LayerDeclaration {
    const found = this.layers.get(id);
    if (!found) throw new Error(`unknown atlas layer '${id}'`);
    return found;
  }

  features(id: string, within?: Window): Feature[] {
    let all = this.vectors.get(id);
    if (!all) {
      const json = JSON.parse(readFileSync(join(this.data, this.layer(id).file), "utf8"));
      const point = (c: number[]) => fromProjected(c[0]!, c[1]!);
      all = json.features.filter((f: any) => f.geometry).map((f: any): Feature => {
        const { type, coordinates: c } = f.geometry;
        const lines = type === "LineString" ? [c.map(point)] : type === "MultiLineString" ? c.map((l: any) => l.map(point)) : [];
        const polygons = type === "Polygon" ? [c.map((r: any) => r.map(point))] : type === "MultiPolygon" ? c.map((p: any) => p.map((r: any) => r.map(point))) : [];
        const points = type === "Point" ? [point(c)] : type === "MultiPoint" ? c.map(point) : [];
        const box: Feature["box"] = [Infinity, Infinity, -Infinity, -Infinity];
        for (const p of [...lines.flat(), ...polygons.flat(2), ...points] as AtlasPoint[]) {
          box[0] = Math.min(box[0], p.east); box[1] = Math.min(box[1], p.north);
          box[2] = Math.max(box[2], p.east); box[3] = Math.max(box[3], p.north);
        }
        return { properties: f.properties, lines, polygons, points, box };
      });
      this.vectors.set(id, all!);
    }
    return within ? all!.filter((f) => f.box[0] <= within.east && f.box[2] >= within.west && f.box[1] <= within.north && f.box[3] >= within.south) : all!;
  }

  /** The polygon feature of a layer covering a point; undefined where the layer says nothing. */
  featureAt(id: string, p: AtlasPoint): Feature | undefined {
    const inside = (ring: AtlasPoint[]) => {
      let hit = false;
      for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
        const a = ring[i]!, b = ring[j]!;
        if (a.north > p.north !== b.north > p.north && p.east < ((b.east - a.east) * (p.north - a.north)) / (b.north - a.north) + a.east) hit = !hit;
      }
      return hit;
    };
    return this.features(id, { west: p.east, east: p.east, south: p.north, north: p.north })
      .find((f) => f.polygons.some((poly) => inside(poly[0]!) && !poly.slice(1).some(inside)));
  }

  async loadElevation(): Promise<this> {
    const bytes = readFileSync(join(this.data, this.layer("dem").file));
    const tiff = await fromArrayBuffer(bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength) as ArrayBuffer);
    const image = await tiff.getImage();
    const raster = (await image.readRasters()) as any;
    const [west, north] = image.getOrigin() as [number, number];
    this.dem = { width: image.getWidth(), height: image.getHeight(), west, north, cell: image.getResolution()[0]!, data: Float32Array.from(raster[0]) };
    return this;
  }

  /**
   * Elevation in metres (vertical datum unknown). "absent" is sea outside the coastline; "measured" is a
   * source cell centre, "interpolated" bilinear between four of them.
   */
  elevation(p: AtlasPoint): Sample {
    const dem = this.dem;
    if (!dem) throw new Error("loadElevation() first");
    if (!this.featureAt("coastline", p)) return { kind: "absent" };
    const [e, n] = toProjected(p);
    const x = (e - dem.west) / dem.cell - 0.5, y = (dem.north - n) / dem.cell - 0.5;
    const c = Math.floor(x), r = Math.floor(y), fx = x - c, fy = y - r;
    if (c < 0 || r < 0 || c + 1 >= dem.width || r + 1 >= dem.height) return { kind: "unknown" };
    const v = (dc: number, dr: number) => dem.data[(r + dr) * dem.width + c + dc]!;
    const value = (v(0, 0) * (1 - fx) + v(1, 0) * fx) * (1 - fy) + (v(0, 1) * (1 - fx) + v(1, 1) * fx) * fy;
    return { kind: Math.abs(fx) < 1e-6 && Math.abs(fy) < 1e-6 ? "measured" : "interpolated", value };
  }
}
