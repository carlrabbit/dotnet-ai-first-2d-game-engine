// Planar geometry in projected metres. (Turf's area() is spherical and must not be used here.)
export type Ring = number[][];
export type Poly = Ring[];
export type BBox = [number, number, number, number];

export const polygonsOf = (g: any): Poly[] => (!g ? [] : g.type === "Polygon" ? [g.coordinates] : g.type === "MultiPolygon" ? g.coordinates : []);
export const linesOf = (g: any): Ring[] => (!g ? [] : g.type === "LineString" ? [g.coordinates] : g.type === "MultiLineString" ? g.coordinates : []);
export const pointsOf = (g: any): number[][] => (!g ? [] : g.type === "Point" ? [g.coordinates] : g.type === "MultiPoint" ? g.coordinates : []);

export const ringArea = (r: Ring) => {
  let s = 0;
  const [ox, oy] = r[0] as [number, number]; // shift for numerical stability
  for (let i = 0, j = r.length - 1; i < r.length; j = i++) s += (r[j]![0]! - ox) * (r[i]![1]! - oy) - (r[i]![0]! - ox) * (r[j]![1]! - oy);
  return s / 2;
};
export const polyArea = (p: Poly) => p.reduce((a, r, i) => a + (i ? -1 : 1) * Math.abs(ringArea(r)), 0);
export const geomArea = (g: any) => polygonsOf(g).reduce((a, p) => a + polyArea(p), 0);
export const geomLength = (g: any) =>
  linesOf(g).reduce((a, l) => a + l.slice(1).reduce((s, p, i) => s + Math.hypot(p[0]! - l[i]![0]!, p[1]! - l[i]![1]!), 0), 0);

export function bboxOf(geoms: any[]): BBox {
  const b: BBox = [Infinity, Infinity, -Infinity, -Infinity];
  const walk = (c: any): void => {
    if (typeof c[0] === "number") { b[0] = Math.min(b[0], c[0]); b[1] = Math.min(b[1], c[1]); b[2] = Math.max(b[2], c[0]); b[3] = Math.max(b[3], c[1]); }
    else c.forEach(walk);
  };
  for (const g of geoms) if (g) walk(g.coordinates);
  return b;
}
