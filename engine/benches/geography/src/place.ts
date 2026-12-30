/**
 * Reusable placement primitives over evaluated package geometry. A package's local +X is east and its
 * +Z is south, so a local point sits at site (u + x, n - z) and height y + local y.
 */
import type { Package } from "./catalog.ts";
import { Shape, type XY } from "./geometry.ts";
import { random } from "./random.ts";
import type { At, Placement } from "./scene.ts";

export type Frame = At;

/** Where an evaluated region of a placed package lies in the site. */
export function regionAt(pack: Package, placement: At, ref: string): Frame {
  const region = pack.regions.get(ref);
  if (!region) throw new Error(`${pack.id}: no region '${ref}'`);
  const [x, y, z] = region.position;
  return { u: placement.u + x, n: placement.n - z, y: placement.y + y };
}

/** The origin that puts `ref` of a package onto a frame: alignment and attachment. */
export function align(pack: Package, ref: string, onto: Frame): At {
  const local = regionAt(pack, { u: 0, n: 0, y: 0 }, ref);
  return { u: onto.u - local.u, n: onto.n - local.n, y: onto.y - local.y };
}

export const meets = (a: Frame, b: Frame, tolerance = 0.01) =>
  Math.abs(a.u - b.u) <= tolerance && Math.abs(a.n - b.n) <= tolerance && Math.abs(a.y - b.y) <= tolerance;

/** The plan view of the evaluated bounds of a placement: conservative, not the exact outline. */
export function footprint(pack: Package, at: At): Shape {
  const { min, max } = pack.bounds;
  return Shape.rect(at.u + min[0], at.n - max[2], at.u + max[0], at.n - min[2]);
}

/** Whether two placements' evaluated bounds share volume: a conservative box test, not exact geometry. */
export function overlaps(a: Package, at: At, b: Package, bt: At): boolean {
  const box = (p: Package, o: At) => [
    [o.u + p.bounds.min[0], o.u + p.bounds.max[0]],
    [o.n - p.bounds.max[2], o.n - p.bounds.min[2]],
    [o.y + p.bounds.min[1], o.y + p.bounds.max[1]],
  ];
  const first = box(a, at), second = box(b, bt);
  return first.every(([lo, hi], i) => Math.min(hi!, second[i]![1]!) - Math.max(lo!, second[i]![0]!) > 1e-3);
}

/**
 * The placement whose produced support face holds a point, among unrotated placements. The face is its
 * evaluated polygon, boundary included. Only horizontal polygons are supported: any other support geometry
 * under the point is refused rather than answered from its bounds.
 */
export function supportedBy(point: At, ground: readonly Placement[], packOf: (asset: string) => Package): Placement | undefined {
  return ground.find((p) =>
    [...packOf(p.asset).regions.values()].some((r) => {
      if (r.role !== "support_face") return false;
      const x = point.u - p.u, z = p.n - point.n;
      // The polygon's extent, or the evaluated bounds of a face that states no polygon.
      const corners = r.vertices.length ? r.vertices : [r.bounds.min, r.bounds.max];
      const within = x >= Math.min(...corners.map((v) => v[0])) - 1e-6 && x <= Math.max(...corners.map((v) => v[0])) + 1e-6 &&
        z >= Math.min(...corners.map((v) => v[2])) - 1e-6 && z <= Math.max(...corners.map((v) => v[2])) + 1e-6;
      if (!within) return false;
      const ys = r.vertices.map((v) => v[1]);
      if (r.vertices.length < 3 || Math.max(...ys) - Math.min(...ys) > 0.01)
        throw new Error(`${p.asset}: support geometry '${r.ref}' is not a horizontal polygon; it is not supported`);
      return Math.abs(p.y + ys[0]! - point.y) <= 0.01 &&
        Shape.polygon(r.vertices.map((v) => [v[0], v[2]] as XY)).buffer(1e-6).contains(x, z);
    }));
}

/**
 * Seeded scattering: up to `count` points of a region, at least `spacing` apart, on a `step` lattice so
 * that produced modules stay in registration. The same seed and region give the same points.
 */
export function distribute(region: Shape, count: number, spacing: number, seed: string, step = 0.5): XY[] {
  if (region.isEmpty || count <= 0) return [];
  const next = random(seed), box = region.bounds(), chosen: XY[] = [];
  for (let attempt = 0; attempt < count * 200 && chosen.length < count; attempt++) {
    const u = Math.round((box.minX + next() * (box.maxX - box.minX)) / step) * step;
    const n = Math.round((box.minY + next() * (box.maxY - box.minY)) / step) * step;
    if (region.contains(u, n) && chosen.every(([a, b]) => Math.hypot(a - u, b - n) >= spacing)) chosen.push([u, n]);
  }
  return chosen;
}

const turns = [0, 90, 180, 270] as const;

/**
 * The transition tile for the materials at a tile's four corners, given whether each holds the second
 * material of a pair: canonical `_r0` has it on -X (west) for a straight and in (-X, -Z), the north west,
 * for a corner; positive yaw turns counter clockwise seen from above. Undefined for a diagonal, which no
 * produced tile shows.
 */
export function transitionOf(nw: boolean, ne: boolean, sw: boolean, se: boolean):
  { kind: "first" | "second" } | { kind: "straight" | "corner" | "inner"; turn: (typeof turns)[number] } | undefined {
  const second = [nw, ne, sw, se].filter(Boolean).length;
  if (second === 0) return { kind: "first" };
  if (second === 4) return { kind: "second" };
  // Counter clockwise from the canonical position: west goes to south, north west to south west.
  if (second === 2) {
    if (nw && sw) return { kind: "straight", turn: 0 };
    if (sw && se) return { kind: "straight", turn: 90 };
    if (se && ne) return { kind: "straight", turn: 180 };
    if (ne && nw) return { kind: "straight", turn: 270 };
    return undefined;
  }
  const odd = second === 1 ? [nw, sw, se, ne].indexOf(true) : [nw, sw, se, ne].indexOf(false);
  return { kind: second === 1 ? "corner" : "inner", turn: turns[odd]! };
}
