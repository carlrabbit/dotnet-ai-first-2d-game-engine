import type { Atlas } from "../src/atlas.ts";
import { packageOf, type Catalog } from "../src/catalog.ts";
import type { AtlasPoint } from "../src/frame.ts";
import type { MaterializedRegion } from "../src/materialize.ts";
import { meets, regionAt } from "../src/place.ts";
import type { Composer, Placement, Scene } from "../src/scene.ts";

export type Context = {
  atlas: Atlas;
  catalog: Catalog;
  /** Digest of the verified archive manifest. */
  atlasDigest: string;
  materialized?: readonly MaterializedRegion[];
};

export type Example = {
  name: string;
  origin: AtlasPoint;
  extent: { width: number; height: number };
  compose(context: Context, options?: Record<string, number>): Scene;
};

/** The produced variant of a 2 m ground material at a tile: `a b` north of `c d`, one continuous field. */
export const variant = (i: number, row: number) => "abcd"[(((i % 2) + 2) % 2) + (((row % 2) + 2) % 2 === 1 ? 0 : 2)]!;

/**
 * Checks, from the evaluated frames of the packages, that consecutive family members of a west to east
 * run meet. A catalog interface is a claim; this is the placement's evidence.
 */
export function checkRun(s: Composer, catalog: Catalog, name: string, run: readonly Placement[]) {
  const failures: string[] = [];
  for (let i = 1; i < run.length; i++) {
    const [a, b] = [run[i - 1]!, run[i]!];
    const east = catalog.entries.get(a.asset)?.joins, west = catalog.entries.get(b.asset)?.joins;
    if (!east?.east || !west?.west || east.family !== west.family) failures.push(`${a.id} -> ${b.id}: no compatible interface`);
    else if (!meets(regionAt(packageOf(catalog, a.asset), a, east.east), regionAt(packageOf(catalog, b.asset), b, west.west)))
      failures.push(`${a.id} -> ${b.id}: frames do not meet`);
  }
  s.require("hard", name, failures.length === 0, failures.join("; ") || `${run.length - 1} joints meet`);
}
