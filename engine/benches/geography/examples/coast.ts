/**
 * Rocky and sandy coast between Hulopoʻe and Mānele, about 40 m square. Intent: a basalt shore, a sand
 * beach, dry ground behind it, sparse coastal vegetation, and walkable land that stops at the water.
 *
 * The coastline and relief come from the atlas. The widths of the basalt and sand bands are authored.
 * There is no produced water surface, so the sea stays a semantic region without tiles: see
 * REFINEMENT in the maps and the modelling brief.
 */
import { packageOf } from "../src/catalog.ts";
import { toAtlas } from "../src/frame.ts";
import { Shape } from "../src/geometry.ts";
import { distribute, transitionOf } from "../src/place.ts";
import { Composer } from "../src/scene.ts";
import { siteFacts } from "../src/site.ts";
import { variant, type Example } from "./common.ts";

const origin = { east: 19_070, north: 4_790 };
const extent = { width: 40, height: 40 };
const cells = 20; // 2 m tiles

type Material = "earth" | "sand" | "basalt";

export const coast: Example = {
  name: "coast",
  origin,
  extent,
  compose({ atlas, catalog, atlasDigest, materialized }, options = {}) {
    const s = new Composer("coast", catalog, origin, extent, materialized);
    s.basedOn(atlasDigest);
    for (const fact of siteFacts(atlas, origin, extent.width, extent.height)) s.fact(fact);
    const rockWidth = options.rockWidth ?? 4, beachWidth = options.beachWidth ?? 18;
    s.fact(`interpretation: basalt within ${rockWidth} m and sand within ${beachWidth} m of the mapped water, dry earth behind`);

    // Vertex lattice, row 0 in the south. A vertex in the sea has no material of its own.
    const water: boolean[] = [];
    const at = (i: number, j: number) => j * (cells + 1) + i;
    for (let j = 0; j <= cells; j++)
      for (let i = 0; i <= cells; i++) water[at(i, j)] = atlas.elevation(toAtlas(origin, { u: i * 2, n: j * 2 })).kind === "absent";
    const sea = water.flatMap((w, k) => (w ? [[(k % (cells + 1)) * 2, Math.floor(k / (cells + 1)) * 2] as const] : []));
    s.require("hard", "the window contains both land and mapped sea", sea.length > 0 && sea.length < water.length, `${sea.length} of ${water.length} lattice points are sea`);
    const material: Material[] = water.map((_, k) => {
      const u = (k % (cells + 1)) * 2, n = Math.floor(k / (cells + 1)) * 2;
      const distance = Math.min(...sea.map(([a, b]) => Math.hypot(a - u, b - n)));
      return distance <= rockWidth ? "basalt" : distance <= beachWidth ? "sand" : "earth";
    });

    // Produced transitions join earth|sand and sand|basalt, and none shows a diagonal.
    const corners = (i: number, j: number) => [at(i, j + 1), at(i + 1, j + 1), at(i, j), at(i + 1, j)] as const;
    for (let changed = true; changed;) {
      changed = false;
      for (let j = 0; j < cells; j++)
        for (let i = 0; i < cells; i++) {
          const ks = corners(i, j), has = (m: Material) => ks.some((k) => material[k] === m);
          let replace: Material | undefined;
          if (has("earth") && has("basalt")) replace = "basalt";
          else {
            const second: Material = has("basalt") ? "basalt" : "sand";
            const flags = ks.map((k) => material[k] === second) as [boolean, boolean, boolean, boolean];
            if (!transitionOf(...flags)) replace = second === "basalt" ? "basalt" : "earth";
          }
          if (replace) for (const k of ks) if (material[k] === replace) { material[k] = "sand"; changed = true; }
        }
    }

    s.region("shore", "basalt and sand shore", Shape.rect(0, 0, 40, 20));
    s.region("back", "dry ground behind the beach", Shape.rect(0, 20, 40, 40));
    const land: Shape[] = [], wet: Shape[] = [], surface = new Map<Material, Shape[]>();
    const tileMaterial = new Map<string, Material | "mixed">();
    for (let j = 0; j < cells; j++)
      for (let i = 0; i < cells; i++) {
        const u = i * 2 + 1, n = j * 2 + 1, ks = corners(i, j), square = Shape.rect(u - 1, n - 1, u + 1, n + 1);
        if (atlas.elevation(toAtlas(origin, { u, n })).kind === "absent") { wet.push(square); continue; }
        land.push(square);
        const region = j < cells / 2 ? "shore" : "back";
        const used = new Set(ks.map((k) => material[k]!));
        const second: Material = used.has("basalt") ? "basalt" : "sand";
        const first: Material = second === "basalt" ? "sand" : "earth";
        const t = transitionOf(...(ks.map((k) => material[k] === second) as [boolean, boolean, boolean, boolean]))!;
        let asset: string, shown: Material;
        if (!("turn" in t)) {
          shown = t.kind === "first" ? first : second;
          asset = `ground_${shown}_${variant(i, cells - 1 - j)}`;
        } else {
          shown = second;
          const alternate = t.kind === "straight" && (i + j) % 2 === 1 ? "_b" : "";
          asset = `${first}_${second}_${t.kind}_r${t.turn}${alternate}`;
        }
        tileMaterial.set(`${i},${j}`, used.size > 1 ? "mixed" : shown);
        (surface.get(shown) ?? surface.set(shown, []).get(shown)!).push(square);
        s.place(region, `ground-${i}-${j}`, asset, { u, n, y: 0 });
      }
    for (const [name, shapes] of surface) s.material("ground", name, Shape.union(shapes));
    const landShape = Shape.union(land);
    s.region("sea", "sea: land to water boundary, no produced surface", Shape.union(wet));
    s.require("preference", "the sea has a water surface", false, "asset gap: no produced water surface or shore edge; refinement handoff, not a composition fault");

    // Seeded vegetation and rock on tiles of one material.
    const only = (m: Material) => Shape.union([...tileMaterial].filter(([, v]) => v === m).map(([key]) => {
      const [i, j] = key.split(",").map(Number) as [number, number];
      return Shape.rect(i * 2, j * 2, i * 2 + 2, j * 2 + 2);
    })).buffer(-0.5);
    const obstacles: Shape[] = []; // where later scattering keeps away; the domain cuts follow the placements
    const region = (n: number) => (n < 20 ? "shore" : "back");
    const rock = (slot: string, asset: string, u: number, n: number) => {
      const p = s.place(region(n), slot, asset, { u, n, y: 0 });
      s.solid(p, "rock", { vision: asset.startsWith("shelf") ? "mass" : "rock", movement: asset.startsWith("shelf") ? "mass" : "rock" });
      s.obstacle(p, "land", 0.1);
      obstacles.push(Shape.rect(u + packageOf(catalog, asset).bounds.min[0], n - packageOf(catalog, asset).bounds.max[2],
        u + packageOf(catalog, asset).bounds.max[0], n - packageOf(catalog, asset).bounds.min[2]).buffer(0.1));
    };
    const rocky = only("basalt");
    distribute(rocky, 7, 4, "coast/rocks").forEach(([u, n], i) => rock(`rock-${i}`, i === 0 ? "boulder_large" : i % 2 ? "boulder_medium" : "boulder_small", u, n));
    distribute(rocky.difference(Shape.union(obstacles).buffer(2)), 2, 8, "coast/shelves").forEach(([u, n], i) => rock(`shelf-${i}`, i ? "shelf_low" : "shelf_long", u, n));
    const open = (shape: Shape) => shape.difference(Shape.union(obstacles).buffer(1));
    const palms = distribute(open(only("sand")), 3, 10, "coast/palms");
    palms.forEach(([u, n], i) => {
      const p = s.place(region(n), `palm-${i}`, i % 2 ? "palm_coast_b" : "palm_coast_a", { u, n, y: 0 });
      s.solid(p, "trunk", { vision: "wood", movement: "wood" });
      s.obstacle(p, "land", 0, { radius: 0.5 });
      obstacles.push(Shape.circle(u, n, 0.5));
    });
    const scrub = distribute(open(Shape.union([only("sand"), only("earth")])), options.scrub ?? 9, 4, "coast/scrub");
    scrub.forEach(([u, n], i) => {
      const p = s.place(region(n), `scrub-${i}`, i % 2 ? "scrub_coast_a" : "scrub_coast_b", { u, n, y: 0 });
      s.solid(p, "stem", { vision: null, movement: "wood" });
      s.obstacle(p, "land", 0, { radius: 0.4 });
      obstacles.push(Shape.circle(u, n, 0.4));
    });
    distribute(open(only("earth")), 18, 2, "coast/tufts").forEach(([u, n], i) =>
      s.place(region(n), `tuft-${i}`, i % 2 ? "grass_dry_a" : "grass_dry_b", { u, n, y: 0 }));

    // Accessibility is authored: all land tiles less the rocks and stems. Obstacles closer than 0.4 m are
    // one obstruction: rings of a domain may not touch.
    s.domain("land", "ground", landShape, { grow: 0.2, shrink: 0.15 });
    const free = landShape.difference(Shape.union(obstacles).buffer(0.2).buffer(-0.15));
    const walkable = free.buffer(-0.5);
    const find = (u: number, from: number, step: number) => {
      for (let n = from; n > 0 && n < 40; n += step) if (walkable.contains(u, n)) return { context: "ground", u, n };
      throw new Error(`coast: no walkable point at u ${u}`);
    };
    s.walker({ name: "beachcomber", domains: ["land"], connections: [], radius: 30 });
    s.route({ name: "along the shore", walker: "beachcomber", from: find(3, 1, 0.5), to: find(37, 1, 0.5), expect: "Success" });
    s.route({ name: "from the dry ground down to the water's edge", walker: "beachcomber", from: find(20, 37, -0.5), to: find(20, 1, 0.5), expect: "Success" });
    const [su, sn] = sea.reduce((a, b) => (b[1] < a[1] ? b : a));
    s.route({ name: "the sea is not walkable", walker: "beachcomber", from: find(20, 37, -0.5), to: { context: "ground", u: Math.min(39, Math.max(1, su)), n: Math.max(0.5, sn) }, expect: "InvalidGoal" });
    const large = s.current().find((p) => p.asset === "boulder_large");
    if (large) {
      const across = (name: string, y: number, blocked: boolean) =>
        s.sight({ name, role: "vision", from: { u: large.u - 4, n: large.n, y }, to: { u: large.u + 4, n: large.n, y }, blocked });
      across("the large rock blocks crouched sight", 0.6, true);
      across("sight passes over the rock", 2.2, false);
    }
    return s.resolve();
  },
};
