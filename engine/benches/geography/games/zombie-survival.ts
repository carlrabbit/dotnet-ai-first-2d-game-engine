/**
 * Zombie Survival starting point: an editable scene, not a game. The place and its facts are the atlas's;
 * the outbreak, the barricade and the overgrowth are fiction and are marked as such. It shares no
 * composition with the reference examples, so either may be changed freely.
 */
import { packageOf } from "../src/catalog.ts";
import { Shape } from "../src/geometry.ts";
import { distribute, footprint } from "../src/place.ts";
import { Composer } from "../src/scene.ts";
import { siteFacts } from "../src/site.ts";
import type { Example } from "../examples/common.ts";

const origin = { east: 16_580, north: 15_460 };
const extent = { width: 32, height: 32 };

export const zombieSurvival: Example = {
  name: "zombie-survival",
  origin,
  extent,
  compose({ atlas, catalog, atlasDigest, materialized }) {
    const s = new Composer("zombie-survival", catalog, origin, extent, materialized);
    s.basedOn(atlasDigest);
    for (const fact of siteFacts(atlas, origin, extent.width, extent.height)) s.fact(fact);
    s.fact("fiction: an abandoned road, a half built barricade and yards gone to scrub");
    s.region("road", "abandoned road", Shape.rect(12, 0, 20, 32));
    s.region("yards", "overgrown yards", Shape.union([Shape.rect(0, 0, 12, 32), Shape.rect(20, 0, 32, 32)]));
    for (let j = 0; j < 8; j++) {
      s.place("road", `segment-${j}`, "road_ns", { u: 16, n: j * 4 + 2, y: 0 });
      for (const i of [0, 1, 2, 5, 6, 7]) s.place("yards", `tile-${i}-${j}`, (i * 3 + j) % 5 === 0 ? "ground_earth_400" : "ground_grass_400", { u: i * 4 + 2, n: j * 4 + 2, y: 0 });
    }
    const blocked = [0, 1, 3].map((k) => {
      const wall = s.place("road", `barricade-${k}`, "wall_straight", { u: 13 + k * 2, n: 18, y: 0 });
      s.solid(wall, "wall", { vision: "wall", movement: "wall" });
      s.solid(wall, "fill", { vision: "fill", movement: "fill" });
      return footprint(packageOf(catalog, wall.asset), wall);
    });
    // Overlaps the joint of two adjacent modules so that no segment slips along their shared face.
    s.physical("road", "barricade-joint-wall", "wall_straight", { vision: "wall", movement: "wall" }, { u: 14, n: 18, y: 0 });
    s.physical("road", "barricade-joint-fill", "wall_straight", { vision: "fill", movement: "fill" }, { u: 14, n: 18, y: 0 });
    const yards = Shape.union([Shape.rect(1, 1, 10, 31), Shape.rect(22, 1, 31, 31)]);
    distribute(yards, 40, 1.5, "zombie/overgrowth").forEach(([u, n], i) =>
      s.place("yards", `growth-${i}`, i % 5 === 0 ? "shrub_dry_a" : i % 2 ? "grass_dry_a" : "grass_dry_b", { u, n, y: 0 }));
    s.domain("floor", "ground", Shape.rect(0, 0, 32, 32).difference(Shape.union(blocked).buffer(0.1)));
    s.walker({ name: "survivor", domains: ["floor"], connections: [], radius: 30 });
    s.route({ name: "past the gap in the barricade", walker: "survivor", from: { context: "ground", u: 16, n: 8 }, to: { context: "ground", u: 16, n: 28 }, expect: "Success" });
    s.sight({ name: "the barricade hides a crouched survivor", role: "vision", from: { u: 13, n: 14, y: 0.5 }, to: { u: 13, n: 22, y: 0.5 }, blocked: true });
    return s.resolve();
  },
};
