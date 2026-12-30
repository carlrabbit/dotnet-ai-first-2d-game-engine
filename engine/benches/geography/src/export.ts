/**
 * Resolved exchange v3: a manifest, the produced package closure copied beneath it byte for byte, the
 * checks the engine's consumers are expected to pass, and provenance. Metres become integer
 * centimetres here, on the engine ground plane (+X east, +Z south).
 */
import { copyFileSync, cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { confined, packageOf, verifyReceipt, type Catalog } from "./catalog.ts";
import { centimetres, toEngine } from "./frame.ts";
import { sha256 } from "./random.ts";
import { digestOf, unsatisfied, type At, type Contribution, type Location, type Scene } from "./scene.ts";

const position = (at: At) => {
  const e = toEngine(at);
  return { x: centimetres(e.x), y: centimetres(at.y), z: centimetres(e.z) };
};
const endpoint = (l: Location) => ({ context: l.context, ...position({ u: l.u, n: l.n, y: l.y ?? 0 }) });
const planar = (l: Location) => {
  const p = position({ u: l.u, n: l.n, y: 0 });
  return { context: l.context, x: p.x, z: p.z };
};

export function manifestOf(scene: Scene, catalog: Catalog) {
  const used = [...new Set(scene.placements.map((p) => p.asset))].sort();
  // One physical definition per distinct package and role assignment.
  const key = (c: Contribution) => `${c.asset}:${Object.entries(c.roles).sort().map(([r, m]) => `${r}=${m ?? "-"}`).join(",")}`;
  const physical = new Map<string, Contribution>();
  for (const c of scene.physical) physical.set(key(c), c);
  return {
    schemaVersion: 3,
    definitions: used.map((id) => ({ id, packages: { [scene.profile]: `packages/${confined(id)}` } })),
    placements: scene.placements.map((p) => ({ id: p.id, definition: p.asset, ...position(p), yaw: 0 })),
    contexts: scene.contexts,
    materials: scene.materials.map((r) => ({ context: r.context, material: r.material, minX: r.minX, minZ: r.minZ, maxX: r.maxX, maxZ: r.maxZ })),
    restrictions: scene.restrictions.map((r) => ({ context: r.context, minX: r.minX, minZ: r.minZ, maxX: r.maxX, maxZ: r.maxZ })),
    connections: scene.connections.map((c) => ({ id: c.id, from: endpoint(c.from), to: endpoint(c.to), bidirectional: c.bidirectional })),
    navigationDomains: scene.domains,
    physicalDefinitions: [...physical].sort(([a], [b]) => (a < b ? -1 : 1)).map(([id, c]) => {
      const pack = packageOf(catalog, c.asset);
      return {
        id, package: `packages/${confined(c.asset)}`, timeIndex: 0, orientationIndex: 0, bakedYaw: 0,
        roles: Object.fromEntries(Object.entries(c.roles).map(([role, name]) => {
          if (name === null) return [role, null];
          const map = pack.maps.get(name)!;
          // A flat map still needs a positive interval to be a solid.
          return [role, { map: name, minY: map.minY, maxY: Math.max(map.maxY, map.minY + 0.01) }];
        })),
      };
    }),
    physicalPlacements: scene.physical.map((c) => ({ id: c.id, definition: key(c), ...position(c), yaw: 0 })),
  };
}

export function checksOf(scene: Scene) {
  return {
    profile: scene.profile,
    requiredRoles: scene.requiredRoles,
    walkers: scene.walkers,
    routes: scene.routes.map((r) => ({ name: r.name, walker: r.walker, from: planar(r.from), to: planar(r.to), expect: r.expect })),
    sight: scene.sight.map((s) => ({ name: s.name, role: s.role, from: position(s.from), to: position(s.to), blocked: s.blocked })),
  };
}

export type ExportReport = { directory: string; files: number; bytes: number; packages: number; digest: string };

/** Whether a directory holds a whole export: its manifest as recorded and every package intact. */
export function isCompleteExport(directory: string): boolean {
  try {
    const manifest = readFileSync(join(directory, "manifest.json"));
    const provenance = JSON.parse(readFileSync(join(directory, "provenance.json"), "utf8"));
    if (provenance.manifestSha256 !== sha256(manifest)) return false;
    JSON.parse(readFileSync(join(directory, "checks.json"), "utf8"));
    const parsed = JSON.parse(manifest.toString("utf8"));
    for (const path of [...parsed.definitions.flatMap((d: any) => Object.values(d.packages)), ...parsed.physicalDefinitions.map((d: any) => d.package)] as string[])
      verifyReceipt(join(directory, confined(path)));
    return true;
  } catch {
    return false;
  }
}

/**
 * Stages the complete output in a local temporary directory, validates it and only then replaces the target,
 * so that any failure before publication leaves the target untouched. Publication is not atomic and keeps no
 * history: an interrupted one is repaired by exporting again, and consumers validate before they consume.
 * Nothing outside the target is changed.
 */
export function exportScene(scene: Scene, catalog: Catalog, target: string): ExportReport {
  const hard = unsatisfied(scene).filter((c) => c.kind !== "preference");
  if (hard.length) throw new Error(`unsatisfied intent: ${hard.map((c) => `${c.name}: ${c.detail}`).join("; ")}`);
  const stage = mkdtempSync(join(tmpdir(), "geography-export-"));
  try {
    const report = stageScene(scene, catalog, stage);
    if (!isCompleteExport(stage)) throw new Error("the staged export does not validate; nothing was published");
    rmSync(target, { recursive: true, force: true });
    cpSync(stage, target, { recursive: true });
    // Read back what was published, through whatever holds the target.
    if (!isCompleteExport(target)) throw new Error(`'${target}' does not validate after publication; export again`);
    return { directory: target, ...report };
  } finally {
    rmSync(stage, { recursive: true, force: true });
  }
}

function stageScene(scene: Scene, catalog: Catalog, stage: string): Omit<ExportReport, "directory"> {
  let bytes = 0, files = 0;
  const write = (name: string, value: unknown) => {
    const text = JSON.stringify(value, null, 1) + "\n";
    writeFileSync(join(stage, name), text);
    bytes += Buffer.byteLength(text);
    files++;
  };
  const manifest = manifestOf(scene, catalog);
  const assets = [...new Set([...scene.placements, ...scene.physical].map((p) => p.asset))].sort();
  for (const id of assets) {
    const pack = packageOf(catalog, id), out = join(stage, "packages", confined(id));
    for (const file of ["SHA256SUMS", ...pack.files.keys()]) {
      const to = join(out, confined(file));
      mkdirSync(dirname(to), { recursive: true });
      copyFileSync(join(pack.directory, file), to);
    }
    const copy = verifyReceipt(out);
    if (copy.revision !== pack.revision) throw new Error(`'${id}' changed while it was staged`);
    bytes += copy.bytes;
    files += pack.files.size + 1;
  }
  write("manifest.json", manifest);
  write("checks.json", checksOf(scene));
  const digest = digestOf(scene);
  write("provenance.json", {
    scene: scene.name, digest, profile: scene.profile, origin: scene.origin, inputs: scene.inputs, facts: scene.facts,
    constraints: scene.constraints, lowering: { resolutionMetres: 0.5, areaDifference: scene.loweringError },
    manifestSha256: sha256(readFileSync(join(stage, "manifest.json"))),
  });
  return { files, bytes, packages: assets.length, digest };
}
