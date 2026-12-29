/**
 * Dry hillside in the Hīʻi Flats vicinity, about 60 m square. Intent: one south facing basalt escarpment
 * between a lower slope and an upper bench, one accessible stepped path, cliffs otherwise excluded.
 *
 * Geographic adaptation (authored, not measured): the atlas slope of some metres is compressed into one
 * 2 m step, placed where the elevation model crosses its median. There is no terrain heightfield.
 */
import { packageOf } from "../src/catalog.ts";
import { Shape } from "../src/geometry.ts";
import { distribute, regionAt, supportedBy } from "../src/place.ts";
import { Composer, type Placement } from "../src/scene.ts";
import { elevationGrid, siteFacts } from "../src/site.ts";
import { checkRun, type Example } from "./common.ts";

const origin = { east: 18_596, north: 12_004 };
const extent = { width: 60, height: 60 };

export const hillside: Example = {
  name: "hillside",
  origin,
  extent,
  compose({ atlas, catalog, atlasDigest, materialized }, options = {}) {
    const s = new Composer("hillside", catalog, origin, extent, materialized);
    s.basedOn(atlasDigest);
    for (const fact of siteFacts(atlas, origin, extent.width, extent.height)) s.fact(fact);
    const pack = (id: string) => packageOf(catalog, id);

    const dem = elevationGrid(atlas, origin, extent.width, extent.height, 4);
    const aspect = dem.aspect();
    s.require("preference", "downslope matches the produced cliff facing (south)", aspect !== undefined && Math.abs(aspect - 180) <= 45,
      `elevation model falls toward bearing ${aspect?.toFixed(0) ?? "unknown"}`);
    const heights = Array.from(dem.values).filter((_, i) => dem.kinds[i]! >= 2).sort((a, b) => a - b);
    const median = heights[heights.length >> 1]!;
    // The escarpment is one straight course: the middle of the columns' first row above the median.
    const firstAbove = Array.from({ length: dem.columns }, (_, c) => {
      for (let r = 0; r < dem.rows; r++) { const x = dem.at(...dem.centre(c, r)); if ("value" in x && x.value >= median) return r; }
      return dem.rows;
    }).sort((a, b) => a - b);
    const cliffRow = Math.min(10, Math.max(5, options.cliffRow ?? firstAbove[firstAbove.length >> 1]!));
    const cliffN = cliffRow * 4 + 2;
    s.fact(`interpretation: escarpment at ${cliffN} m north of the site origin, from the ${median.toFixed(0)} m contour; one 2 m step stands for the slope`);

    s.region("slope", "lower dry slope", Shape.rect(0, 0, 60, cliffRow * 4));
    s.region("escarpment", "basalt escarpment", Shape.rect(0, cliffRow * 4, 60, cliffRow * 4 + 4));
    s.region("bench", "upper bench", Shape.rect(4, cliffRow * 4 + 4, 56, 60));
    s.region("flanks", "slopes beside the escarpment", Shape.union([Shape.rect(0, cliffRow * 4 + 4, 4, 60), Shape.rect(56, cliffRow * 4 + 4, 60, 60)]));

    // Ground: earth throughout. The very stony surface and dry shrub cover (facts above) are shown by rock
    // outcrops, boulders, shrubs and tufts rather than by square patches of another material.
    for (let i = 0; i < 15; i++) for (let row = 0; row < cliffRow; row++) s.place("slope", `ground-${i}-${row}`, "ground_earth_400", { u: i * 4 + 2, n: row * 4 + 2, y: 0 });
    for (const i of [0, 14]) for (let row = cliffRow + 1; row < 15; row++) s.place("flanks", `ground-${i}-${row}`, "ground_earth_400", { u: i * 4 + 2, n: row * 4 + 2, y: 0 });
    s.material("ground", "earth", Shape.union([Shape.rect(0, 0, 60, cliffRow * 4), Shape.rect(0, cliffRow * 4 + 4, 4, 60), Shape.rect(56, cliffRow * 4 + 4, 60, 60)]));

    // Escarpment modules, west to east.
    const run: Placement[] = [];
    for (let i = 0; i < 15; i++) {
      const asset = i === 0 ? "cliff_end_left" : i === 14 ? "cliff_end_right" : i === 7 ? "cliff_path" : i % 2 ? "cliff_a" : "cliff_b";
      const module = s.place("escarpment", `section-${String(i).padStart(2, "0")}`, asset, { u: i * 4 + 2, n: cliffN, y: 0 });
      run.push(module);
      s.solid(module, "face", { vision: "rockface", movement: "rockface" });
      s.solid(module, "back", { vision: "plateau", movement: "plateau" });
    }
    checkRun(s, catalog, "escarpment sections meet", run);
    // Two contributions that only share a face leave that face clear to a segment along it. An explicit
    // half module overlap closes every joint without touching the visuals.
    for (let i = 1; i < 15; i++)
      s.physical("escarpment", `seam-${String(i).padStart(2, "0")}`, "cliff_a", { vision: "rockface", movement: "rockface" }, { u: i * 4, n: cliffN, y: 0 });

    const benchTiles: Placement[] = [];
    for (let i = 1; i < 14; i++)
      for (let row = cliffRow + 1; row < 15; row++) {
        const block = s.place("bench", `block-${i}-${row}`, (i + row) % 3 === 0 ? "plateau_fill_200_b" : "plateau_fill_200", { u: i * 4 + 2, n: row * 4 + 2, y: 0 });
        benchTiles.push(block);
        s.solid(block, "mass", { vision: "mass", movement: "mass" });
      }
    s.material("upper", "earth", Shape.rect(4, cliffRow * 4 + 4, 56, 60));

    // Navigation: the lower slope and the bench are separate contexts joined only by the stepped path.
    s.domain("slope", "ground", Shape.rect(0, 0, 60, cliffN - 2));
    s.domain("bench", "upper", Shape.rect(4, cliffN + 0.4, 56, 60));
    const path = run[7]!;
    const foot = regionAt(pack("cliff_path"), path, "path_lower"), head = regionAt(pack("cliff_path"), path, "path_upper");
    s.require("hard", "the path spans both levels where the connection is", ({ placements }) => {
      const p = placements.get(path.id);
      if (!p) return { satisfied: false, detail: "the path module is missing" };
      const low = regionAt(pack(p.asset), p, "path_lower"), high = regionAt(pack(p.asset), p, "path_upper");
      return { satisfied: Math.abs(low.y) < 0.01 && Math.abs(high.y - 2) < 0.01 && Math.abs(low.u - foot.u) < 0.01 && Math.abs(high.u - head.u) < 0.01,
        detail: `path frames at u ${low.u} height ${low.y} and u ${high.u} height ${high.y}` };
    });
    s.connect("stair", { context: "ground", u: foot.u, n: cliffN - 3, y: 0 }, { context: "upper", u: head.u, n: cliffN + 3, y: 2 });

    // Rocks and shrubs. Named features carry the sight demonstrations; the rest is seeded scatter.
    const solidRock = (slot: string, asset: string, u: number, n: number) => {
      const p = s.place("slope", slot, asset, { u, n, y: 0 });
      s.solid(p, "rock", { vision: "rock", movement: "rock" });
      s.obstacle(p, "slope", 0.1);
      return p;
    };
    const shrub = (slot: string, asset: string, u: number, n: number) => {
      const p = s.place("slope", slot, asset, { u, n, y: 0 });
      s.solid(p, "stem", { vision: null, movement: "wood" });
      s.obstacle(p, "slope");
      return p;
    };
    solidRock("sentinel-rock", "boulder_large", 14, 10);
    shrub("sentinel-shrub", "shrub_dry_a", 40, 10);
    const free = Shape.rect(3, 3, 57, cliffN - 5)
      .difference(Shape.rect(path.u - 4, 0, path.u + 4, cliffN))
      .difference(Shape.circle(14, 10, 4)).difference(Shape.circle(40, 10, 4));
    const outcrops = distribute(free.buffer(-2), 4, 12, "hillside/outcrops");
    outcrops.forEach(([u, n], i) => {
      const p = s.place("slope", `outcrop-${i}`, i % 2 ? "shelf_low" : "shelf_long", { u, n, y: 0 });
      s.solid(p, "rock", { vision: "mass", movement: "mass" });
      s.obstacle(p, "slope", 0.1);
    });
    const rocks = distribute(free.difference(Shape.union(outcrops.map(([u, n]) => Shape.circle(u, n, 4)))), 9, 6, "hillside/rocks");
    rocks.forEach(([u, n], i) => solidRock(`rock-${i}`, i % 3 === 0 ? "boulder_medium" : "boulder_small", u, n));
    const scrubland = free.difference(Shape.union([...rocks.map(([u, n]) => Shape.circle(u, n, 2.5)), ...outcrops.map(([u, n]) => Shape.circle(u, n, 4))]));
    distribute(scrubland, 10, 5, "hillside/shrubs").forEach(([u, n], i) => shrub(`shrub-${i}`, i % 2 ? "shrub_dry_a" : "shrub_dry_b", u, n));
    distribute(scrubland.difference(Shape.circle(40, 10, 5)), 24, 2.5, "hillside/tufts").forEach(([u, n], i) =>
      s.place("slope", `tuft-${i}`, i % 2 ? "grass_dry_a" : "grass_dry_b", { u, n, y: 0 }));
    const crown = s.place("bench", "lookout-tree", "tree_dryland", { u: 30, n: 52, y: 2 });
    s.require("hard", "the lookout tree stands on a produced support", ({ placements }) => {
      const tree = placements.get(crown.id);
      const below = benchTiles.flatMap((t) => placements.get(t.id) ?? []);
      return { satisfied: !!tree && !!supportedBy(tree, below, pack), detail: "support face of a plateau block" };
    });

    s.walker({ name: "hiker", domains: ["slope", "bench"], connections: ["stair"], radius: 30 });
    s.walker({ name: "grazer", domains: ["slope", "bench"], connections: [], radius: 30 });
    const low = { context: "ground", u: 30, n: 4 }, high = { context: "upper", u: 30, n: cliffN + 8 };
    s.route({ name: "hiker climbs by the path", walker: "hiker", from: low, to: high, expect: "Success" });
    s.route({ name: "without the path connection the bench is unreachable", walker: "grazer", from: low, to: high, expect: "Unreachable" });
    s.route({ name: "the cliff itself is excluded", walker: "hiker", from: low, to: { context: "ground", u: 18, n: cliffN }, expect: "InvalidGoal" });
    const across = (name: string, u: number, y: number, blocked: boolean) =>
      s.sight({ name, role: "vision", from: { u, n: cliffN - 5, y }, to: { u, n: cliffN + 5, y }, blocked });
    across("the cliff blocks low sight", 18, 1.2, true);
    across("sight passes above the cliff", 18, 3.6, false);
    across("a joint between sections is closed", 16, 1.2, true);
    s.sight({ name: "the large rock blocks crouched sight", role: "vision", from: { u: 14, n: 6, y: 0.6 }, to: { u: 14, n: 14, y: 0.6 }, blocked: true });
    s.sight({ name: "sight passes over the rock", role: "vision", from: { u: 14, n: 6, y: 2.2 }, to: { u: 14, n: 14, y: 2.2 }, blocked: false });
    s.sight({ name: "a shrub does not block sight", role: "vision", from: { u: 40, n: 6, y: 0.5 }, to: { u: 40, n: 14, y: 0.5 }, blocked: false });
    s.sight({ name: "a shrub does block movement geometry", role: "movement", from: { u: 40, n: 6, y: 0.5 }, to: { u: 40, n: 14, y: 0.5 }, blocked: true });
    return s.resolve();
  },
};
