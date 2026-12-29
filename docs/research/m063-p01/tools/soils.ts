// NRCS SSURGO (Hawaii GeoPackage, official Box distribution) joined to the state soil polygons by MUKEY.
// Also checks the database's own polygons against ours. Needs bun:sqlite, proj4 and the OS `tar` (reads .7z).
import { Database } from "bun:sqlite";
import { existsSync, mkdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import proj4 from "proj4";
import { TOOLS, REVIEW, dataPath, readJson, saveJson, save, sha256 } from "./lib/store.ts";
import { UTM4N } from "./lib/frame.ts";
import { geomArea, bboxOf } from "./lib/geom.ts";
import { fill } from "./lib/rasterize.ts";

const FILE_ID = "2517014764730"; // SQLite_SSURGO_HI.7z
const PAGE = `https://nrcs.app.box.com/v/soils/file/${FILE_ID}`;
const URL_ = `https://nrcs.app.box.com/index.php?rm=box_download_shared_file&vanity_name=soils&file_id=f_${FILE_ID}`;
const lockPath = join(TOOLS, "..", "sources.lock.json");
const lock = readJson(lockPath);
const prior = lock["nrcs/ssurgo_hi"];

// 1. Archive: public shared file; the public page sets the anonymous session cookie the download needs.
const archive = dataPath("soil", "ssurgo_hi", "archive", "SQLite_SSURGO_HI.7z");
if (!existsSync(archive)) {
  const jar = new Map<string, string>();
  let url = PAGE;
  const get = async (u: string) => {
    for (let hop = 0; hop < 8; hop++) {
      const res = await fetch(u, { redirect: "manual", headers: { "User-Agent": "geography-research-client", Cookie: [...jar].map(([k, v]) => `${k}=${v}`).join("; ") } });
      for (const c of res.headers.getSetCookie()) { const [kv] = c.split(";"); const i = kv!.indexOf("="); jar.set(kv!.slice(0, i), kv!.slice(i + 1)); }
      const next = res.headers.get("location");
      if (!next) { if (!res.ok) throw new Error(`${res.status} for ${u.slice(0, 80)}`); return res; }
      u = new URL(next, u).href;
    }
    throw new Error("too many redirects");
  };
  await get(url);
  save(archive, new Uint8Array(await (await get(URL_)).arrayBuffer()));
}
const bytes = readFileSync(archive), digest = sha256(bytes);
if (prior?.sha256 && prior.sha256 !== digest) throw new Error(`archive differs from the recorded edition (${digest}); NRCS refreshes this file: review before accepting`);

// 2. Extract into its own directory.
const dbDir = dataPath("soil", "ssurgo_hi", "db"), gpkg = join(dbDir, "SQLite_SSURGO_HI", "SQLite_SSURGO_HI.gpkg");
if (!existsSync(gpkg)) {
  mkdirSync(dbDir, { recursive: true });
  const tar = process.platform === "win32" ? `${process.env.SystemRoot}\\System32\\tar.exe` : "bsdtar";
  if (Bun.spawnSync([tar, "-xf", archive, "-C", dbDir]).exitCode !== 0) throw new Error("extraction failed");
}
const db = new Database(gpkg, { readonly: true });
const q = (sql: string, ...args: any[]) => db.query(sql).all(...args) as any[];

const survey = q("SELECT areasymbol, areaname, saversion, saverest FROM sacatalog WHERE areasymbol='HI970'")[0];
const lkey = q("SELECT lkey, projectscale, areaacres FROM legend WHERE areasymbol='HI970'")[0];

// 3. Correspondence with the state polygons: keys, symbols and position.
const state = readJson(dataPath("vector", "soils.geojson")).features as any[];
const stateUnits = new Map<string, string>(state.map((f) => [String(f.properties.mukey), f.properties.musym]));
const units = q("SELECT * FROM mapunit WHERE lkey=? ORDER BY musym", lkey.lkey);
const matched = units.filter((u) => stateUnits.get(String(u.mukey)) === u.musym).length;
if (units.length !== stateUnits.size || matched !== units.length) throw new Error(`join mismatch: state ${stateUnits.size}, database ${units.length}, matched ${matched}`);

function parseGpkg(blob: Uint8Array) {
  const v = new DataView(blob.buffer, blob.byteOffset, blob.byteLength);
  let o = 8 + [0, 32, 48, 48, 64][(blob[3]! >> 1) & 7]!;
  const header = () => { const le = blob[o] === 1, type = v.getUint32(o + 1, le); o += 5; return { le, type }; };
  const u32 = (le: boolean) => { const n = v.getUint32(o, le); o += 4; return n; };
  const polygon = (le: boolean) => Array.from({ length: u32(le) }, () => Array.from({ length: u32(le) }, () => {
    const p = proj4("WGS84", UTM4N, [v.getFloat64(o, le), v.getFloat64(o + 8, le)]) as number[]; o += 16; return p; // EPSG:3750, as stored for the state layer
  }));
  const h = header();
  if (h.type === 3) return { type: "Polygon", coordinates: polygon(h.le) };
  if (h.type !== 6) throw new Error(`unexpected geometry type ${h.type}`);
  return { type: "MultiPolygon", coordinates: Array.from({ length: u32(h.le) }, () => polygon(header().le)) };
}
const nrcs = q("SELECT mukey, shape FROM mupolygon WHERE areasymbol='HI970'").map((r) => ({ mukey: String(r.mukey), geometry: parseGpkg(r.shape) }));
const bb = bboxOf(state.map((f) => f.geometry)), CELL = 10;
const grid = { west: bb[0] - 100, north: bb[3] + 100, cell: CELL, width: Math.ceil((bb[2] - bb[0] + 200) / CELL), height: Math.ceil((bb[3] - bb[1] + 200) / CELL) } as any;
const a = new Int32Array(grid.width * grid.height), b = new Int32Array(a.length);
for (const f of state) fill(grid, f.geometry, (i) => (a[i] = Number(f.properties.mukey)));
for (const f of nrcs) fill(grid, f.geometry, (i) => (b[i] = Number(f.mukey)));
let both = 0, same = 0, onlyState = 0, onlyNrcs = 0;
const differ = new Map<string, number>();
const sym = new Map(units.map((u) => [Number(u.mukey), u.musym]));
for (let i = 0; i < a.length; i++) {
  if (a[i] && b[i]) { both++; if (a[i] === b[i]) same++; else { const k = `${sym.get(a[i]!)} -> ${sym.get(b[i]!)}`; differ.set(k, (differ.get(k) ?? 0) + 1); } }
  else if (a[i]) onlyState++; else if (b[i]) onlyNrcs++;
}
const acres = (cells: number) => (cells * CELL * CELL) / 4046.8564224;
const spatial = {
  cellMetres: CELL, comparedAcres: +acres(both).toFixed(0), sameUnitPercent: +((100 * same) / both).toFixed(2),
  onlyStateAcres: +acres(onlyState).toFixed(0), onlyNrcsAcres: +acres(onlyNrcs).toFixed(0),
  largestDifferences: [...differ].sort((x, y) => y[1] - x[1]).slice(0, 5).map(([pair, n]) => ({ stateToNrcs: pair, acres: +acres(n).toFixed(0) })),
};

// 4. Attributes. muaggatt = map-unit aggregate; dom_ = dominant component; surf_ = its top horizon (representative values).
export const RULES: [column: string, rule: string][] = [
  ["dwellings_no_basement", "ENG - Dwellings W/O Basements"], ["local_roads", "ENG - Local Roads and Streets"],
  ["shallow_excavations", "ENG - Shallow Excavations"], ["septic_absorption", "ENG - Septic Tank Absorption Fields"], ["pond_reservoir", "WMS - Pond Reservoir Area"],
];
const stateAcres: Record<string, number> = {}, nrcsAcres: Record<string, number> = {};
for (const f of state) stateAcres[f.properties.mukey] = (stateAcres[f.properties.mukey] ?? 0) + geomArea(f.geometry) / 4046.8564224;
for (const f of nrcs) nrcsAcres[f.mukey] = (nrcsAcres[f.mukey] ?? 0) + geomArea(f.geometry) / 4046.8564224;

const table = units.map((u) => {
  const ag = q("SELECT * FROM muaggatt WHERE mukey=?", u.mukey)[0] ?? {};
  const comps = q("SELECT * FROM component WHERE mukey=? ORDER BY comppct_r DESC, compname", u.mukey);
  const d = comps[0]!;
  const h = q("SELECT * FROM chorizon WHERE cokey=? ORDER BY hzdept_r LIMIT 1", d.cokey)[0];
  const texture = h && q("SELECT texdesc FROM chtexturegrp WHERE chkey=? AND rvindicator='Yes'", h.chkey)[0]?.texdesc;
  const restriction = q("SELECT reskind, resdept_r FROM corestrictions WHERE cokey=? ORDER BY resdept_r LIMIT 1", d.cokey)[0];
  const stones = q("SELECT sum(sfragcov_r) s FROM cosurffrags WHERE cokey=?", d.cokey)[0].s;
  const rating = (rule: string) => q("SELECT interphrc FROM cointerp WHERE cokey=? AND mrulename=? AND ruledepth=0", d.cokey, rule)[0]?.interphrc;
  return {
    mukey: String(u.mukey), musym: u.musym, muname: String(u.muname).replace(/\s+/g, " ").replace(/ ,/g, ",").trim(), mukind: u.mukind,
    nrcs_acres: Math.round(nrcsAcres[u.mukey] ?? 0), state_acres: Math.round(stateAcres[u.mukey] ?? 0), farmland_class: u.farmlndcl,
    components: comps.map((c) => `${c.compname} ${c.comppct_r}%`).join("; "),
    mu_drainage_class: ag.drclassdcd, mu_hydrologic_group: ag.hydgrpdcd, mu_slope_pct: ag.slopegraddcp,
    mu_aws_0_25_cm: ag.aws025wta, mu_aws_0_150_cm: ag.aws0150wta, mu_bedrock_min_depth_cm: ag.brockdepmin,
    mu_capability_nonirrigated: ag.niccdcd, mu_capability_irrigated: ag.iccdcd,
    dom_component: d.compname, dom_percent: d.comppct_r, dom_kind: d.compkind, dom_taxonomic_order: d.taxorder,
    dom_restriction: restriction?.reskind, dom_restriction_depth_cm: restriction?.resdept_r, dom_surface_stones_pct: stones,
    surf_texture: texture, surf_bottom_depth_cm: h?.hzdepb_r, surf_clay_pct: h?.claytotal_r, surf_organic_matter_pct: h?.om_r, surf_ph: h?.ph1to1h2o_r,
    ...Object.fromEntries(RULES.map(([col, rule]) => [col, rating(rule)])),
  } as Record<string, any>;
});

const capability = Object.fromEntries(q("SELECT choice, choicedesc FROM mdstatdomdet WHERE domainname='capability_class'").map((r) => [r.choice, r.choicedesc]));
saveJson(dataPath("soil", "mapunit_table.json"), { survey, spatial, capability, table });
const cols = Object.keys(table[0]!);
const csv = (v: unknown) => (/[",\n]/.test(String(v ?? "")) ? `"${String(v).replace(/"/g, '""')}"` : String(v ?? ""));
save(join(REVIEW, "data", "soil_mapunits.csv"), [cols.join(","), ...table.map((r) => cols.map((c) => csv(r[c])).join(","))].join("\n") + "\n");

lock["nrcs/ssurgo_hi"] = {
  title: "NRCS SSURGO, Hawaii SQLite GeoPackage", url: URL_, page: PAGE, file: "soil/ssurgo_hi/archive/SQLite_SSURGO_HI.7z",
  bytes: bytes.length, sha256: digest, retrieved: prior?.retrieved ?? new Date().toISOString().slice(0, 10),
  published: "2026-10-01 (archive _ReadMe.txt)", surveyArea: `${survey.areasymbol} version ${survey.saversion}, established ${survey.saverest}`, scale: `1:${lkey.projectscale}`,
};
delete lock["soil"];
saveJson(lockPath, lock);

const count = (c: string) => table.filter((r) => r[c] !== null && r[c] !== undefined && r[c] !== "").length;
console.log(survey, spatial, "capability", capability);
console.log("coverage", Object.fromEntries(cols.map((c) => [c, count(c)]).filter(([, n]) => n !== table.length)));
for (const c of ["surf_texture", "mu_capability_nonirrigated", "mu_drainage_class", "local_roads", "farmland_class"]) console.log(c, table.reduce((m: any, r) => ((m[r[c] ?? "-"] = (m[r[c] ?? "-"] ?? 0) + 1), m), {}));
console.log("acre gaps", table.filter((r) => Math.abs(r.state_acres - r.nrcs_acres) > 5).map((r) => `${r.musym} state ${r.state_acres} nrcs ${r.nrcs_acres}`));
