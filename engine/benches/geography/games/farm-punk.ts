/**
 * Farm-Punk starting point: an editable scene, not a game. The soil and land use history are the atlas's;
 * the plots, the windbreak and their owners are fiction and are marked as such.
 */
import { Shape } from "../src/geometry.ts";
import { distribute } from "../src/place.ts";
import { Composer } from "../src/scene.ts";
import { siteFacts } from "../src/site.ts";
import { variant, type Example } from "../examples/common.ts";

const origin = { east: 16_760, north: 15_360 };
const extent = { width: 32, height: 32 };

export const farmPunk: Example = {
  name: "farm-punk",
  origin,
  extent,
  compose({ atlas, catalog, atlasDigest, materialized }) {
    const s = new Composer("farm-punk", catalog, origin, extent, materialized);
    s.basedOn(atlasDigest);
    for (const fact of siteFacts(atlas, origin, extent.width, extent.height)) s.fact(fact);
    s.fact("fiction: hand dug plots behind a windbreak, worked with salvaged tools");
    const plots = s.region("plots", "tilled plots", Shape.union([Shape.rect(4, 4, 12, 20), Shape.rect(16, 4, 24, 20)]));
    s.region("commons", "grass between and around the plots", Shape.rect(0, 0, 32, 32).difference(plots));
    for (let j = 0; j < 16; j++)
      for (let i = 0; i < 16; i++) {
        const u = i * 2 + 1, n = j * 2 + 1, tilled = plots.contains(u, n);
        s.place(tilled ? "plots" : "commons", `tile-${i}-${j}`, `ground_${tilled ? "earth" : "grass"}_${variant(i, 15 - j)}`, { u, n, y: 0 });
      }
    s.material("ground", "tilled-earth", plots);
    s.material("ground", "grass", Shape.rect(0, 0, 32, 32).difference(plots));
    for (let k = 0; k < 5; k++) {
      const tree = s.place("commons", `windbreak-${k}`, "tree_dryland", { u: 4 + k * 6, n: 28, y: 0 });
      s.solid(tree, "trunk", { vision: "wood", movement: "wood" });
    }
    distribute(plots.buffer(-1), 36, 1.5, "farm/crop").forEach(([u, n], i) =>
      s.place("plots", `crop-${i}`, i % 2 ? "grass_dry_a" : "grass_dry_b", { u, n, y: 0 }));
    s.domain("floor", "ground", Shape.rect(0, 0, 32, 32).difference(Shape.union([0, 1, 2, 3, 4].map((k) => Shape.circle(4 + k * 6, 28, 0.8)))));
    s.walker({ name: "farmer", domains: ["floor"], connections: [], radius: 30 });
    s.route({ name: "from plot to windbreak", walker: "farmer", from: { context: "ground", u: 8, n: 8 }, to: { context: "ground", u: 20, n: 31 }, expect: "Success" });
    return s.resolve();
  },
};
