import { describe, expect, test } from "bun:test";
import { centimetres, fromProjected, toAtlas, toEngine, toProjected, toSite, fromEngine } from "../src/frame.ts";
import { Shape, quantize } from "../src/geometry.ts";
import { Grid } from "../src/grid.ts";
import { lower } from "../src/lower.ts";

describe("frames", () => {
  test("round trips between projected, atlas, site and engine coordinates", () => {
    const atlas = fromProjected(718_596.25, 2_302_004.5);
    expect(toProjected(atlas)).toEqual([718_596.25, 2_302_004.5]);
    const origin = { east: 18_000, north: 12_000 };
    expect(toAtlas(origin, toSite(origin, atlas))).toEqual(atlas);
    expect(fromEngine(toEngine({ u: 3, n: 4 }))).toEqual({ u: 3, n: 4 });
  });
  test("east is +X and north is -Z", () => expect(toEngine({ u: 1, n: 2 })).toEqual({ x: 1, z: -2 }));
  test("metres become whole centimetres and overflow is refused", () => {
    expect(centimetres(-1.234)).toBe(-123);
    expect(() => centimetres(3e7)).toThrow();
  });
});

describe("shapes", () => {
  test("metric buffers keep holes and disconnected parts", () => {
    const ring = Shape.rect(0, 0, 10, 10).difference(Shape.rect(4, 4, 6, 6));
    expect(ring.polygons()[0]!.holes).toHaveLength(1);
    expect(ring.buffer(0.5).area).toBeGreaterThan(ring.area);
    const split = Shape.rect(0, 0, 10, 4).difference(Shape.rect(4, -1, 6, 5));
    expect(split.polygons()).toHaveLength(2);
    expect(split.area).toBeCloseTo(32);
  });
  test("invalid topology is refused, never repaired", () =>
    expect(() => Shape.polygon([[0, 0], [2, 2], [2, 0], [0, 2]])).toThrow("invalid"));
  test("a quantization that collapses a part is an error", () =>
    expect(() => quantize(Shape.rect(0, 0, 0.004, 5), "sliver")).toThrow());
});

describe("grids", () => {
  const coarse = () => new Grid(0, 0, 4, 4, 1).fill("coarse", (u) => (u < 1 ? { kind: "unknown" } : { kind: "measured", value: 2 }));
  test("unknown differs from absent and neither is selected", () => {
    const grid = coarse().fill("sea", () => ({ kind: "absent" }), Shape.rect(3, 0, 4, 4));
    expect(grid.at(0.5, 0.5).kind).toBe("unknown");
    expect(grid.at(3.5, 0.5).kind).toBe("absent");
    expect(grid.select(() => true).area).toBeCloseTo(8);
  });
  test("a finer region takes precedence with its unknowns and records provenance", () => {
    const fine = new Grid(0, 0, 4, 4, 0.5).fill("fine", (u) => (u < 2 ? { kind: "measured", value: 9 } : { kind: "unknown" }));
    const grid = coarse().replace(fine, Shape.rect(0, 0, 4, 2));
    expect(grid.at(1.5, 0.5)).toEqual({ kind: "measured", value: 9 });
    expect(grid.at(2.5, 0.5).kind).toBe("unknown");
    expect(grid.sourceAt(1.5, 0.5)).toBe("fine");
    expect(grid.sourceAt(1.5, 3.5)).toBe("coarse");
  });
});

describe("lowering", () => {
  test("covers a shape with rectangles and reports the area difference", () => {
    const { rects, error } = lower([{ context: "ground", material: "a", shape: Shape.rect(0, 0, 4, 3) }], 0.5);
    expect(rects).toEqual([{ context: "ground", material: "a", minX: 0, minZ: 0, maxX: 400, maxZ: 300 }]);
    expect(error[0]!.square_metres).toBe(0);
  });
  test("two materials claiming a cell is an error", () =>
    expect(() => lower([
      { context: "ground", material: "a", shape: Shape.rect(0, 0, 2, 2) },
      { context: "ground", material: "b", shape: Shape.rect(1, 0, 3, 2) },
    ], 0.5)).toThrow("both claim"));
});
