/** Controlled inputs written on demand: tiny schema 3 packages and an in memory style catalog. No private data. */
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, relative, sep } from "node:path";
import { hv05, openCatalog, type Entry, type Profile } from "../src/catalog.ts";
import { encodePng } from "../src/png.ts";
import { sha256 } from "../src/random.ts";

export const scratch = () => mkdtempSync(join(tmpdir(), "geography-"));

export type Box = { min: [number, number, number]; max: [number, number, number] };

/** ref, role, position, then optionally an orientation and a face polygon. */
export type RegionSpec = [string, string, [number, number, number], ([number, number, number, number])?, [number, number, number][]?];

/** A support face covers the box in plan unless vertices are given; a frame is a point. */
const facts = (box: Box, [, role, position, orientation = [0, 0, 0, 1], vertices]: RegionSpec) => ({
  position, orientation,
  vertices: vertices ?? (role === "support_face"
    ? [[box.min[0], position[1], box.max[2]], [box.max[0], position[1], box.max[2]], [box.max[0], position[1], box.min[2]], [box.min[0], position[1], box.min[2]]]
    : []),
});

/** Writes a package of one component with a full ground map "solid", and returns its revision. */
export function writePackage(root: string, id: string, box: Box, options: { profile?: Partial<Profile>; regions?: RegionSpec[]; note?: string } = {}): string {
  const directory = join(root, id), profile = { ...hv05, ...options.profile }, cell = 0.5;
  const width = Math.round((box.max[0] - box.min[0]) / cell), height = Math.round((box.max[2] - box.min[2]) / cell);
  const manifest = {
    schemaVersion: 3, note: options.note ?? "",
    profile: { pixelsPerUnit: profile.pixelsPerUnit, elevationDegrees: profile.elevationDegrees, depthMin: profile.depthMin, depthMax: profile.depthMax, lightingSpace: "world" },
    directions: [{ azimuthDegrees: profile.azimuthDegrees }],
    regions: (options.regions ?? []).map(([ref, role]) => ({ id: `r:${ref}`, role })),
    spatial: {
      samples: [{ timeIndex: 0, orientationIndex: 0, components: [{ componentId: "c", bounds: box }], regions: (options.regions ?? []).map((r) => ({ regionId: `r:${r[0]}`, ...facts(box, r) })) }],
      maps: [{ name: "solid", componentIds: ["c"], cellSizeMeters: cell, entries: [{ timeIndex: 0, orientationIndex: 0, offset: [Math.round(box.min[0] / cell), Math.round(box.min[2] / cell)], width, height, path: "solid.png" }] }],
    },
  };
  const files: Record<string, Uint8Array> = {
    "manifest.json": Buffer.from(JSON.stringify(manifest)),
    "solid.png": encodePng(width, height, new Uint8Array(width * height * 4).fill(255)),
  };
  for (const [name, data] of Object.entries(files)) {
    mkdirSync(dirname(join(directory, name)), { recursive: true });
    writeFileSync(join(directory, name), data);
  }
  const receipt = Object.entries(files).map(([name, data]) => `${sha256(data)}  ${name}\n`).sort().join("");
  writeFileSync(join(directory, "SHA256SUMS"), receipt);
  return sha256(receipt);
}

export function tileCatalog(root = scratch()) {
  const entries: Entry[] = [
    { id: "tile", revision: writePackage(root, "tile", { min: [-1, 0, -1], max: [1, 0.1, 1] }, { regions: [["top", "support_face", [0, 0.1, 0]]] }), tags: ["ground"] },
    { id: "wall", revision: writePackage(root, "wall", { min: [-1, 0, -0.5], max: [1, 1, 0.5] }, { regions: [["start", "attachment_frame", [-1, 0, 0]], ["end", "attachment_frame", [1, 0, 0]]] }), tags: ["wall"], joins: { family: "wall", west: "start", east: "end" } },
  ];
  return { root, entries, catalog: openCatalog(root, hv05, entries) };
}

export const tree = (root: string): Record<string, string> =>
  Object.fromEntries((readdirSync(root, { recursive: true, withFileTypes: true }))
    .filter((e) => e.isFile())
    .map((e) => { const path = join(e.parentPath, e.name); return [relative(root, path).split(sep).join("/"), sha256(readFileSync(path))] as const; })
    .sort(([a], [b]) => (a < b ? -1 : 1)));

export { join, tmpdir };
