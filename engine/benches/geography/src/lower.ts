/**
 * Lowers authored polygons to the half open centimetre rectangles of the exchange, at an author chosen
 * resolution: a cell belongs to a shape when its centre does. The authored polygons are not changed; the
 * area difference is reported. Two materials claiming one cell is an error, never a precedence.
 */
import { centimetres } from "./frame.ts";
import type { Shape } from "./geometry.ts";

export type Rect = { context: string; material: string; minX: number; minZ: number; maxX: number; maxZ: number };

export function lower(inputs: readonly { context: string; material: string; shape: Shape }[], resolution: number) {
  const step = centimetres(resolution);
  if (step <= 0) throw new Error("the lowering resolution must be at least a centimetre");
  const claimed = new Map<string, Map<string, string>>();
  const exact = new Map<string, number>();
  for (const { context, material, shape } of inputs) {
    const key = `${context}\0${material}`;
    exact.set(key, (exact.get(key) ?? 0) + shape.area);
    const cells = claimed.get(context) ?? new Map<string, string>();
    claimed.set(context, cells);
    if (shape.isEmpty) continue;
    const box = shape.bounds();
    for (let j = Math.floor((box.minY * 100) / step); j * step < box.maxY * 100; j++)
      for (let i = Math.floor((box.minX * 100) / step); i * step < box.maxX * 100; i++) {
        // Centres are nudged off cell boundaries of coarser authored rectangles.
        if (!shape.contains(((i + 0.5) * step) / 100 + 1e-7, ((j + 0.5) * step) / 100 + 1e-7)) continue;
        const at = `${i},${j}`, held = cells.get(at);
        if (held !== undefined && held !== material)
          throw new Error(`context '${context}': '${held}' and '${material}' both claim x ${(i * step) / 100} z ${(j * step) / 100}`);
        cells.set(at, material);
      }
  }

  const rects: Rect[] = [];
  const covered = new Map<string, number>();
  for (const [context, cells] of claimed) {
    const rows = new Map<number, [number, string][]>();
    for (const [at, material] of cells) {
      const [i, j] = at.split(",").map(Number) as [number, number];
      (rows.get(j) ?? rows.set(j, []).get(j)!).push([i, material]);
      const key = `${context}\0${material}`;
      covered.set(key, (covered.get(key) ?? 0) + resolution * resolution);
    }
    // Horizontal runs, then runs of equal extent in neighbouring rows are joined.
    let open = new Map<string, Rect>();
    let previous: number | undefined;
    for (const j of [...rows.keys()].sort((a, b) => a - b)) {
      const row = rows.get(j)!.sort((a, b) => a[0] - b[0]);
      const next = new Map<string, Rect>();
      for (let k = 0; k < row.length;) {
        const [start, material] = row[k]!;
        let end = start + 1;
        for (k++; k < row.length && row[k]![0] === end && row[k]![1] === material; k++) end++;
        const key = `${start}:${end}:${material}`, above = previous === j - 1 ? open.get(key) : undefined;
        if (above) { above.maxZ = (j + 1) * step; next.set(key, above); }
        else {
          const rect = { context, material, minX: start * step, minZ: j * step, maxX: end * step, maxZ: (j + 1) * step };
          rects.push(rect);
          next.set(key, rect);
        }
      }
      open = next;
      previous = j;
    }
  }
  const error = [...exact].map(([key, area]) => {
    const [context, material] = key.split("\0") as [string, string];
    return { context, material, square_metres: Math.round(((covered.get(key) ?? 0) - area) * 100) / 100 };
  });
  return { rects, error };
}
