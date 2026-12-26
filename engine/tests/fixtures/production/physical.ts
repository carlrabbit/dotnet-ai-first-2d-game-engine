// M059 physical yard objects. Each is one static asset, produced with a matching visual package and
// metric ground map in the same scene-origin frame. Footprints are on a 10 cm lattice with flat tops,
// so the ground map describes the silhouette exactly. Authoring is in centimeters.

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

const STEEL = "#8C9199";
const RUST = "#A4552F";
const HAZARD = "#D9B12F";
const TIMBER = "#8A6342";

/** Deliberately asymmetric: no rotation or mirroring maps it onto itself. */
export const barricade = physicalAsset({
  key: "barricade",
  model: model({
    key: "m059_barricade",
    pieces: [
      piece("wall", [-100, 0, -10], [100, 100, 10], STEEL),
      piece("wing", [80, 0, 10], [100, 100, 90], RUST),
      piece("stub", [-30, 0, 10], [-10, 100, 40], HAZARD),
    ],
  }),
});

const posts = () => [
  piece("post_left", [-100, 0, -10], [-80, 120, 10], STEEL),
  piece("post_right", [80, 0, -10], [100, 120, 10], STEEL),
];

export const gate_closed = physicalAsset({
  key: "gate_closed",
  model: model({
    key: "m059_gate_closed",
    pieces: [...posts(), piece("leaf", [-80, 0, -10], [80, 90, 0], TIMBER)],
  }),
});

/** The same gate with its leaf swung toward +Z on the left post. */
export const gate_open = physicalAsset({
  key: "gate_open",
  model: model({
    key: "m059_gate_open",
    pieces: [...posts(), piece("leaf", [-90, 0, 10], [-80, 90, 170], TIMBER)],
  }),
});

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

export const yard_top = production({
  key: "yard_top",
  elevation: 90,
  views: [{ name: "top", azimuth: 0 }],
  ...sampling,
});

export const yard_iso = production({
  key: "yard_iso",
  elevation: 35,
  views: [0, 45, 90, 135, 180, 225, 270, 315].map((azimuth) => ({
    name: `a${azimuth}`,
    azimuth,
  })),
  ...sampling,
});

/** The top view with a sprite-lattice map beside the ground map, for the mixed-map import. */
export const yard_mixed = production({
  key: "yard_mixed",
  elevation: 90,
  views: [{ name: "top", azimuth: 0 }],
  ...sampling,
  spatial: {
    maps: [
      ...sampling.spatial.maps,
      {
        name: "outline",
        space: "sprite" as const,
        select: [{ component: "" }],
      },
    ],
  },
});
