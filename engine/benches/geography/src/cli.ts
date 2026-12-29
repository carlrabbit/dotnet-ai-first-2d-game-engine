/**
 * bun src/cli.ts <command> --data <restored atlas data> --games <Games root> [--out <directory>]
 *
 *   verify-atlas                       restored copy against the committed archive manifest
 *   catalog                            discover and validate the produced packages
 *   export      [--scene name]         Artifacts/Geography/<name> (or --out/<name>); review maps in
 *                                      Review/GeographyBench/M063/<name> (or --out/review/<name>)
 *   recompose                          materialize, edit and recompose the settlement gardens
 *   characterize                       sizes, counts, memory and timings
 */
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { parseArgs } from "node:util";
import { entries } from "../declarations/catalog.ts";
import { layers } from "../declarations/reference.ts";
import { coast } from "../examples/coast.ts";
import type { Example } from "../examples/common.ts";
import { hillside } from "../examples/hillside.ts";
import { settlement } from "../examples/settlement.ts";
import { farmPunk } from "../games/farm-punk.ts";
import { zombieSurvival } from "../games/zombie-survival.ts";
import { Atlas, verifyRestore } from "./atlas.ts";
import { hv05, openCatalog } from "./catalog.ts";
import { exportScene } from "./export.ts";
import { mapsOf } from "./maps.ts";
import { materialize, recompose, type MaterializedRegion } from "./materialize.ts";
import { sha256 } from "./random.ts";
import { repositoryRoot } from "./site.ts";

export const scenes: readonly Example[] = [hillside, coast, settlement, zombieSurvival, farmPunk];
const archiveManifest = join(repositoryRoot, "docs/research/m063-p01/archive-manifest.json");

const { values, positionals } = parseArgs({
  allowPositionals: true,
  options: { data: { type: "string" }, games: { type: "string" }, out: { type: "string" }, scene: { type: "string" } },
});
const need = (name: string, value: string | undefined) => {
  if (!value) throw new Error(`--${name} is required`);
  return value;
};
const games = () => need("games", values.games ?? process.env.GAMES_ROOT);
const data = () => need("data", values.data);
const atlas = async () => (await Atlas.open(data(), layers).loadElevation());
const atlasDigest = () => sha256(readFileSync(archiveManifest));
const catalog = () => openCatalog(join(games(), "Artifacts/Sprites/Shared/Terrain"), hv05, entries);
const chosen = () => {
  const found = scenes.filter((s) => !values.scene || s.name === values.scene);
  if (!found.length) throw new Error(`unknown scene '${values.scene}'; ${scenes.map((s) => s.name).join(", ")}`);
  return found;
};
/** Committed materialized declarations are authoritative for their regions. */
const declarations = (): MaterializedRegion[] => [JSON.parse(readFileSync(join(import.meta.dir, "../declarations/materialized/settlement-gardens.json"), "utf8"))];
const json = (value: unknown) => JSON.stringify(value, null, 1) + "\n";

const command = positionals[0];
if (command === "verify-atlas") {
  const result = verifyRestore(data(), archiveManifest);
  console.log(json(result));
  if (result.bad.length) process.exit(1);
} else if (command === "catalog") {
  const c = catalog();
  console.log(json({
    profile: c.profile.name, packages: c.packages.size, bytes: [...c.packages.values()].reduce((a, p) => a + p.bytes, 0),
    items: [...c.packages.values()].map((p) => ({ id: p.id, revision: p.revision.slice(0, 16), maps: [...p.maps.keys()], bounds: p.bounds, tags: c.entries.get(p.id)!.tags })),
  }));
} else if (command === "export") {
  const a = await atlas(), c = catalog();
  const root = values.out ?? join(games(), "Artifacts/Geography");
  // Review evidence is kept apart from the game ready export, which holds only its package closure.
  const review = values.out ? join(values.out, "review") : join(games(), "Review/GeographyBench/M063");
  for (const example of chosen()) {
    const scene = example.compose({ atlas: a, catalog: c, atlasDigest: atlasDigest(), materialized: declarations() });
    const report = exportScene(scene, c, join(root, example.name));
    const maps = join(review, example.name);
    mkdirSync(maps, { recursive: true });
    for (const [name, png] of Object.entries(mapsOf(scene, a, c))) writeFileSync(join(maps, `${name}.png`), png);
    console.log(json({ ...report, placements: scene.placements.length, physical: scene.physical.length, unmet: scene.constraints.filter((x) => !x.satisfied).map((x) => x.name) }));
  }
} else if (command === "materialize" || command === "recompose") {
  const a = await atlas(), c = catalog();
  const compose = (options: Record<string, number> = {}) => settlement.compose({ atlas: a, catalog: c, atlasDigest: atlasDigest() }, options);
  const target = join(import.meta.dir, "../declarations/materialized/settlement-gardens.json");
  if (command === "materialize") {
    mkdirSync(join(target, ".."), { recursive: true });
    writeFileSync(target, json(materialize(compose(), "gardens")));
    console.log(target);
  } else {
    // Demonstration on the committed declaration: regenerate with a changed generator and report.
    const before = declarations()[0]!;
    const { declaration, report } = recompose(before, compose({ gardenShrubs: 10, gardenSeed: 2 }), {
      protect: new Set([before.placements[1]!.id]),
    });
    console.log(json({ report, before: before.placements.length, after: declaration.placements.length }));
    if (values.out) {
      mkdirSync(values.out, { recursive: true });
      writeFileSync(join(values.out, "recomposition.json"), json({ report, before, after: declaration }));
    }
  }
} else if (command === "characterize") {
  const clock = () => performance.now();
  let start = clock();
  const check = verifyRestore(data(), archiveManifest);
  const timings: Record<string, number> = { verifyAtlasMs: clock() - start };
  start = clock();
  const a = await atlas();
  timings.loadElevationMs = clock() - start;
  start = clock();
  const c = catalog();
  timings.catalogMs = clock() - start;
  const out = values.out ?? join(import.meta.dir, "../out");
  const rows = [];
  for (const example of chosen()) {
    start = clock();
    const scene = example.compose({ atlas: a, catalog: c, atlasDigest: atlasDigest(), materialized: declarations() });
    const composeMs = clock() - start;
    start = clock();
    const report = exportScene(scene, c, join(out, "characterize", example.name));
    const exportMs = clock() - start;
    start = clock();
    mapsOf(scene, a, c);
    rows.push({
      scene: example.name, extent: scene.extent, placements: scene.placements.length, physical: scene.physical.length,
      materialRects: scene.materials.length, packages: report.packages, files: report.files, bytes: report.bytes,
      composeMs: Math.round(composeMs), exportMs: Math.round(exportMs), mapsMs: Math.round(clock() - start),
    });
  }
  Bun.gc(true);
  const memory = process.memoryUsage();
  const result = { atlasFiles: check.checked, atlasBytes: check.bytes, catalogPackages: c.packages.size, timings, scenes: rows,
    memory: { retainedHeapBytes: memory.heapUsed, rssBytes: memory.rss, peakRssBytes: process.resourceUsage().maxRSS * 1024 } };
  if (values.out) writeFileSync(join(out, "characterization.json"), json(result));
  console.log(json(result));
} else {
  console.error("commands: verify-atlas, catalog, export, materialize, recompose, characterize");
  process.exit(2);
}
