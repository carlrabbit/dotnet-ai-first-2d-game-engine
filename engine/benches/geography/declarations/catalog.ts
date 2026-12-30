/**
 * The game catalog: which produced packages geography uses, at which adopted revision (the leading
 * digits of the SHA256SUMS digest, as the producer's inventory states them), with geographic tags and
 * family interfaces. No physical fact is repeated here; extents, frames and maps come from the packages.
 */
import type { Entry } from "../src/catalog.ts";

const entry = (id: string, revision: string, tags: string[], joins?: Entry["joins"]): Entry => ({ id, revision, tags, ...(joins ? { joins } : {}) });
const family = (rows: string, tags: string[]) => rows.trim().split(/\s+/).map((row) => {
  const [id, revision] = row.split(":") as [string, string];
  return entry(id, revision, tags);
});
const cliff = { family: "escarpment-2m", west: "start", east: "end" } as const;

export const entries: readonly Entry[] = [
  ...family("ground_earth_a:f775d51056758b3c ground_earth_b:1b4a375ce397710b ground_earth_c:7facb3a339e834e0 ground_earth_d:13d03b2ad1c92a4a ground_earth_400:df6c1cbb25f9da40", ["ground", "earth"]),
  ...family("ground_sand_a:1c789ab77d5f54af ground_sand_b:a3ae97232e303b03 ground_sand_c:39d93679b060ac4d ground_sand_d:7ba596c61b04fdff", ["ground", "sand"]),
  ...family("ground_basalt_a:eaa40cf3e343715e ground_basalt_b:b6b7c63af2b5ffaa ground_basalt_c:c9200faf19cb6dd2 ground_basalt_d:534bbad0efde1893", ["ground", "basalt"]),
  ...family("ground_grass_a:9c55f38ef129b259 ground_grass_b:00e15d51239ef80e ground_grass_c:420bbdfb05e25d0f ground_grass_d:d3da7a5737f110a2 ground_grass_400:84ebe96eb90d54f8", ["ground", "grass"]),
  ...family("ground_gravel_a:97689edda2c046f6", ["ground", "gravel"]),
  ...family(`earth_sand_straight_r0:1c1f4c327db6ca03 earth_sand_straight_r90:b63f86fdfb69202d earth_sand_straight_r180:e46a24faaa709ce5 earth_sand_straight_r270:21e750d421c66528
    earth_sand_straight_r0_b:b446165171e55115 earth_sand_straight_r90_b:c00521b1c1085ba2 earth_sand_straight_r180_b:3e90b5e89e70fa51 earth_sand_straight_r270_b:9973c11bcea2f568
    earth_sand_corner_r0:a57f688a661c238b earth_sand_corner_r90:30a9529edf144cad earth_sand_corner_r180:24ee9b5959e3d94e earth_sand_corner_r270:fcf0ab1b874c5e09
    earth_sand_inner_r0:37a7e25e02249b90 earth_sand_inner_r90:add9883f9589e2f7 earth_sand_inner_r180:462af02c0b2b6322 earth_sand_inner_r270:d149e35ba021327b`, ["ground", "transition", "earth", "sand"]),
  ...family(`sand_basalt_straight_r0:3be25a9541c5820f sand_basalt_straight_r90:2a38c432ebe3df00 sand_basalt_straight_r180:3602d22edf7eaf65 sand_basalt_straight_r270:f33c730f5af3b591
    sand_basalt_straight_r0_b:1794f94fb1d1404b sand_basalt_straight_r90_b:722ae60378196343 sand_basalt_straight_r180_b:1da33bea900b8c87 sand_basalt_straight_r270_b:c2b4c84366a5fb24
    sand_basalt_corner_r0:ada79755f6e75b1f sand_basalt_corner_r90:325268f368dca93c sand_basalt_corner_r180:661e0d902a4758d1 sand_basalt_corner_r270:6e5ec953b4342946
    sand_basalt_inner_r0:e9c5c349fa7b959e sand_basalt_inner_r90:c1c98993ff9ed15c sand_basalt_inner_r180:c17834c8c75a25e3 sand_basalt_inner_r270:70e6a22caf740e81`, ["ground", "transition", "sand", "basalt"]),
  ...family(`earth_basalt_straight_r0:789f0ee7ffd5e3ca earth_basalt_straight_r90:115387e252293a3f earth_basalt_straight_r180:5e2dd1e43f203047 earth_basalt_straight_r270:26c04b71ae3cfef4
    earth_basalt_corner_r0:21c931afb65f81d8 earth_basalt_corner_r90:c81710fd5ae4f8cd earth_basalt_corner_r180:0a675f036dee3a73 earth_basalt_corner_r270:5b46e91b30cb8bb6`, ["ground", "transition", "earth", "basalt"]),

  entry("cliff_a", "0d4a0ae6bb0a44f9", ["cliff", "basalt"], cliff),
  entry("cliff_b", "90e0429266917aad", ["cliff", "basalt"], cliff),
  entry("cliff_path", "8c15e3cf93490380", ["cliff", "path"], cliff),
  entry("cliff_end_left", "9ce66d1f030aa43f", ["cliff"], { family: "escarpment-2m", east: "end" }),
  entry("cliff_end_right", "96411d243ed585c1", ["cliff"], { family: "escarpment-2m", west: "start" }),
  ...family("plateau_fill_200:d4779999ba47d93f plateau_fill_200_b:6ad2541baabbf91c", ["landform", "plateau"]),
  ...family("boulder_small:a7302114d17b7b6a boulder_medium:d3fc1c6318337dfd boulder_large:eb99f977e6ef2ac7 shelf_low:4577a67462585784 shelf_long:2c94898f48e7e711", ["rock", "basalt"]),

  ...family("pad_400:095ab5c3866019f8", ["settlement", "pad"]),
  ...family("road_ns:9e3cdb4e8269e513", ["settlement", "road"]),
  ...family("walk_ns:a5dd0803b7752ce2", ["settlement", "walk"]),
  ...family("terrace_400:b8fd487e0d05b352 stair_paved_100:f4dc2b91f10faa5d wall_straight:93bc0c45f143c216", ["settlement", "retaining"]),

  ...family("grass_dry_a:1fd6dc7c887df9d1 grass_dry_b:4d2e276cbb294961", ["vegetation", "tuft"]),
  ...family("scrub_coast_a:1348eecaffc63e2f scrub_coast_b:6766596060501628 palm_coast_a:29d4347a18b5a3e7 palm_coast_b:6ae5c28d98a68934", ["vegetation", "coast"]),
  ...family("shrub_dry_a:1f4e886a5502e41b shrub_dry_b:7985e51e0ce812a3 tree_dryland:b704443e307d0d69", ["vegetation", "dryland"]),
  ...family("tree_shade:7865f59390f34c8e", ["vegetation", "settlement"]),
];
