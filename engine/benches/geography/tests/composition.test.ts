import { describe, expect, test } from "bun:test";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { confined, hv05, openCatalog, profileProblems, readPackage, StaleRevision } from "../src/catalog.ts";
import { exportScene, manifestOf } from "../src/export.ts";
import { Shape } from "../src/geometry.ts";
import { materialize, recompose } from "../src/materialize.ts";
import { distribute, transitionOf } from "../src/place.ts";
import { Composer, digestOf } from "../src/scene.ts";
import { checkRun } from "../examples/common.ts";
import { scratch, tileCatalog, tree, writePackage } from "./fixtures.ts";

const solid = { vision: "solid", movement: "solid" };
const origin = { east: 0, north: 0 };

function compose(catalog: ReturnType<typeof tileCatalog>["catalog"], count = 4) {
  const s = new Composer("test", catalog, origin, { width: 20, height: 20 });
  s.region("yard", "yard", Shape.rect(0, 0, 10, 10));
  s.region("keep", "outside the generator", Shape.rect(10, 0, 20, 10));
  distribute(Shape.rect(1, 1, 9, 9), count, 2, "seed").forEach(([u, n], i) => s.place("yard", `t${i}`, "tile", { u, n, y: 0 }));
  const wall = s.place("keep", "wall", "wall", { u: 15, n: 5, y: 0 });
  s.solid(wall, "body", solid);
  return s;
}

describe("catalog", () => {
  test("a changed package is stale until its revision is adopted", () => {
    const { root, entries } = tileCatalog();
    const next = writePackage(root, "tile", { min: [-1, 0, -1], max: [1, 0.2, 1] }, { regions: [["top", "support_face", [0, 0.2, 0]]], note: "revised" });
    expect(() => openCatalog(root, hv05, entries)).toThrow(StaleRevision);
    const adopted = openCatalog(root, hv05, entries.map((e) => (e.id === "tile" ? { ...e, revision: next } : e)));
    expect(adopted.packages.get("tile")!.bounds.max[1]).toBe(0.2);
  });
  test("missing, altered and foreign profile packages and unknown regions are refused", () => {
    const { root, entries } = tileCatalog();
    expect(() => openCatalog(root, hv05, [{ id: "none", revision: "0", tags: [] }])).toThrow("missing");
    expect(() => openCatalog(root, hv05, [{ ...entries[1]!, joins: { family: "wall", west: "nowhere" } }])).toThrow("no region");
    writePackage(root, "iso", { min: [-1, 0, -1], max: [1, 1, 1] }, { profile: { elevationDegrees: 35 } });
    expect(profileProblems(readPackage(join(root, "iso"), "iso"), hv05).join()).toContain("elevation");
    writeFileSync(join(root, "wall", "manifest.json"), "{}");
    expect(() => openCatalog(root, hv05, entries)).toThrow("does not match");
  });
  test("paths cannot leave their root", () => {
    for (const path of ["../x", "a/../b", "/x", "c:/x", "a\\b", ""]) expect(() => confined(path)).toThrow("unsafe");
  });
});

describe("composition", () => {
  test("is deterministic and refuses unknown maps, roles and placements", () => {
    const { catalog } = tileCatalog();
    expect(digestOf(compose(catalog).resolve())).toBe(digestOf(compose(catalog).resolve()));
    const s = compose(catalog);
    s.physical("keep", "bad", "wall", { vision: "absent", movement: null }, { u: 1, n: 1, y: 0 });
    expect(() => s.resolve()).toThrow("no ground map");
    const t = compose(catalog);
    t.physical("keep", "bad", "wall", { vision: null }, { u: 1, n: 1, y: 0 });
    expect(() => t.resolve()).toThrow("not declared");
    expect(() => compose(catalog).place("yard", "t0", "tile", { u: 0, n: 0, y: 0 })).toThrow("twice");
    expect(() => compose(catalog).place("yard", "x", "nothing", { u: 0, n: 0, y: 0 })).toThrow("not in the catalog");
  });
  test("family interfaces are checked against placed frames", () => {
    const { catalog } = tileCatalog();
    const run = (gap: number) => {
      const s = compose(catalog);
      checkRun(s, catalog, "run", [s.place("keep", "a", "wall", { u: 11, n: 2, y: 0 }), s.place("keep", "b", "wall", { u: 13 + gap, n: 2, y: 0 })]);
      return s.resolve().constraints[0]!.satisfied;
    };
    expect(run(0)).toBe(true);
    expect(run(0.5)).toBe(false);
  });
  test("transition tiles cover every corner case but diagonals", () => {
    expect(transitionOf(true, false, true, false)).toEqual({ kind: "straight", turn: 0 });
    expect(transitionOf(true, false, false, false)).toEqual({ kind: "corner", turn: 0 });
    expect(transitionOf(false, true, true, true)).toEqual({ kind: "inner", turn: 0 });
    expect(transitionOf(true, false, false, true)).toBeUndefined();
  });
});

