// M054 fixture production profiles. Authored here; regenerate.ps1 copies this file into an isolated,
// pinned producer checkout (the producer requires profile sources inside the workspace).
// Scale is 32 px per meter for every fixture, so packages share one lattice per view.
import { production } from "ai-sprite-asset-bench/author";

const shared = {
  pixelsPerUnit: 32,
  fps: 8,
  lightingSpace: "world",
  ambient: 0.65,
  lights: [{ direction: [0.4, 0.8, 0.6], intensity: 0.35 }],
  channels: ["color", "depth"],
} as const;

/** Exact top-down: C = +Y, screen right = +X, screen down = +Z. */
export const overhead = production({
  ...shared,
  key: "m054_overhead",
  elevation: 90,
  views: [{ name: "top", azimuth: 0 }],
  depthRange: [-4, 4],
});

/** The view of the escarpment reference, at the compact fixture scale. */
export const oblique = production({
  ...shared,
  key: "m054_oblique",
  elevation: 35,
  views: [{ name: "oblique", azimuth: 315 }],
  depthRange: [-16, 16],
});

/** Terrain seen from above needs the terrain depth range. */
export const terrain_overhead = production({
  ...shared,
  key: "m054_terrain_overhead",
  elevation: 90,
  views: [{ name: "top", azimuth: 0 }],
  depthRange: [-16, 16],
});
