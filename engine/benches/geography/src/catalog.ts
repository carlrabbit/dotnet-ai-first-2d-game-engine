/**
 * Produced schema 3 packages as the game catalog sees them. Physical facts (bounds, regions, ground
 * maps) are read from each package; the catalog declares only identity, revision, tags and interfaces.
 */
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative, sep } from "node:path";
import { sha256 } from "./random.ts";
import { decodePng } from "./png.ts";

export type Vec3 = readonly [number, number, number];
export type Bounds = { readonly min: Vec3; readonly max: Vec3 };
export type Quaternion = readonly [number, number, number, number];
/** An evaluated region: a frame's orientation, or a face's polygon, in package local metres. */
export type Region = { readonly ref: string; readonly role: string; readonly position: Vec3; readonly orientation: Quaternion; readonly vertices: readonly Vec3[]; readonly bounds: Bounds };

export const identity: Quaternion = [0, 0, 0, 1];

/** Whether two quaternions are the same rotation; q and -q are. */
export const sameOrientation = (a: Quaternion, b: Quaternion) =>
  Math.abs(Math.abs(a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3]) - 1) < 1e-6;
export type GroundMap = { readonly name: string; readonly cell: number; readonly offset: readonly [number, number]; readonly width: number; readonly height: number; readonly path: string | null; readonly minY: number; readonly maxY: number };

export type Profile = { readonly name: string; readonly pixelsPerUnit: number; readonly elevationDegrees: number; readonly azimuthDegrees: number; readonly depthMin: number; readonly depthMax: number };

/** The accepted M063 game profile. */
export const hv05: Profile = {
  name: "hv05",
  pixelsPerUnit: 22 * Math.SQRT2,
  elevationDegrees: (Math.asin(7 / 11) * 180) / Math.PI,
  azimuthDegrees: 315,
  depthMin: -16,
  depthMax: 16,
};

/** What a package says about itself. */
export type Package = {
  readonly id: string;
  readonly directory: string;
  /** SHA-256 of the SHA256SUMS receipt: the revision. */
  readonly revision: string;
  /** Receipt entries, path to digest. */
  readonly files: ReadonlyMap<string, string>;
  readonly profile: { pixelsPerUnit: number; elevationDegrees: number; depthMin: number; depthMax: number; lightingSpace: string };
  readonly directions: readonly number[];
  readonly bounds: Bounds;
  readonly regions: ReadonlyMap<string, Region>;
  readonly maps: ReadonlyMap<string, GroundMap>;
  readonly bytes: number;
};

const walk = (root: string, at = root): string[] =>
  readdirSync(at, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? walk(root, join(at, e.name)) : [relative(root, join(at, e.name)).split(sep).join("/")]);

/** A relative forward slash path that cannot leave its root. */
export function confined(path: string): string {
  if (!path || /^[\/]|[\\:\0]/.test(path) || path.split("/").some((p) => p === "" || p === "." || p === ".."))
    throw new Error(`unsafe path '${path}'`);
  return path;
}

/** Verifies the receipt: every other file listed, none missing, changed or extra. */
export function verifyReceipt(directory: string): { revision: string; files: Map<string, string>; bytes: number } {
  const receipt = readFileSync(join(directory, "SHA256SUMS"));
  const files = new Map<string, string>();
  for (const line of receipt.toString("utf8").split("\n").filter(Boolean)) {
    const match = /^([0-9a-f]{64})  (.+?)\r?$/.exec(line);
    if (!match) throw new Error(`${directory}: malformed receipt line '${line}'`);
    files.set(confined(match[2]!), match[1]!);
  }
  const present = walk(directory).filter((f) => f !== "SHA256SUMS");
  const extra = present.filter((f) => !files.has(f)), missing = [...files.keys()].filter((f) => !present.includes(f));
  if (extra.length || missing.length) throw new Error(`${directory}: files differ from the receipt (extra ${extra}, missing ${missing})`);
  let bytes = receipt.length;
  for (const [path, digest] of files) {
    const data = readFileSync(join(directory, path));
    if (sha256(data) !== digest) throw new Error(`${directory}: '${path}' does not match the receipt`);
    bytes += data.length;
  }
  return { revision: sha256(receipt), files, bytes };
}

export function readPackage(directory: string, id: string): Package {
  if (!existsSync(directory) || !statSync(directory).isDirectory()) throw new Error(`package '${id}' is missing: ${directory}`);
  const receipt = verifyReceipt(directory);
  const m = JSON.parse(readFileSync(join(directory, "manifest.json"), "utf8"));
  if (m.schemaVersion !== 3) throw new Error(`${id}: only schema 3 is supported`);
  const sample = m.spatial.samples.find((s: any) => s.timeIndex === 0 && s.orientationIndex === 0);
  if (!sample) throw new Error(`${id}: no neutral spatial sample`);
  const boxes = sample.components.map((c: any) => c.bounds).filter(Boolean);
  const pick = (of: "min" | "max") => [0, 1, 2].map((a) => Math[of](...boxes.map((b: any) => b[of][a]))) as unknown as Vec3;
  const roles = new Map<string, string>(m.regions.map((r: any) => [r.id, r.role]));
  const regions = new Map<string, Region>();
  for (const r of sample.regions ?? []) {
    const ref = String(r.regionId).slice(String(r.regionId).indexOf(":") + 1);
    if (!Array.isArray(r.orientation) || r.orientation.length !== 4) throw new Error(`${id}: region '${ref}' states no orientation`);
    regions.set(ref, { ref, role: roles.get(r.regionId) ?? "", position: r.position, orientation: r.orientation, vertices: r.vertices ?? [], bounds: r.bounds ?? { min: r.position, max: r.position } });
  }
  const maps = new Map<string, GroundMap>();
  for (const map of m.spatial.maps) {
    const e = map.entries.find((x: any) => x.timeIndex === 0 && x.orientationIndex === 0);
    if (!e) continue;
    // The height range of a map is that of the evaluated components it projects.
    const parts = sample.components.filter((c: any) => map.componentIds.includes(c.componentId) && c.bounds);
    const minY = Math.min(...parts.map((c: any) => c.bounds.min[1])), maxY = Math.max(...parts.map((c: any) => c.bounds.max[1]));
    maps.set(map.name, { name: map.name, cell: map.cellSizeMeters, offset: e.offset, width: e.width, height: e.height, path: e.path, minY, maxY });
  }
  return {
    id, directory, revision: receipt.revision, files: receipt.files, bytes: receipt.bytes,
    profile: m.profile, directions: m.directions.map((d: any) => d.azimuthDegrees),
    bounds: { min: pick("min"), max: pick("max") }, regions, maps,
  };
}

