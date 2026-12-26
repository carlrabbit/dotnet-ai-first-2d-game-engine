// M055 fixture source: one asset that uses only the typed recolorable material of the producer's
// tint reference. It sorts after the library material there, so the same declaration gets another
// package-local id here. regenerate.ps1 copies this file into the isolated producer checkout.
import { model, physicalAsset } from "ai-sprite-asset-bench/author";
import { fabric } from "../../productions/appearance_reference/tinted";

export const swatch = physicalAsset({
  key: "swatch",
  model: model({
    key: "m055_swatch",
    children: [
      {
        key: "cloth",
        inline: {
          pieces: [
            { key: "bolt", minCm: [-20, 0, -10], sizeCm: [40, 30, 20], material: fabric },
            { key: "tag", minCm: [-6, 30, -4], sizeCm: [12, 8, 8], material: "#B03028" },
          ],
        },
      },
    ],
  }),
});
