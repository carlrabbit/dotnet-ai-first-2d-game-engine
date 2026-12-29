/**
 * Kōʻele settlement, about 100 m square: a graded settlement floor, a road and walk, building pads, a
 * protected grove, a walled yard with an opening, a movement only hedge, a raised terrace reached by one
 * authored connection, and a garden region that can be materialized and recomposed.
 *
 * The road's direction follows the mapped highway; its placement, the lots and every planting are
 * authored fiction, not a record of the settlement.
 */
import { packageOf } from "../src/catalog.ts";
import { Shape } from "../src/geometry.ts";
import { distribute, footprint, meets, regionAt, supportedBy } from "../src/place.ts";
import { Composer, type Placement, type Resolved } from "../src/scene.ts";
import { elevationGrid, siteFacts } from "../src/site.ts";
import { variant, type Example } from "./common.ts";

const origin = { east: 16_580, north: 15_360 };
const extent = { width: 100, height: 100 };
const lots = [[11, 3], [11, 17], [3, 8]] as const; // tile column and row of each 8 m lot

export const settlement: Example = {
  name: "settlement",
  origin,
  extent,
  compose({ atlas, catalog, atlasDigest, materialized }, options = {}) {
    const s = new Composer("settlement", catalog, origin, extent, materialized);
    s.basedOn(atlasDigest);
    for (const fact of siteFacts(atlas, origin, extent.width, extent.height)) s.fact(fact);
    const pack = (id: string) => packageOf(catalog, id);

    // Grading: the whole floor is levelled to the mean of the observed relief. Recorded, not hidden.
    const all = Shape.rect(0, 0, 100, 100);
    const before = elevationGrid(atlas, origin, 100, 100, 5);
    const observed = before.measure();
    const graded = elevationGrid(atlas, origin, 100, 100, 5).flatten("settlement-grade", all);
    let largest = 0;
    before.values.forEach((v, i) => { if (before.kinds[i]! >= 2) largest = Math.max(largest, Math.abs(v - graded.values[i]!)); });
    s.fact(`interpretation: floor graded to ${observed.mean?.toFixed(1)} m (game y 0); largest change to the elevation model ${largest.toFixed(1)} m`);
    s.require("preference", "grading stays within 3 m of the elevation model", largest <= 3, `largest change ${largest.toFixed(1)} m`);

    s.region("lawn", "graded settlement floor", all);
    s.region("road", "road and verge", Shape.rect(28, 0, 36, 100));
    s.region("walk", "walk beside the road", Shape.rect(36, 0, 38, 100));
    s.region("lots", "building pads", Shape.union(lots.map(([c, r]) => Shape.rect(c * 4, r * 4, c * 4 + 8, r * 4 + 8))));
    s.region("terrace", "raised terrace and stair", Shape.rect(60, 52, 72, 60));
    s.region("yard", "walled yard with an opening", Shape.rect(44, 28, 58, 32));
    s.region("hedge", "planted barrier: movement only", Shape.rect(43, 45, 57, 47));
    const grove = s.region("grove", "protected shade grove", Shape.rect(72, 72, 92, 92), true);
    s.region("gardens", "planted gardens", Shape.rect(60, 16, 92, 40));

    const grass = (region: string, slot: string, u: number, n: number) =>
      s.place(region, slot, `ground_grass_${variant(Math.floor(u / 2), 49 - Math.floor(n / 2))}`, { u, n, y: 0 });
    for (let j = 0; j < 25; j++) {
      s.place("road", `segment-${String(j).padStart(2, "0")}`, "road_ns", { u: 32, n: j * 4 + 2, y: 0 });
      for (let i = 0; i < 25; i++) {
        const u = i * 4 + 2, n = j * 4 + 2;
        if (i === 7 || i === 8) continue;
        if (i === 9) {
          for (const k of [0, 1]) {
            s.place("walk", `slab-${j}-${k}`, "walk_ns", { u: 37, n: j * 4 + 1 + k * 2, y: 0 });
            grass("lawn", `edge-${j}-${k}`, 39, j * 4 + 1 + k * 2);
          }
        } else if (lots.some(([c, r]) => (i === c || i === c + 1) && (j === r || j === r + 1))) s.place("lots", `pad-${i}-${j}`, "pad_400", { u, n, y: 0 });
        else if (i === 16 && j === 13) { grass("terrace", "foot-a", u + 1, n + 1); grass("terrace", "foot-b", u - 1, n - 1); grass("terrace", "foot-c", u + 1, n - 1); }
        else if (j === 14 && i >= 15 && i <= 17) continue;
        else s.place("lawn", `tile-${i}-${j}`, "ground_grass_400", { u, n, y: 0 });
      }
    }

    // Terrace: three 4 m modules one metre up, one stair, one explicit connection between contexts.
    const modules: Placement[] = [62, 66, 70].map((u, k) => s.place("terrace", `module-${k}`, "terrace_400", { u, n: 58, y: 0 }));
    for (const m of modules) {
      s.solid(m, "wall", { vision: "wall", movement: "wall" });
      s.solid(m, "fill", { vision: "fill", movement: "fill" });
    }
    // Modules that only share a face leave it open to a segment along it: overlap each joint explicitly.
    for (const u of [64, 68]) {
      s.physical("terrace", `joint-wall-${u}`, "terrace_400", { vision: "wall", movement: "wall" }, { u, n: 58, y: 0 });
      s.physical("terrace", `joint-fill-${u}`, "terrace_400", { vision: "fill", movement: "fill" }, { u, n: 58, y: 0 });
    }
    const stair = s.place("terrace", "stair", "stair_paved_100", { u: 65, n: 55, y: 0 });
    s.require("hard", "the stair meets a produced support of the terrace edge", ({ placements }) => {
      const flight = placements.get(stair.id), module = placements.get(modules[1]!.id);
      if (!flight || !module) return { satisfied: false, detail: "the stair or the module is missing" };
      const top = regionAt(pack(flight.asset), flight, "upper"), edge = regionAt(pack(module.asset), module, "upper_front");
      return { satisfied: meets({ ...top, u: edge.u }, edge) && !!supportedBy(top, [module], pack), detail: `stair top ${top.n} m ${top.y} m, edge ${edge.n} m ${edge.y} m` };
    });

    // Walled yard: 2 m wall modules with one left out.
    const present = [0, 1, 2, 3, 4, 5].filter((k) => k !== (options.yardOpening ?? 3));
    const walls: Placement[] = present.map((k) => s.place("yard", `wall-${k}`, "wall_straight", { u: 45 + k * 2, n: 30, y: 0 }));
    for (const w of walls) {
      s.solid(w, "wall", { vision: "wall", movement: "wall" });
      s.solid(w, "fill", { vision: "fill", movement: "fill" });
      s.obstacle(w, "floor", 0.1);
    }
    for (const u of present.filter((k) => present.includes(k + 1)).map((k) => 46 + k * 2)) {
      s.physical("yard", `joint-wall-${u}`, "wall_straight", { vision: "wall", movement: "wall" }, { u, n: 30, y: 0 });
      s.physical("yard", `joint-fill-${u}`, "wall_straight", { vision: "fill", movement: "fill" }, { u, n: 30, y: 0 });
    }
    const hedge: Placement[] = Array.from({ length: 13 }, (_, k) => s.place("hedge", `shrub-${k}`, "shrub_dry_b", { u: 44 + k, n: 46, y: 0 }));
    for (const h of hedge) {
      s.solid(h, "stem", { vision: null, movement: "wood" });
      s.obstacle(h, "floor", 0.1, { half: [0.5, 0.5] });
    }

    ([[78, 78], [86, 84], [78, 87]] as const).forEach(([u, n], i) => {
      const tree = s.place("grove", `tree-${i}`, "tree_shade", { u, n, y: 0 });
      s.solid(tree, "trunk", { vision: "wood", movement: "wood" });
      s.obstacle(tree, "floor", 0.1, { radius: 0.8 });
    });
    const pads = Shape.union(lots.map(([c, r]) => Shape.rect(c * 4, r * 4, c * 4 + 8, r * 4 + 8)));
    const among = ({ placements }: Resolved, regions: string[]) => [...placements.values()].filter((p) => regions.includes(p.region) && !p.asset.startsWith("ground_"));
    s.require("protection", "nothing is built in the protected grove", (resolved) => {
      const built = Shape.union(among(resolved, ["road", "lots", "yard", "terrace"]).map((p) => footprint(pack(p.asset), p)));
      return { satisfied: built.intersection(grove).isEmpty, detail: `${built.intersection(grove).area.toFixed(1)} m² of construction inside` };
    });
    s.require("hard", "building lots are clear of the yard, hedge and terrace", (resolved) => {
      const clashes = among(resolved, ["yard", "hedge", "terrace"]).filter((p) => !footprint(pack(p.asset), p).intersection(pads).isEmpty).map((p) => p.id);
      return { satisfied: clashes.length === 0, detail: clashes.join(", ") || "no overlap" };
    });

    const garden = Shape.rect(62, 18, 90, 38);
    const shrubs = distribute(garden, options.gardenShrubs ?? 8, 5, `settlement/garden-shrubs${options.gardenSeed ?? ""}`);
    shrubs.forEach(([u, n], i) => s.place("gardens", `shrub-${String(i).padStart(2, "0")}`, i % 2 ? "shrub_dry_a" : "shrub_dry_b", { u, n, y: 0 }));
    distribute(garden.difference(Shape.union(shrubs.map(([u, n]) => Shape.circle(u, n, 1.5)))), options.gardenTufts ?? 30, 2, "settlement/garden-tufts")
      .forEach(([u, n], i) => s.place("gardens", `tuft-${String(i).padStart(2, "0")}`, i % 2 ? "grass_dry_a" : "grass_dry_b", { u, n, y: 0 }));

    s.material("ground", "asphalt", Shape.rect(29, 0, 35, 100));
    s.material("ground", "verge", Shape.union([Shape.rect(28, 0, 29, 100), Shape.rect(35, 0, 36, 100)]));
    s.material("ground", "paving", Shape.union([Shape.rect(36, 0, 38, 100), ...lots.map(([c, r]) => Shape.rect(c * 4, r * 4, c * 4 + 8, r * 4 + 8))]));
    s.material("ground", "grass", all.difference(Shape.rect(28, 0, 38, 100))
      .difference(Shape.union(lots.map(([c, r]) => Shape.rect(c * 4, r * 4, c * 4 + 8, r * 4 + 8))))
      .difference(Shape.rect(60, 56, 72, 60)));
    s.material("deck", "paving", Shape.rect(60.5, 56.5, 71.5, 60));

    s.domain("floor", "ground", all.difference(Shape.rect(60, 56, 72, 60).buffer(0.1)));
    s.domain("top", "deck", Shape.rect(60.5, 56.5, 71.5, 59.5));
    s.connect("stair", { context: "ground", u: 65, n: 53, y: 0 }, { context: "deck", u: 65, n: 58, y: 1 });
    s.walker({ name: "resident", domains: ["floor", "top"], connections: ["stair"], radius: 30 });
    s.walker({ name: "cart", domains: ["floor", "top"], connections: [], radius: 40 });
    const yard = { context: "ground", u: 50, n: 24 }, deck = { context: "deck", u: 68, n: 58 };
    s.route({ name: "resident reaches the terrace by the stair", walker: "resident", from: yard, to: deck, expect: "Success" });
    s.route({ name: "a walker without the stair connection cannot", walker: "cart", from: yard, to: deck, expect: "Unreachable" });
    s.route({ name: "through or around the yard wall", walker: "resident", from: yard, to: { context: "ground", u: 50, n: 38 }, expect: "Success" });
    s.route({ name: "around the hedge", walker: "resident", from: { context: "ground", u: 50, n: 40 }, to: { context: "ground", u: 50, n: 52 }, expect: "Success" });
    s.route({ name: "the hedge line itself is not walkable", walker: "resident", from: yard, to: { context: "ground", u: 50, n: 46 }, expect: "InvalidGoal" });
    const line = (name: string, u: number, south: number, north: number, y: number, blocked: boolean, role = "vision") =>
      s.sight({ name, role, from: { u, n: south, y }, to: { u, n: north, y }, blocked });
    line("the yard wall blocks low sight", 47, 26, 34, 0.5, true);
    line("a joint between wall modules is closed", 46, 26, 34, 0.5, true);
    line("sight passes through the opening", 51, 26, 34, 0.5, false);
    line("sight passes over the wall", 47, 26, 34, 1.8, false);
    line("the hedge does not block sight", 50, 43, 49, 0.5, false);
    line("the hedge does block movement geometry", 50, 43, 49, 0.5, true, "movement");
    line("the terrace blocks low sight", 68, 52, 62, 0.5, true);
    line("sight passes above the terrace", 68, 52, 62, 1.6, false);
    return s.resolve();
  },
};