/** Why a package does not belong to a profile; empty when it does. */
export function profileProblems(pack: Package, profile: Profile): string[] {
  const p = pack.profile, out: string[] = [];
  if (Math.abs(p.pixelsPerUnit - profile.pixelsPerUnit) > 1e-9) out.push(`scale ${p.pixelsPerUnit}, needs ${profile.pixelsPerUnit}`);
  if (Math.abs(p.elevationDegrees - profile.elevationDegrees) > 1e-9) out.push(`elevation ${p.elevationDegrees}, needs ${profile.elevationDegrees}`);
  if (p.depthMin !== profile.depthMin || p.depthMax !== profile.depthMax) out.push("depth range differs");
  if (p.lightingSpace !== "world") out.push(`lighting space ${p.lightingSpace}`);
  if (!pack.directions.includes(profile.azimuthDegrees)) out.push(`no view at azimuth ${profile.azimuthDegrees}`);
  return out;
}

export type Mask = { cell: number; offset: readonly [number, number]; width: number; height: number; set: Uint8Array };

export function groundMask(pack: Package, name: string): Mask {
  const map = pack.maps.get(name);
  if (!map) throw new Error(`${pack.id}: no ground map '${name}' (${[...pack.maps.keys()].join(", ")})`);
  const set = new Uint8Array(map.width * map.height);
  if (map.path) {
    const image = decodePng(readFileSync(join(pack.directory, confined(map.path))));
    if (image.width !== map.width || image.height !== map.height) throw new Error(`${pack.id}: map '${name}' has another size`);
    for (let i = 0; i < set.length; i++) set[i] = image.pixels[i * 4 + 3] ? 1 : 0;
  }
  return { cell: map.cell, offset: map.offset, width: map.width, height: map.height, set };
}

/** A game catalog entry: identity, the adopted revision, geographic tags and optional family interface. */
export type Entry = {
  readonly id: string;
  /** Leading hex digits of the adopted receipt digest. */
  readonly revision: string;
  readonly tags: readonly string[];
  /** Qualified region refs of this package that neighbours of the same family must meet. A claim, checked per placement. */
  readonly joins?: { readonly family: string; readonly west?: string; readonly east?: string; /** Required orientation of both frames; identity when omitted. */ readonly facing?: Quaternion };
};

export type Catalog = { readonly profile: Profile; readonly entries: ReadonlyMap<string, Entry>; readonly packages: ReadonlyMap<string, Package> };

export class StaleRevision extends Error {
  constructor(readonly id: string, readonly adopted: string, readonly found: string) {
    super(`'${id}': the catalog adopted revision ${adopted}, the published package is ${found.slice(0, 16)}; adopt it explicitly`);
  }
}

/**
 * Reads and validates the packages of the entries that are asked for. Nothing of the producer is run or
 * required: only its published files.
 */
export function openCatalog(root: string, profile: Profile, entries: readonly Entry[]): Catalog {
  const byId = new Map<string, Entry>(), packages = new Map<string, Package>();
  for (const entry of entries) {
    if (byId.has(entry.id)) throw new Error(`'${entry.id}' is declared twice`);
    const pack = readPackage(join(root, confined(entry.id)), entry.id);
    if (!pack.revision.startsWith(entry.revision)) throw new StaleRevision(entry.id, entry.revision, pack.revision);
    const problems = profileProblems(pack, profile);
    if (problems.length) throw new Error(`'${entry.id}' is not a ${profile.name} package: ${problems.join("; ")}`);
    for (const ref of [entry.joins?.west, entry.joins?.east])
    {
      if (!ref) continue;
      const region = pack.regions.get(ref);
      if (!region) throw new Error(`'${entry.id}': no region '${ref}'`);
      if (region.role !== "attachment_frame") throw new Error(`'${entry.id}': '${ref}' is a ${region.role}, not an attachment frame`);
      if (!sameOrientation(region.orientation, entry.joins!.facing ?? identity))
        throw new Error(`'${entry.id}': frame '${ref}' is not oriented as the '${entry.joins!.family}' interface requires`);
    }
    byId.set(entry.id, entry);
    packages.set(entry.id, pack);
  }
  return { profile, entries: byId, packages };
}

export const packageOf = (catalog: Catalog, id: string): Package => {
  const found = catalog.packages.get(id);
  if (!found) throw new Error(`'${id}' is not in the catalog`);
  return found;
};
