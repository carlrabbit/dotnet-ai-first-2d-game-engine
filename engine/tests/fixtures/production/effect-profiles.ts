// Opaque companion of the baked effect fixtures. regenerate-effects.ps1 copies this file into an
// isolated, pinned producer checkout. Scale, elevation, azimuths and light match the particle
// reference profile `review`, so effect and sprite share one camera.
import { production } from "ai-sprite-asset-bench/author";

export const stage = production({
  key: "m057_particle_stage",
  pixelsPerUnit: 100,
  fps: 8,
  lightingSpace: "world",
  ambient: 0.72,
  lights: [{ direction: [0.5, 0.8, 0.4], intensity: 0.28 }],
  channels: ["color", "depth"],
  elevation: 20,
  views: [
    { name: "front", azimuth: 0 },
    { name: "oblique", azimuth: 35 },
  ],
  depthRange: [-4, 4],
});
