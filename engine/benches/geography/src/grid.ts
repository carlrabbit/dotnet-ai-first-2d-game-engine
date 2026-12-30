/**
 * Regular typed grids over a site, with per cell provenance. "unknown" (the source does not say) and
 * "absent" (the source says there is nothing) are different, and neither is a value.
 */
import { Shape } from "./geometry.ts";

export const Kind = { unknown: 0, absent: 1, measured: 2, interpolated: 3, authored: 4 } as const;
export type KindName = keyof typeof Kind;
const names = Object.keys(Kind) as KindName[];

export type Sample = { readonly kind: "unknown" | "absent" } | { readonly kind: "measured" | "interpolated" | "authored"; readonly value: number };

export class Grid {
  readonly columns: number;
  readonly rows: number;
  readonly values: Float32Array;
  readonly kinds: Uint8Array;
  /** Which source or modification last wrote a cell; an index into {@link sources}. */
  readonly owners: Uint16Array;
  readonly sources: string[] = ["none"];

  /** Cells are squares of `cell` metres from (minU, minN); row 0 is the southern one. */
  constructor(readonly minU: number, readonly minN: number, width: number, height: number, readonly cell: number) {
    if (!(cell > 0 && width > 0 && height > 0)) throw new Error("a grid needs positive extent and resolution");
    this.columns = Math.ceil(width / cell - 1e-9);
    this.rows = Math.ceil(height / cell - 1e-9);
    this.values = new Float32Array(this.columns * this.rows);
    this.kinds = new Uint8Array(this.columns * this.rows);
    this.owners = new Uint16Array(this.columns * this.rows);
  }

  centre(column: number, row: number): [number, number] {
    return [this.minU + (column + 0.5) * this.cell, this.minN + (row + 0.5) * this.cell];
  }

  private index(u: number, n: number): number {
    const c = Math.floor((u - this.minU) / this.cell), r = Math.floor((n - this.minN) / this.cell);
    return c < 0 || r < 0 || c >= this.columns || r >= this.rows ? -1 : r * this.columns + c;
  }

  private owner(source: string): number {
    const at = this.sources.indexOf(source);
    return at >= 0 ? at : this.sources.push(source) - 1;
  }

  private write(i: number, sample: Sample, owner: number) {
    this.kinds[i] = Kind[sample.kind];
    this.values[i] = "value" in sample ? sample.value : 0;
    this.owners[i] = owner;
  }

  at(u: number, n: number): Sample {
    const i = this.index(u, n);
    if (i < 0) return { kind: "unknown" };
    const kind = names[this.kinds[i]!]!;
    return kind === "unknown" || kind === "absent" ? { kind } : { kind, value: this.values[i]! };
  }

  sourceAt(u: number, n: number): string {
    const i = this.index(u, n);
    return i < 0 ? "none" : this.sources[this.owners[i]!]!;
  }

  /** Fills every cell, or those inside a region, from a sampler. */
  fill(source: string, sample: (u: number, n: number) => Sample, within?: Shape): this {
    const owner = this.owner(source);
    this.each(within, (i, u, n) => this.write(i, sample(u, n), owner));
    return this;
  }

  private each(within: Shape | undefined, visit: (i: number, u: number, n: number) => void) {
    for (let r = 0; r < this.rows; r++)
      for (let c = 0; c < this.columns; c++) {
        const [u, n] = this.centre(c, r);
        if (!within || within.contains(u, n)) visit(r * this.columns + c, u, n);
      }
  }

  /**
   * Regional replacement: inside `within`, the finer source takes the place of this one, unknown cells
   * included. Nothing is blended; precedence is the order of calls and provenance records the winner.
   */
  replace(finer: Grid, within: Shape): this {
    this.each(within, (i, u, n) => this.write(i, finer.at(u, n), this.owner(finer.sourceAt(u, n))));
    return this;
  }

  assign(name: string, within: Shape, value: number): this {
    return this.fill(name, () => ({ kind: "authored", value }), within);
  }

  /** Levels a region to a height, by default the mean of its known cells. */
  flatten(name: string, within: Shape, level?: number): this {
    const target = level ?? this.measure(within).mean;
    if (target === undefined) throw new Error(`${name}: nothing known to flatten to`);
    return this.assign(name, within, target);
  }

