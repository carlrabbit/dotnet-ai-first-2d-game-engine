/** What the reference atlas records about a site, each statement with its layer, class and date. */
import { readFileSync } from "node:fs";
import { join } from "node:path";
import type { Atlas, Window } from "./atlas.ts";
import { toAtlas, type AtlasPoint } from "./frame.ts";
import { Grid } from "./grid.ts";

export const repositoryRoot = join(import.meta.dir, "..", "..", "..", "..");

export const elevationGrid = (atlas: Atlas, origin: AtlasPoint, width: number, height: number, cell: number) =>
  new Grid(0, 0, width, height, cell).fill("dem", (u, n) => atlas.elevation(toAtlas(origin, { u, n })));

export const windowOf = (origin: AtlasPoint, width: number, height: number): Window =>
  ({ west: origin.east, south: origin.north, east: origin.east + width, north: origin.north + height });

function soilNames(): Map<string, string> {
  const [head, ...rows] = readFileSync(join(repositoryRoot, "docs/research/m063-p01/review/data/soil_mapunits.csv"), "utf8").split("\n").filter(Boolean);
  const fields = (line: string) => [...line.matchAll(/("(?:[^"]|"")*"|[^,]*)(,|$)/g)].map((m) => m[1]!.replace(/^"|"$/g, ""));
  const names = fields(head!);
  const sym = names.indexOf("musym"), name = names.indexOf("muname"), texture = names.indexOf("surf_texture");
  return new Map(rows.map((r) => { const f = fields(r); return [f[sym]!, `${f[name]} (surface ${f[texture] || "not recorded"})`]; }));
}

export function siteFacts(atlas: Atlas, origin: AtlasPoint, width: number, height: number): string[] {
  const centre = toAtlas(origin, { u: width / 2, n: height / 2 });
  const cite = (id: string) => { const l = atlas.layer(id); return `[${id}; ${l.class}; ${l.date}]`; };
  const elevation = elevationGrid(atlas, origin, width, height, 10).measure();
  const facts = [
    elevation.min === undefined ? `elevation unknown ${cite("dem")}` :
      `elevation ${elevation.min.toFixed(0)}-${elevation.max!.toFixed(0)} m, ${elevation.absent} of ${elevation.known + elevation.absent + elevation.unknown} samples are sea ${cite("dem")}`,
  ];
  const at = (id: string, label: string, value: (p: Record<string, any>) => string | undefined) => {
    const found = atlas.featureAt(id, centre);
    facts.push(`${label}: ${found ? (value(found.properties) ?? "recorded without a value") : "not mapped by this source (unknown)"} ${cite(id)}`);
  };
  const soils = soilNames();
  at("soils", "soil unit", (p) => `${p.musym}: ${soils.get(p.musym) ?? "name unknown"}`);
  at("cah_landcover", "land cover", (p) => p.general_lc_unit);
  at("geology", "geology", (p) => `${p.name}, ${p.rock_type}`);
  for (const [id, label] of [["pineapple1937", "pineapple in 1937"], ["alum1980", "pineapple in 1978-80"]] as const)
    facts.push(`${label}: ${atlas.featureAt(id, centre) ? "recorded at the centre" : "not recorded at the centre (not proof of absence)"} ${cite(id)}`);
  const window = windowOf(origin, width, height);
  // A bounding box that meets the window is not a road in it: walk each line in metre steps.
  const enters = (line: AtlasPoint[]) => line.some((b, i) => {
    const a = line[i - 1] ?? b, steps = Math.max(1, Math.ceil(Math.hypot(b.east - a.east, b.north - a.north)));
    for (let k = 0; k <= steps; k++) {
      const east = a.east + ((b.east - a.east) * k) / steps, north = a.north + ((b.north - a.north) * k) / steps;
      if (east >= window.west && east <= window.east && north >= window.south && north <= window.north) return true;
    }
    return false;
  });
  const roads = [...new Set(atlas.features("roads", window).filter((f) => f.lines.some(enters)).map((f) => f.properties.fullname).filter(Boolean))];
  facts.push(`roads crossing the window: ${roads.join(", ") || "none recorded"} ${cite("roads")}`);
  return facts;
}
