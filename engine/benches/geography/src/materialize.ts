/**
 * Materialization moves authority from a generator to a textual declaration, for one region at a time:
 * its placements with the physics and obstacles that follow them, and its independent physical
 * contributions. Recomposition is explicit and bounded: it updates what nobody touched and reports the rest.
 */
import { canonical, sha256 } from "./random.ts";
import type { ObstacleShape, Roles, Scene } from "./scene.ts";

export type Solid = { part: string; roles: Roles };
export type Cut = { domain: string; shape: ObstacleShape; margin: number };
export type Declared = { id: string; asset: string; u: number; n: number; y: number; solids?: Solid[]; obstacles?: Cut[]; /** Digest of what was generated. */ base: string };
export type DeclaredPhysical = { id: string; asset: string; u: number; n: number; y: number; roles: Roles; base: string };
export type MaterializedRegion = {
  scene: string;
  region: string;
  /** The atlas and asset revisions the declaration was made from, to detect stale inputs. */
  inputs: Scene["inputs"];
  placements: Declared[];
  physical?: DeclaredPhysical[];
};

type Item = Omit<Declared, "base"> | Omit<DeclaredPhysical, "base">;

const fingerprint = (item: Item) => {
  const { base: _, ...content } = item as Item & { base?: string };
  return sha256(canonical(content)).slice(0, 16);
};

const declare = <T extends Item>(item: T) => ({ ...item, base: fingerprint(item) });

function contentOf(scene: Scene, region: string) {
  const placements = scene.placements.filter((p) => p.region === region).map((p) => {
    const solids = scene.physical.filter((c) => c.of === p.id).map((c) => ({ part: c.part!, roles: c.roles }));
    const obstacles = scene.obstacles.filter((o) => o.placement === p.id).map((o) => ({ domain: o.domain, shape: o.shape, margin: o.margin }));
    return declare({ id: p.id, asset: p.asset, u: p.u, n: p.n, y: p.y, ...(solids.length ? { solids } : {}), ...(obstacles.length ? { obstacles } : {}) });
  });
  const physical = scene.physical.filter((c) => c.region === region && !c.of)
    .map((c) => declare({ id: c.id, asset: c.asset, u: c.u, n: c.n, y: c.y, roles: c.roles }));
  return { placements, physical };
}

/** `scene` must be composed without this region's own declaration. */
export function materialize(scene: Scene, region: string): MaterializedRegion {
  const { placements, physical } = contentOf(scene, region);
  if (!placements.length && !physical.length) throw new Error(`region '${region}' has no content`);
  return { scene: scene.name, region, inputs: scene.inputs, placements, ...(physical.length ? { physical } : {}) };
}

export const edited = (item: Declared | DeclaredPhysical) => fingerprint(item) !== item.base;

export type RecompositionReport = {
  added: string[];
  updated: string[];
  removed: string[];
  conflicts: { id: string; reason: string }[];
  unchanged: number;
  outOfBounds: number;
  staleAssets: string[];
};

export type RecompositionOptions = {
  protect?: ReadonlySet<string>;
  /** Where content may change: an update needs both where it is and where it would go. */
  bounds?: (u: number, n: number) => boolean;
  /** Edited or protected ids that may be overwritten. This never widens the bounds. */
  accept?: ReadonlySet<string>;
};

/**
 * Brings a declaration up to a newly generated scene. Edited and protected content is never overwritten or
 * removed, and nothing changes outside the bounds or moves across them. Retained content that could not be
 * brought up to date keeps the provenance it was declared with.
 */
export function recompose(
  declaration: MaterializedRegion,
  generated: Scene,
  options: RecompositionOptions = {},
): { declaration: MaterializedRegion; report: RecompositionReport } {
  if (generated.name !== declaration.scene) throw new Error("the declaration belongs to another scene");
  const fresh = contentOf(generated, declaration.region);
  const report: RecompositionReport = { added: [], updated: [], removed: [], conflicts: [], unchanged: 0, outOfBounds: 0, staleAssets: [] };
  report.staleAssets = Object.entries(declaration.inputs.assets)
    .filter(([id, revision]) => generated.inputs.assets[id] !== undefined && generated.inputs.assets[id] !== revision)
    .map(([id]) => id);
  const unresolved = new Set<string>();
  const inside = (p: { u: number; n: number }) => options.bounds?.(p.u, p.n) ?? true;

  const merge = <T extends Declared | DeclaredPhysical>(heldItems: readonly T[], freshItems: readonly T[]): T[] => {
    const next = new Map(freshItems.map((p) => [p.id, p]));
    const result: T[] = [];
    const retain = (held: T) => {
      unresolved.add(held.asset);
      result.push(held);
    };
    for (const held of heldItems) {
      const made = next.get(held.id);
      next.delete(held.id);
      const same = !!made && made.base === held.base;
      const accepted = !!options.accept?.has(held.id);
      // What the author holds against the generator stays theirs; a revised asset puts it up for review.
      const holds = options.protect?.has(held.id) || edited(held);
      const restale = holds && report.staleAssets.includes(held.asset);
      if (same && !(holds && accepted) && !(restale && !accepted)) { report.unchanged++; result.push(held); continue; }
      const from = inside(held), to = made ? inside(made) : from;
      if (!from && !to) { report.outOfBounds++; retain(held); continue; }
      if (!from || !to) {
        report.conflicts.push({ id: held.id, reason: `regeneration would move it ${from ? "out of" : "into"} the authorized bounds` });
        retain(held);
        continue;
      }
      const guard = options.protect?.has(held.id) ? "protected" : edited(held) ? "edited by the author" : undefined;
      if (guard && !accepted) {
        report.conflicts.push({ id: held.id, reason: same ? `${guard}; its asset was revised` : `${guard}; regeneration would ${made ? "change" : "remove"} it` });
        retain(held);
      } else if (made) {
        report.updated.push(held.id);
        result.push(made);
      } else report.removed.push(held.id);
    }
    for (const made of next.values()) {
      if (!inside(made)) { report.outOfBounds++; continue; }
      report.added.push(made.id);
      result.push(made);
    }
    return result.sort((a, b) => (a.id < b.id ? -1 : 1));
  };

  const placements = merge<Declared>(declaration.placements, fresh.placements);
  const physical = merge<DeclaredPhysical>(declaration.physical ?? [], fresh.physical);

  // Provenance advances only for what is now current.
  const assets = { ...generated.inputs.assets };
  for (const id of unresolved) if (declaration.inputs.assets[id] !== undefined) assets[id] = declaration.inputs.assets[id]!;
  const inputs = { atlas: unresolved.size ? declaration.inputs.atlas : generated.inputs.atlas, assets };
  return { declaration: { scene: declaration.scene, region: declaration.region, inputs, placements, ...(physical.length ? { physical } : {}) }, report };
}
