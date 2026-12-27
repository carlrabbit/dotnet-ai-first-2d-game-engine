// M062 terrain modules and the scripted walker. Tiles are centred on their origin with the walking
// surface of a ground tile at height zero, so a placement's Y is the height one stands at. Each asset is
// one hue (shades differ only in brightness), which lets the native tests tell them apart. Centimetres.

import {
  model,
  physicalAsset,
  production,
} from "ai-sprite-asset-bench/author";

type Cm = readonly [number, number, number];

const piece = (key: string, min: Cm, max: Cm, material: string) => ({
  key,
  minCm: min,
  sizeCm: [max[0] - min[0], max[1] - min[1], max[2] - min[2]] as const,
  material,
});

const asset = (key: string, pieces: ReturnType<typeof piece>[]) =>
  physicalAsset({ key, model: model({ key: `m062_${key}`, pieces }) });

const GRASS = "#5C9E42";
const GRASS_DARK = "#4A7F35";
const DIRT = "#AA7840";
const DIRT_DARK = "#886033";
const ROCK = "#8A8A8A";
const ROCK_DARK = "#6C6C6C";
const STONE = "#5C78B4";
const STONE_DARK = "#4A6090";
const CLOTH = "#C43C84";
const CLOTH_DARK = "#9C306A";

/** A one metre ground slab, ten centimetres thick, with flush shade patches. */
const tile = (key: string, base: string, shade: string) =>
  asset(key, [
    piece("slab", [-50, -10, -50], [50, -5, 50], base),
    piece("north", [-50, -5, -50], [50, 0, -20], base),
    piece("patch_a", [-50, -5, -20], [-20, 0, 10], shade),
    piece("middle", [-20, -5, -20], [50, 0, 10], base),
    piece("west", [-50, -5, 10], [10, 0, 50], base),
    piece("patch_b", [10, -5, 10], [40, 0, 30], shade),
    piece("east", [40, -5, 10], [50, 0, 30], base),
    piece("south", [10, -5, 30], [50, 0, 50], base),
  ]);

export const grass = tile("grass", GRASS, GRASS_DARK);
export const dirt = tile("dirt", DIRT, DIRT_DARK);

/** The rock under a plateau tile raised by one metre. */
export const cliff = asset("cliff", [
  piece("foot", [-50, 0, -50], [50, 30, 50], ROCK),
  piece("band", [-50, 30, -50], [50, 45, 50], ROCK_DARK),
  piece("head", [-50, 45, -50], [50, 90, 50], ROCK),
]);

/** Five treads over two metres, rising toward +X from 20 cm to 100 cm. */
export const stairs = asset(
  "stairs",
  [0, 1, 2, 3, 4].map((step) =>
    piece(
      `step_${step}`,
      [-100 + step * 40, 0, -50],
      [-60 + step * 40, 20 * (step + 1), 50],
      step % 2 === 0 ? STONE : STONE_DARK,
    ),
  ),
);

/** A 40 cm wide, 1.5 m tall figure with an arm, so headings are distinct. */
export const walker = asset("walker", [
  piece("legs", [-15, 0, -10], [15, 60, 10], CLOTH_DARK),
  piece("body", [-20, 60, -15], [20, 120, 15], CLOTH),
  piece("head", [-10, 120, -10], [10, 150, 10], CLOTH),
  piece("arm", [20, 80, -5], [35, 95, 25], CLOTH_DARK),
]);

const sampling = {
  pixelsPerUnit: 40,
  fps: 5,
  depthRange: [-8, 8] as [number, number],
  lightingSpace: "world" as const,
  ambient: 0.7,
  lights: [
    {
      direction: [0.4, 0.8, 0.5] as [number, number, number],
      intensity: 0.3,
    },
  ],
  channels: ["color" as const, "depth" as const],
  spatial: {
    maps: [
      {
        name: "solid",
        space: "ground" as const,
        cellSize: 0.1,
        select: [{ component: "" }],
      },
    ],
  },
};

export const terrain_top = production({
  key: "terrain_top",
  elevation: 90,
  views: [{ name: "top", azimuth: 0 }],
  ...sampling,
});

export const terrain_iso = production({
  key: "terrain_iso",
  elevation: 35,
  views: [0, 45, 90, 135, 180, 225, 270, 315].map((azimuth) => ({
    name: `a${azimuth}`,
    azimuth,
  })),
  ...sampling,
});
