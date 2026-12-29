import { describe, expect, test } from "bun:test";
import { cpSync, existsSync, mkdirSync, readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { confined, hv05, openCatalog, profileProblems, readPackage, StaleRevision } from "../src/catalog.ts";
import { exportScene, isCompleteExport, manifestOf, recoverExport } from "../src/export.ts";
import { Shape } from "../src/geometry.ts";
import { materialize, recompose } from "../src/materialize.ts";
import { distribute, supportedBy, transitionOf } from "../src/place.ts";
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

describe("physical interfaces", () => {
  const turned: [number, number, number, number] = [0, 1, 0, 0];
  const wall = (end: [number, number, number, number], note: string) => {
    const root = tileCatalog().root;
    const revision = writePackage(root, "bent", { min: [-1, 0, -0.5], max: [1, 1, 0.5] },
      { regions: [["start", "attachment_frame", [-1, 0, 0]], ["end", "attachment_frame", [1, 0, 0], end]], note });
    return { root, entry: { id: "bent", revision, tags: [], joins: { family: "wall", west: "start", east: "end" } } };
  };

  test("a revised package whose interface turned is refused when adopted", () => {
    const good = wall([0, 0, 0, -1], "same rotation, other sign");
    expect(() => openCatalog(good.root, hv05, [good.entry])).not.toThrow();
    const bad = wall(turned, "revised");
    expect(() => openCatalog(bad.root, hv05, [bad.entry])).toThrow("not oriented");
  });
  test("coincident frames that are turned against each other do not join", () => {
    const { catalog } = tileCatalog();
    const s = compose(catalog);
    const run = [s.place("keep", "a", "wall", { u: 11, n: 2, y: 0 }), s.place("keep", "b", "wall", { u: 13, n: 2, y: 0 })];
    // Past catalog adoption, which would refuse it: the placed evidence alone has to catch it.
    const regions = catalog.packages.get("wall")!.regions as Map<string, any>;
    regions.set("start", { ...regions.get("start"), orientation: turned });
    checkRun(s, catalog, "run", run);
    const [result] = s.resolve().constraints;
    expect(result!.satisfied).toBe(false);
    expect(result!.detail).toContain("turned");
  });
  test("support is the face polygon, not its bounds, and other geometry is refused", () => {
    const root = scratch();
    const box = { min: [-1, 0, -1] as [number, number, number], max: [1, 1, 1] as [number, number, number] };
    const face = (vertices: [number, number, number][]) => {
      const revision = writePackage(root, "top", box, { regions: [["top", "support_face", [0, 1, 0], undefined, vertices]], note: JSON.stringify(vertices) });
      return openCatalog(root, hv05, [{ id: "top", revision, tags: [] }]).packages.get("top")!;
    };
    const ground = [{ id: "r/a", region: "r", asset: "top", u: 5, n: 5, y: 0 }];
    const triangle = face([[-1, 1, 1], [1, 1, 1], [-1, 1, -1]]);
    expect(supportedBy({ u: 4.5, n: 4.5, y: 1 }, ground, () => triangle)).toBeDefined();
    expect(supportedBy({ u: 5.8, n: 5.8, y: 1 }, ground, () => triangle)).toBeUndefined();
    const sloped = face([[-1, 0.5, 1], [1, 0.5, 1], [1, 1, -1], [-1, 1, -1]]);
    expect(() => supportedBy({ u: 5, n: 5, y: 1 }, ground, () => sloped)).toThrow("not a horizontal polygon");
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

describe("bounded recomposition", () => {
  const { catalog } = tileCatalog();
  const scene = () => compose(catalog).resolve();
  const west = (u: number) => u < 10;
  const moved = (id: string, u: number | undefined) => {
    const generated = scene();
    if (u === undefined) generated.placements = generated.placements.filter((p) => p.id !== id);
    else generated.placements.find((p) => p.id === id)!.u = u;
    return generated;
  };
  const held = materialize(scene(), "yard");
  const first = held.placements[0]!;
  const after = (result: ReturnType<typeof recompose>) => result.declaration.placements.find((p) => p.id === first.id);

  test("an update needs both ends inside the bounds, in either direction", () => {
    const out = recompose(held, moved(first.id, 12), { bounds: west });
    expect(after(out)).toEqual(first);
    expect(out.report.conflicts).toEqual([{ id: first.id, reason: expect.stringContaining("out of") }]);
    const outside = { ...held, placements: held.placements.map((p) => (p.id === first.id ? materialize(moved(first.id, 12), "yard").placements.find((q) => q.id === p.id)! : p)) };
    const into = recompose(outside, scene(), { bounds: west });
    expect(after(into)!.u).toBe(12);
    expect(into.report.conflicts).toEqual([{ id: first.id, reason: expect.stringContaining("into") }]);
    // Explicit acceptance overwrites an edit, never the bounds.
    const accepted = recompose(held, moved(first.id, 12), { bounds: west, accept: new Set([first.id]) });
    expect(after(accepted)).toEqual(first);
  });
  test("unchanged, removal, addition and accepted edits", () => {
    expect(recompose(held, scene(), { bounds: west }).report.unchanged).toBe(held.placements.length);
    expect(recompose(held, moved(first.id, undefined), { bounds: west }).report.removed).toEqual([first.id]);
    expect(recompose(held, moved(first.id, undefined), { bounds: () => false }).report.removed).toEqual([]);
    const without = { ...held, placements: held.placements.slice(1) };
    expect(recompose(without, scene(), { bounds: west }).report.added).toEqual([first.id]);
    expect(recompose(without, moved(first.id, 12), { bounds: west }).report.added).toEqual([]);
    const edit = { ...held, placements: held.placements.map((p) => (p.id === first.id ? { ...p, n: p.n + 0.5 } : p)) };
    // An edit the generator did not touch simply stands; accepting it gives it up.
    expect(after(recompose(edit, scene(), { bounds: west }))!.n).toBe(first.n + 0.5);
    expect(after(recompose(edit, scene(), { bounds: west, accept: new Set([first.id]) }))).toEqual(first);
  });
  test("retained content keeps the provenance it was declared with", () => {
    const generated = scene();
    generated.inputs = { atlas: "new", assets: { ...generated.inputs.assets, tile: "new" } };
    const stale = { ...held, placements: held.placements.map((p) => (p.id === first.id ? { ...p, n: p.n + 0.5 } : p)) };
    const kept = recompose(stale, generated, {});
    expect(kept.declaration.inputs).toEqual({ atlas: held.inputs.atlas, assets: { ...generated.inputs.assets, tile: held.inputs.assets.tile! } });
    expect(recompose(held, generated, {}).declaration.inputs).toEqual(generated.inputs);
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
  test("an interrupted replacement recovers the last whole export", () => {
    const { catalog } = tileCatalog();
    const target = join(scratch(), "scene"), previous = `${target}.previous`, staging = `${target}.staging`;
    const scene = () => compose(catalog).resolve();
    const unmet = () => {
      const s = compose(catalog);
      s.require("hard", "impossible", false, "by construction");
      return s.resolve();
    };
    exportScene(scene(), catalog, target);
    const whole = tree(target);
    expect(isCompleteExport(target)).toBe(true);

    // Previous only: restored even though the next export then fails.
    renameSync(target, previous);
    expect(() => exportScene(unmet(), catalog, target)).toThrow("unsatisfied");
    expect(tree(target)).toEqual(whole);
    expect(existsSync(previous)).toBe(false);

    // A broken target beside the previous one: the previous one wins.
    cpSync(target, previous, { recursive: true });
    rmSync(join(target, "manifest.json"));
    recoverExport(target);
    expect(tree(target)).toEqual(whole);

    // A whole target beside a previous one, and an incomplete stage.
    cpSync(target, previous, { recursive: true });
    mkdirSync(staging);
    writeFileSync(join(staging, "manifest.json"), "{");
    exportScene(scene(), catalog, target);
    expect(tree(target)).toEqual(whole);
    expect(existsSync(previous) || existsSync(staging)).toBe(false);

    // Neither whole: nothing is destroyed.
    cpSync(target, previous, { recursive: true });
    rmSync(join(target, "manifest.json"));
    rmSync(join(previous, "manifest.json"));
    expect(() => recoverExport(target)).toThrow("neither");
    expect(existsSync(target) && existsSync(previous)).toBe(true);
  });
  test("an asset outside the catalog cannot be exported", () => {
    const { catalog } = tileCatalog();
    const scene = compose(catalog).resolve();
    scene.placements[0]!.asset = "../escape";
    expect(() => manifestOf(scene, catalog) && exportScene(scene, catalog, join(scratch(), "x"))).toThrow();
  });
});