describe("materialization", () => {
  const { catalog } = tileCatalog();
  const declaration = () => materialize(compose(catalog).resolve(), "yard");

  test("recomposition keeps edits and protected placements and touches nothing else", () => {
    const held = declaration();
    held.placements[0]!.u += 1;
    const protect = new Set([held.placements[1]!.id]);
    const generated = compose(catalog, 6).resolve();
    for (const i of [0, 1]) generated.placements.find((p) => p.id === held.placements[i]!.id)!.n += 0.5;
    const { declaration: next, report } = recompose(held, generated, { protect });
    expect(report.conflicts.map((c) => c.id).sort()).toEqual([held.placements[0]!.id, held.placements[1]!.id].sort());
    expect(report.added).toHaveLength(2);
    expect(report.unchanged).toBe(2);
    expect(next.placements.find((p) => p.id === held.placements[0]!.id)!.u).toBe(held.placements[0]!.u);
  });
  test("bounds limit what may change, and a declaration replaces the generator", () => {
    const held = declaration();
    const { report } = recompose(held, compose(catalog, 6).resolve(), { bounds: () => false });
    expect(report.added).toHaveLength(0);
    expect(report.outOfBounds).toBeGreaterThan(0);
    const s = new Composer("test", catalog, origin, { width: 20, height: 20 }, [{ ...held, placements: held.placements.slice(0, 2) }]);
    s.region("yard", "yard", Shape.rect(0, 0, 10, 10));
    s.place("yard", "generated", "tile", { u: 1, n: 1, y: 0 });
    expect(s.resolve().placements.map((p) => p.id)).toEqual(held.placements.slice(0, 2).map((p) => p.id));
  });
});

describe("export", () => {
  test("writes a self contained manifest with byte identical packages, deterministically", () => {
    const { root, catalog } = tileCatalog();
    const out = scratch(), target = join(out, "scene");
    const first = exportScene(compose(catalog).resolve(), catalog, target);
    const before = tree(target);
    exportScene(compose(catalog).resolve(), catalog, target);
    expect(tree(target)).toEqual(before);
    expect(first.packages).toBe(2);
    for (const [path, digest] of Object.entries(tree(join(root, "tile")))) expect(before[`packages/tile/${path}`]).toBe(digest);
    const manifest = JSON.parse(readFileSync(join(target, "manifest.json"), "utf8"));
    expect(manifest.schemaVersion).toBe(3);
    expect(manifest.physicalPlacements[0]).toMatchObject({ x: 1500, y: 0, z: -500 });
    expect(existsSync(`${target}.staging`)).toBe(false);
  });
  test("an unmet hard constraint or a changed source leaves the previous export", () => {
    const { root, catalog } = tileCatalog();
    const target = join(scratch(), "scene");
    exportScene(compose(catalog).resolve(), catalog, target);
    const before = tree(target);
    const s = compose(catalog);
    s.require("hard", "impossible", false, "by construction");
    expect(() => exportScene(s.resolve(), catalog, target)).toThrow("unsatisfied");
    writeFileSync(join(root, "tile", "manifest.json"), "{}");
    expect(() => exportScene(compose(catalog).resolve(), catalog, target)).toThrow();
    expect(tree(target)).toEqual(before);
  });
  test("an asset outside the catalog cannot be exported", () => {
    const { catalog } = tileCatalog();
    const scene = compose(catalog).resolve();
    scene.placements[0]!.asset = "../escape";
    expect(() => manifestOf(scene, catalog) && exportScene(scene, catalog, join(scratch(), "x"))).toThrow();
  });
});
