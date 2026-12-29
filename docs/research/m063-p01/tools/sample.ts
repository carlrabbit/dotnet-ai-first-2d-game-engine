// bun sample.ts point <name | lon,lat | x,z>      every layer at one location
// bun sample.ts region <name | lon,lat | x,z> <radius_m>   summary within a circle
// x,z are local-frame metres (see lib/frame.ts). Names are GNIS features from the state place-name layer.
import booleanPointInPolygon from "@turf/boolean-point-in-polygon";
import { features, loadStack, type Stack } from "./lib/stack.ts";
import { fromLocal, lonLatToUtm, toLocal, utmToLonLat } from "./lib/frame.ts";
import { cellAt, cellCentre } from "./lib/raster.ts";
import { linesOf, pointsOf } from "./lib/geom.ts";
import { brief, summarize } from "./lib/tabulate.ts";
import { LAYERS } from "./sources.ts";

export function locate(where: string): [number, number] {
  const pair = where.split(",").map(Number);
  if (pair.length === 2 && pair.every(Number.isFinite))
    return Math.abs(pair[0]!) > 150 && Math.abs(pair[1]!) < 30 ? lonLatToUtm(pair[0]!, pair[1]!) : fromLocal(pair);
  const plain = (s: string) => s.normalize("NFD").replace(/[\u0300-\u036fʻ'‘’]/g, "").toLowerCase();
  const hits = features("place_names").filter((f) => plain(f.properties.feature_name) === plain(where));
  if (hits.length !== 1) throw new Error(`"${where}": ${hits.length} GNIS matches${hits.length ? ": " + hits.map((h) => h.properties.feature_class).join(", ") : ""}`);
  return pointsOf(hits[0].geometry)[0] as [number, number];
}

const distToLine = (p: number[], line: number[][]) =>
  Math.min(...line.slice(1).map((b, i) => {
    const a = line[i]!, dx = b[0]! - a[0]!, dy = b[1]! - a[1]!;
    const t = Math.max(0, Math.min(1, ((p[0]! - a[0]!) * dx + (p[1]! - a[1]!) * dy) / (dx * dx + dy * dy || 1)));
    return Math.hypot(a[0]! + t * dx - p[0]!, a[1]! + t * dy - p[1]!);
  }));

export function nearest(p: number[], layer: string, label: (props: any) => string) {
  let best = { m: Infinity, label: "" };
  for (const f of features(layer)) {
    const g = f.geometry;
    const m = g.type.includes("Line") ? Math.min(...linesOf(g).map((l) => distToLine(p, l)))
      : g.type.includes("Point") ? Math.min(...pointsOf(g).map((q) => Math.hypot(q[0]! - p[0]!, q[1]! - p[1]!))) : Infinity;
    if (m < best.m) best = { m, label: label(f.properties) };
  }
  return best;
}

export function samplePoint(s: Stack, p: [number, number]) {
  const i = cellAt(s, p[0], p[1]);
  const inside: Record<string, unknown> = {};
  for (const { id } of LAYERS) {
    const hits = features(id).filter((f) => /Polygon/.test(f.geometry?.type) && booleanPointInPolygon(p, f.geometry));
    if (hits.length) inside[id] = hits.map((f) => { const { objectid, ...rest } = f.properties; return Object.fromEntries(Object.entries(rest).filter(([k, v]) => v !== null && !/^st_|shape_|linkto/i.test(k))); });
  }
  const [lon, lat] = utmToLonLat(...p);
  return {
    local_m: toLocal(p).map(Math.round), utm3750: p.map(Math.round), lonlat_approx: [+lon.toFixed(5), +lat.toFixed(5)],
    onLand: i >= 0 && !!s.land[i], elevation_m: i >= 0 ? +s.elevation[i]!.toFixed(1) : null, slope_deg: i >= 0 ? +s.slope[i]!.toFixed(1) : null,
    nearestRoad: nearest(p, "roads", (x) => x.fullname), nearestStream: nearest(p, "streams", (x) => `${x.stream_nam ?? "unnamed"} (DAR: ${x.type}; NHD treats watercourses as intermittent)`),
    inside,
  };
}

export function sampleRegion(s: Stack, p: [number, number], radius: number) {
  const inCircle = (i: number) => {
    const [e, n] = cellCentre(s, i % s.width, Math.floor(i / s.width));
    return (e! - p[0]) ** 2 + (n! - p[1]) ** 2 <= radius * radius;
  };
  let lo = Infinity, hi = -Infinity, cells = 0;
  for (let i = 0; i < s.land.length; i++) if (s.land[i] && inCircle(i)) { cells++; lo = Math.min(lo, s.elevation[i]!); hi = Math.max(hi, s.elevation[i]!); }
  const t = summarize(s, inCircle);
  return {
    local_m: toLocal(p).map(Math.round), radius_m: radius, land_km2: +((cells * s.cell ** 2) / 1e6).toFixed(3), elevation_m: [Math.round(lo), Math.round(hi)],
    ...Object.fromEntries(Object.entries(t).map(([k, v]) => [k, brief(v)])),
    nearestRoad: nearest(p, "roads", (x) => x.fullname), nearestStream: nearest(p, "streams", (x) => x.stream_nam ?? "unnamed"),
  };
}

if (import.meta.main) {
  const [mode, where, radius] = process.argv.slice(2);
  if (!where || !["point", "region"].includes(mode!)) { console.error("usage: bun sample.ts point|region <name|lon,lat|x,z> [radius_m]"); process.exit(1); }
  const s = await loadStack();
  console.log(JSON.stringify(mode === "point" ? samplePoint(s, locate(where)) : sampleRegion(s, locate(where), Number(radius ?? 500)), null, 1));
}
