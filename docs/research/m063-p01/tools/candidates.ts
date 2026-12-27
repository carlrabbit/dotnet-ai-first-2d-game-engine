// Candidate small landscape locations, measured (not designed). Writes review/data/candidates.json.
import { join } from "node:path";
import { loadStack } from "./lib/stack.ts";
import { locate, sampleRegion } from "./sample.ts";
import { REVIEW, saveJson } from "./lib/store.ts";

export const CANDIDATES = [
  { id: "A", name: "Hulopoʻe – Mānele coast", at: "19350,4750", radius: 600, kind: "coastal transition" },
  { id: "B", name: "Kaumālapaʻu harbor and cliffs", at: "Kaumalapau Harbor", radius: 500, kind: "working coast / cliff" },
  { id: "C", name: "Lōpā – east shore", at: "Loko Lōpā", radius: 600, kind: "low windward shore, fishpond" },
  { id: "D", name: "Maunalei Gulch mouth, north shore", at: "Maunalei Gulch", radius: 600, kind: "alluvial coast at a gulch mouth" },
  { id: "E", name: "Steep hillside east-northeast of town", at: "18650,15350", radius: 400, kind: "rocky hillside near a road" },
  { id: "F", name: "Kōʻele – north edge of Lānaʻi City", at: "16550,15100", radius: 600, kind: "settlement preparation" },
  { id: "G", name: "Pālāwai Basin", at: "Pālāwai Basin", radius: 900, kind: "former plantation fields" },
  { id: "H", name: "Kānepuʻu uplands", at: "Kānepuʻu", radius: 600, kind: "dry upland / preserve" },
];

if (import.meta.main) {
  const s = await loadStack();
  const out = CANDIDATES.map((c) => ({ ...c, measured: sampleRegion(s, locate(c.at), c.radius) }));
  saveJson(join(REVIEW, "data", "candidates.json"), out);
  for (const c of out) {
    const m = c.measured as any;
    console.log(`\n${c.id} ${c.name} [${c.kind}] r=${c.radius}\n  elev ${m.elevation_m} m | slope ${m.slope}\n  moisture ${m.moisture} | geology ${m.geology}\n  slud ${m.slud} | 1978 ${m.alum1980} | lsb ${m.lsb} | veg ${m.vegetation}\n  road ${m.nearestRoad.label} ${Math.round(m.nearestRoad.m)} m | stream ${m.nearestStream.label} ${Math.round(m.nearestStream.m)} m`);
  }
}