  /** A planar ramp from `from` (height at `a`) to `to` (height at `b`); cells beyond the ends are held. */
  grade(name: string, within: Shape, a: { u: number; n: number; height: number }, b: { u: number; n: number; height: number }): this {
    const du = b.u - a.u, dn = b.n - a.n, length = du * du + dn * dn;
    if (length === 0) throw new Error(`${name}: a grade needs two different points`);
    return this.fill(name, (u, n) => {
      const t = Math.min(1, Math.max(0, ((u - a.u) * du + (n - a.n) * dn) / length));
      return { kind: "authored", value: a.height + (b.height - a.height) * t };
    }, within);
  }

  /** Box mean of the known cells within `radius` metres. Unknown and absent cells stay as they are. */
  smooth(name: string, within: Shape, radius: number): this {
    const reach = Math.max(1, Math.round(radius / this.cell)), before = this.values.slice(), kinds = this.kinds.slice();
    const owner = this.owner(name);
    this.each(within, (i) => {
      if (kinds[i]! < Kind.measured) return;
      const c0 = i % this.columns, r0 = Math.floor(i / this.columns);
      let sum = 0, count = 0;
      for (let r = Math.max(0, r0 - reach); r <= Math.min(this.rows - 1, r0 + reach); r++)
        for (let c = Math.max(0, c0 - reach); c <= Math.min(this.columns - 1, c0 + reach); c++) {
          const j = r * this.columns + c;
          if (kinds[j]! >= Kind.measured) { sum += before[j]!; count++; }
        }
      this.write(i, { kind: "authored", value: sum / count }, owner);
    });
    return this;
  }

  /** The cells a predicate accepts, as a shape. Unknown and absent cells are never selected. */
  select(accept: (value: number, u: number, n: number) => boolean): Shape {
    const runs: Shape[] = [];
    for (let r = 0; r < this.rows; r++) {
      let start = -1;
      for (let c = 0; c <= this.columns; c++) {
        const i = r * this.columns + c;
        const [u, n] = this.centre(c, r);
        const yes = c < this.columns && this.kinds[i]! >= Kind.measured && accept(this.values[i]!, u, n);
        if (yes && start < 0) start = c;
        if (!yes && start >= 0) {
          runs.push(Shape.rect(this.minU + start * this.cell, this.minN + r * this.cell, this.minU + c * this.cell, this.minN + (r + 1) * this.cell));
          start = -1;
        }
      }
    }
    return Shape.union(runs);
  }

  measure(within?: Shape): { known: number; unknown: number; absent: number; min?: number; max?: number; mean?: number } {
    let known = 0, unknown = 0, absent = 0, sum = 0, min = Infinity, max = -Infinity;
    this.each(within, (i) => {
      if (this.kinds[i] === Kind.unknown) unknown++;
      else if (this.kinds[i] === Kind.absent) absent++;
      else {
        const v = this.values[i]!;
        known++; sum += v; min = Math.min(min, v); max = Math.max(max, v);
      }
    });
    return known === 0 ? { known, unknown, absent } : { known, unknown, absent, min, max, mean: sum / known };
  }

  /** Mean downhill direction as a compass bearing in degrees (0 north, 90 east), or undefined when flat. */
  aspect(): number | undefined {
    let su = 0, sn = 0, suu = 0, snn = 0, sun = 0, sv = 0, suv = 0, snv = 0, count = 0;
    this.each(undefined, (i, u, n) => {
      if (this.kinds[i]! < Kind.measured) return;
      const v = this.values[i]!;
      count++; su += u; sn += n; sv += v; suu += u * u; snn += n * n; sun += u * n; suv += u * v; snv += n * v;
    });
    if (count < 3) return undefined;
    const cuu = suu - (su * su) / count, cnn = snn - (sn * sn) / count, cun = sun - (su * sn) / count;
    const cuv = suv - (su * sv) / count, cnv = snv - (sn * sv) / count, det = cuu * cnn - cun * cun;
    if (Math.abs(det) < 1e-9) return undefined;
    const gu = (cuv * cnn - cnv * cun) / det, gn = (cnv * cuu - cuv * cun) / det;
    if (Math.hypot(gu, gn) < 1e-4) return undefined;
    return (Math.atan2(-gu, -gn) * 180 / Math.PI + 360) % 360;
  }
}
