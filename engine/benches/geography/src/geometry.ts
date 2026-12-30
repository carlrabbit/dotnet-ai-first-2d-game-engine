/**
 * Planar geometry in metres of one plane, over JSTS. A {@link Shape} is a set of polygons with holes;
 * nothing outside this module sees JSTS. Invalid input and topology lost by quantization are errors:
 * nothing is repaired silently.
 */
import GeometryFactory from "jsts/org/locationtech/jts/geom/GeometryFactory.js";
import Coordinate from "jsts/org/locationtech/jts/geom/Coordinate.js";
import BufferOp from "jsts/org/locationtech/jts/operation/buffer/BufferOp.js";
import OverlayOp from "jsts/org/locationtech/jts/operation/overlay/OverlayOp.js";
import IsValidOp from "jsts/org/locationtech/jts/operation/valid/IsValidOp.js";
import RelateOp from "jsts/org/locationtech/jts/operation/relate/RelateOp.js";
import { centimetres } from "./frame.ts";

export type XY = readonly [number, number];
export type Polygon = { readonly outer: readonly XY[]; readonly holes: readonly (readonly XY[])[] };
export type Box = { readonly minX: number; readonly minY: number; readonly maxX: number; readonly maxY: number };

const factory = new GeometryFactory();

const ring = (points: readonly XY[]) => {
  const closed = [...points, points[0]!];
  return factory.createLinearRing(closed.map(([x, y]) => new Coordinate(x, y)));
};

const open = (line: any): XY[] => line.getCoordinates().slice(0, -1).map((c: any) => [c.x, c.y] as XY);

function check(geometry: any, what: string) {
  if (!IsValidOp.isValid(geometry)) throw new Error(`${what}: invalid topology`);
  return geometry;
}

export class Shape {
  private constructor(private readonly geometry: any) {}

  static readonly empty = new Shape(factory.createMultiPolygon([]));

  static polygon(outer: readonly XY[], holes: readonly (readonly XY[])[] = []): Shape {
    if (outer.length < 3 || holes.some((h) => h.length < 3)) throw new Error("a ring needs three vertices");
    return new Shape(check(factory.createPolygon(ring(outer), holes.map(ring)), "polygon"));
  }

  static rect(minX: number, minY: number, maxX: number, maxY: number): Shape {
    if (!(minX < maxX && minY < maxY)) throw new Error("a rectangle needs min < max");
    return Shape.polygon([[minX, minY], [maxX, minY], [maxX, maxY], [minX, maxY]]);
  }

  static circle(x: number, y: number, radius: number): Shape {
    return new Shape(BufferOp.bufferOp(factory.createPoint(new Coordinate(x, y)), radius));
  }

  /** The metric buffer of a polyline: a road, stream or trail of a given half width. */
  static corridor(line: readonly XY[], halfWidth: number): Shape {
    if (line.length < 2) throw new Error("a line needs two points");
    return new Shape(BufferOp.bufferOp(factory.createLineString(line.map(([x, y]) => new Coordinate(x, y))), halfWidth));
  }

  static union(shapes: readonly Shape[]): Shape {
    return shapes.reduce((all, s) => all.union(s), Shape.empty);
  }

  get isEmpty(): boolean { return this.geometry.isEmpty(); }
  get area(): number { return this.geometry.getArea(); }

  union(other: Shape): Shape {
    if (this.isEmpty) return other;
    return other.isEmpty ? this : new Shape(OverlayOp.union(this.geometry, other.geometry));
  }

  difference(other: Shape): Shape {
    return this.isEmpty || other.isEmpty ? this : new Shape(OverlayOp.difference(this.geometry, other.geometry));
  }

  intersection(other: Shape): Shape {
    return this.isEmpty || other.isEmpty ? Shape.empty : new Shape(OverlayOp.intersection(this.geometry, other.geometry));
  }

  /** Grows (positive metres) or shrinks (negative) the shape. */
  buffer(metres: number): Shape { return this.isEmpty ? this : new Shape(BufferOp.bufferOp(this.geometry, metres)); }

  contains(x: number, y: number): boolean {
    return !this.isEmpty && RelateOp.covers(this.geometry, factory.createPoint(new Coordinate(x, y)));
  }

  intersects(other: Shape): boolean { return !this.intersection(other).isEmpty && this.intersection(other).area > 1e-9; }

  polygons(): Polygon[] {
    const result: Polygon[] = [];
    for (let i = 0; i < this.geometry.getNumGeometries(); i++) {
      const p = this.geometry.getGeometryN(i);
      if (p.isEmpty() || p.getArea() === 0) continue;
      result.push({
        outer: open(p.getExteriorRing()),
        holes: Array.from({ length: p.getNumInteriorRing() }, (_, h) => open(p.getInteriorRingN(h))),
      });
    }
    return result;
  }

  bounds(): Box {
    const points = this.polygons().flatMap((p) => p.outer);
    if (points.length === 0) throw new Error("an empty shape has no bounds");
    const xs = points.map((p) => p[0]), ys = points.map((p) => p[1]);
    return { minX: Math.min(...xs), minY: Math.min(...ys), maxX: Math.max(...xs), maxY: Math.max(...ys) };
  }
}

export type CmPoint = { x: number; z: number };
export type CmPolygon = { outer: CmPoint[]; holes: CmPoint[][] };

/**
 * A shape on the engine ground plane (x, y here meaning engine x, z) as integer centimetre rings.
 * The shape is valid before; after rounding, every polygon must still be valid, keep its holes, and have
 * no hole touching its shell or another hole, which the runtime refuses.
 */
export function quantize(shape: Shape, what: string): CmPolygon[] {
  return shape.polygons().map((polygon) => {
    const snap = (points: readonly XY[]): XY[] => {
      const out: XY[] = [];
      for (const [x, y] of points) {
        const p: XY = [centimetres(x), centimetres(y)];
        const last = out.at(-1);
        if (!last || last[0] !== p[0] || last[1] !== p[1]) out.push(p);
      }
      if (out.length > 1 && out[0]![0] === out.at(-1)![0] && out[0]![1] === out.at(-1)![1]) out.pop();
      // Collinear vertices add nothing and can make neighbouring rings look as if they touch.
      return out.filter((b, i) => {
        const a = out[(i + out.length - 1) % out.length]!, c = out[(i + 1) % out.length]!;
        return (b[0] - a[0]) * (c[1] - a[1]) !== (b[1] - a[1]) * (c[0] - a[0]);
      });
    };
    const outer = snap(polygon.outer), holes = polygon.holes.map(snap);
    if (outer.length < 3 || holes.some((h) => h.length < 3)) throw new Error(`${what}: a ring collapses at centimetre resolution`);
    const rounded = Shape.polygon(outer, holes);
    const after = rounded.polygons();
    if (after.length !== 1 || after[0]!.holes.length !== holes.length) throw new Error(`${what}: quantization changes topology`);
    const lines = [outer, ...holes].map((r) => factory.createLinearRing([...r, r[0]!].map(([x, y]) => new Coordinate(x, y))));
    for (let i = 0; i < lines.length; i++)
      for (let j = i + 1; j < lines.length; j++)
        if (RelateOp.intersects(lines[i], lines[j])) throw new Error(`${what}: rings touch; a hole must lie strictly inside`);
    const points = (r: XY[]) => r.map(([x, z]) => ({ x, z }));
    return { outer: points(outer), holes: holes.map(points) };
  });
}
