/**
 * Materialization moves authority from a generator to a textual declaration, for one region at a time.
 * Recomposition is explicit and bounded: it updates what nobody touched and reports the rest.
 */
import { canonical, sha256 } from "./random.ts";
import type { Placement, Scene } from "./scene.ts";

export type Declared = { id: string; asset: string; u: number; n: number; y: number; /** Digest of what was generated. */ base: string };
export type MaterializedRegion = {
  scene: string;
  region: string;
  /** The atlas and asset revisions the declaration was made from, to detect stale inputs. */
  inputs: Scene["inputs"];
  placements: Declared[];
};

const fingerprint = (p: { id: string; asset: string; u: number; n: number; y: number }) =>
  sha256(canonical({ id: p.id, asset: p.asset, u: p.u, n: p.n, y: p.y })).slice(0, 16);

const declare = (p: Placement): Declared => ({ id: p.id, asset: p.asset, u: p.u, n: p.n, y: p.y, base: fingerprint(p) });

/** `scene` must be composed without this region's own declaration. */
export function materialize(scene: Scene, region: string): MaterializedRegion {
  const placements = scene.placements.filter((p) => p.region === region).map(declare);
  if (!placements.length) throw new Error(`region '${region}' has no placements`);
  return { scene: scene.name, region, inputs: scene.inputs, placements };
}

export const edited = (p: Declared) => fingerprint(p) !== p.base;

export type RecompositionReport = {
  added: string[];
  updated: string[];
  removed: string[];
  conflicts: { id: string; reason: string }[];
  unchanged: number;
  outOfBounds: number;
  staleAssets: string[];
};

/**
 * Brings a declaration up to a newly generated scene. Edited and protected placements are never
 * overwritten or removed; `bounds` limits which placements may change at all.
 */
export function recompose(
  declaration: MaterializedRegion,
  generated: Scene,
  options: { protect?: ReadonlySet<string>; bounds?: (u: number, n: number) => boolean; accept?: ReadonlySet<string> } = {},
): { declaration: MaterializedRegion; report: RecompositionReport } {
  if (generated.name !== declaration.scene) throw new Error("the declaration belongs to another scene");
  const next = new Map(generated.placements.filter((p) => p.region === declaration.region).map((p) => [p.id, p]));
  const report: RecompositionReport = { added: [], updated: [], removed: [], conflicts: [], unchanged: 0, outOfBounds: 0, staleAssets: [] };
  report.staleAssets = Object.entries(declaration.inputs.assets)
    .filter(([id, revision]) => generated.inputs.assets[id] !== undefined && generated.inputs.assets[id] !== revision)
    .map(([id]) => id);
  const inside = (p: { u: number; n: number }) => options.bounds?.(p.u, p.n) ?? true;
  const result: Declared[] = [];
  for (const held of declaration.placements) {
    const fresh = next.get(held.id);
    next.delete(held.id);
    if (!inside(held)) { report.outOfBounds++; result.push(held); continue; }
    const same = fresh && fingerprint(fresh) === held.base;
    if (same) { report.unchanged++; result.push(held); continue; }
    const accepted = options.accept?.has(held.id) ?? false;
    const guard = options.protect?.has(held.id) ? "protected" : edited(held) ? "edited by the author" : undefined;
    if (guard && !accepted) {
      report.conflicts.push({ id: held.id, reason: `${guard}; regeneration would ${fresh ? "change" : "remove"} it` });
      result.push(held);
    } else if (fresh) {
      report.updated.push(held.id);
      result.push(declare(fresh));
    } else report.removed.push(held.id);
  }
  for (const fresh of next.values()) {
    if (!inside(fresh)) { report.outOfBounds++; continue; }
    report.added.push(fresh.id);
    result.push(declare(fresh));
  }
  result.sort((a, b) => (a.id < b.id ? -1 : 1));
  return { declaration: { ...declaration, inputs: generated.inputs, placements: result }, report };
}
