/** A materialized region with physics and obstacles stays authoritative against its generator. */
import { describe, expect, test } from "bun:test";
import { Shape } from "../src/geometry.ts";
import { materialize, recompose, type MaterializedRegion } from "../src/materialize.ts";
import { Composer } from "../src/scene.ts";
import { tileCatalog, writePackage } from "./fixtures.ts";
import { hv05, openCatalog } from "../src/catalog.ts";

const { root, entries, catalog } = tileCatalog();
const solid = { vision: "solid", movement: "solid" };
const size = { width: 20, height: 20 };

/** Two walls with their physics and cuts, and one seam body with no visual. */
function compose(options: { offset?: number; count?: number; margin?: number; materialized?: MaterializedRegion[]; assets?: typeof catalog } = {}) {
  const s = new Composer("test", options.assets ?? catalog, { east: 0, north: 0 }, size, options.materialized);
  s.region("yard", "yard", Shape.rect(0, 0, 20, 20));
  s.domain("floor", "ground", Shape.rect(0, 0, 20, 20));
  const walls = Array.from({ length: options.count ?? 2 }, (_, i) => s.place("yard", `wall-${i}`, "wall", { u: 4 + i * 6 + (options.offset ?? 0), n: 5, y: 0 }));
  for (const wall of walls) {
    s.solid(wall, "body", solid);
    s.obstacle(wall, "floor", options.margin ?? 0.1);
  }
  s.physical("yard", "seam", "wall", solid, { u: 7 + (options.offset ?? 0), n: 5, y: 0 });
  s.require("hard", "the far half stays clear", ({ placements }) => {
    const inside = [...placements.values()].filter((p) => p.n > 10).map((p) => p.id);
    return { satisfied: inside.length === 0, detail: inside.join(", ") };
  });
  return s;
}

const declared = () => materialize(compose().resolve(), "yard");

describe("materialized authority", () => {
  test("a changed or emptied generator does not alter placements, physics or walkable area", () => {
    const held = declared();
    const expected = compose().resolve();
    for (const change of [{ offset: 1, margin: 0.4 }, { count: 0 }, { count: 4 }]) {
      const scene = compose({ ...change, materialized: [held] }).resolve();
      expect(scene.placements).toEqual(expected.placements);
      expect(scene.physical).toEqual(expected.physical);
      expect(scene.domains).toEqual(expected.domains);
    }
  });
  test("a manual edit moves physics and cuts with it and is judged by the constraints", () => {
    const held = declared();
    held.placements[0]!.n = 15;
    const scene = compose({ materialized: [held] }).resolve();
    expect(scene.physical.find((c) => c.of === "yard/wall-0")!.n).toBe(15);
    expect(scene.domains).not.toEqual(compose().resolve().domains);
    expect(scene.constraints.filter((c) => !c.satisfied).map((c) => c.name)).toEqual(["the far half stays clear"]);
    held.placements[0]!.n = 25;
    expect(compose({ materialized: [held] }).resolve().constraints.find((c) => c.name.includes("within the site"))!.satisfied).toBe(false);
  });
  test("ambiguous ownership is refused", () => {
    const held = declared();
    const resolve = (materialized: MaterializedRegion[]) => () => compose({ materialized }).resolve();
    expect(resolve([held, held])).toThrow("twice");
    expect(resolve([{ ...held, placements: [...held.placements, held.placements[0]!] }])).toThrow("twice");
    expect(resolve([{ ...held, physical: [...held.physical!, ...held.physical!] }])).toThrow("twice");
    expect(resolve([{ ...held, physical: [{ ...held.physical![0]!, id: "other/seam" }] }])).toThrow("does not belong");
    expect(resolve([{ ...held, region: "gone" }])).toThrow("no longer exists");
  });
  test("an adopted asset revision is validated and reported as stale until recomposed", () => {
    const held = declared();
    const revision = writePackage(root, "wall", { min: [-1, 0, -0.5], max: [1, 1.2, 0.5] },
      { regions: [["start", "attachment_frame", [-1, 0, 0]], ["end", "attachment_frame", [1, 0, 0]]] });
    const assets = openCatalog(root, hv05, entries.map((e) => (e.id === "wall" ? { ...e, revision } : e)));
    const scene = compose({ materialized: [held], assets }).resolve();
    expect(scene.constraints.filter((c) => !c.satisfied)).toMatchObject([{ kind: "preference", detail: "wall" }]);
    held.placements[0]!.n += 1;
    const next = recompose(held, compose({ assets }).resolve(), {});
    expect(next.declaration.inputs.assets.wall).toBe(held.inputs.assets.wall!);
    expect(next.report.conflicts.map((c) => c.id)).toEqual(["yard/wall-0"]);
  });
  test("a changed atlas is reported and provenance stays while content is unresolved", () => {
    const held = declared();
    const at = (atlas: string, materialized?: MaterializedRegion[]) => {
      const s = compose({ materialized });
      s.basedOn(atlas);
      return s.resolve();
    };
    const made = materialize(at("first"), "yard");
    const unmet = (atlas: string, declaration: MaterializedRegion) => at(atlas, [declaration]).constraints.filter((c) => !c.satisfied);
    expect(unmet("first", made)).toEqual([]);
    expect(unmet("second", made)).toMatchObject([{ kind: "preference", name: expect.stringContaining("atlas") }]);
    expect(at("second", [made]).placements).toEqual(at("first").placements);
    expect(made.inputs.atlas).toBe("first");

    made.placements[0]!.n += 1;
    const generated = compose({ margin: 0.3 });
    generated.basedOn("second");
    const kept = recompose(made, generated.resolve(), {});
    expect(kept.report.conflicts.map((c) => c.id)).toEqual(["yard/wall-0"]);
    expect(kept.declaration.inputs.atlas).toBe("first");
    expect(unmet("second", kept.declaration)).toHaveLength(1);
    expect(held.inputs.atlas).toBe("none");
  });
  test("generator changes and deletions are reported and unaffected content is preserved", () => {
    const held = declared();
    const changed = recompose(held, compose({ margin: 0.3 }).resolve(), {});
    expect(changed.report.updated).toEqual(["yard/wall-0", "yard/wall-1"]);
    expect(changed.report.unchanged).toBe(1);
    const deleted = recompose(held, compose({ count: 1 }).resolve(), {});
    expect(deleted.report.removed).toEqual(["yard/wall-1"]);
    expect(deleted.declaration.placements).toEqual([held.placements[0]!]);
    expect(deleted.declaration.physical).toEqual(held.physical);
  });
});
