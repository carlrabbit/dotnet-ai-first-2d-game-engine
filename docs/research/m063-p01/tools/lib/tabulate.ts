import type { Stack } from "./stack.ts";
import { ELEVATION_BANDS, SLOPE_BANDS, THEMES, bandOf } from "../themes.ts";

export type Table = { label: string; km2: number; pct: number }[];

/** Area by class over the selected cells; "not mapped" is always reported, never filled in. */
export function tabulate(s: Stack, select: (i: number) => boolean, labels: string[], classAt: (i: number) => number, blank = "not mapped by this source"): Table {
  const counts = new Array(labels.length + 1).fill(0);
  let total = 0;
  for (let i = 0; i < s.land.length; i++) if (s.land[i] && select(i)) { counts[classAt(i)]++; total++; }
  const row = (label: string, n: number) => ({ label, km2: (n * s.cell * s.cell) / 1e6, pct: total ? (100 * n) / total : 0 });
  return [...labels.map((l, i) => row(l, counts[i + 1])), row(blank, counts[0])].filter((r) => r.km2 > 0);
}

export function summarize(s: Stack, select: (i: number) => boolean = () => true) {
  const out: Record<string, Table> = {
    elevation: tabulate(s, select, ELEVATION_BANDS.map((b) => b[0]), (i) => bandOf(ELEVATION_BANDS, s.elevation[i]!) + 1),
    slope: tabulate(s, select, SLOPE_BANDS.map((b) => b[0]), (i) => bandOf(SLOPE_BANDS, s.slope[i]!) + 1),
  };
  for (const t of THEMES) out[t.id] = tabulate(s, select, t.classes.map((c) => c[0]), (i) => s.themes[t.id]![i]!, t.blank);
  return out;
}
export const brief = (t: Table, n = 4) => [...t].sort((a, b) => b.km2 - a.km2).slice(0, n).map((r) => `${r.label} ${r.pct.toFixed(0)}%`).join(", ");
