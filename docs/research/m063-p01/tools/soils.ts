// Join the state soil polygons' MUKEY to NRCS Soil Data Access attributes and interpretations.
import { dataPath, download, readJson, saveJson, save, REVIEW } from "./lib/store.ts";
import { join } from "node:path";

const SDA = "https://sdmdataaccess.sc.egov.usda.gov/Tabular/post.rest";
const keys = [...new Set((readJson(dataPath("vector", "soils.geojson")).features as any[]).map((f) => String(f.properties.mukey)))].sort();
if (!keys.every((k) => /^\d+$/.test(k))) throw new Error("unexpected mukey");
const inList = keys.map((k) => `'${k}'`).join(",");
export const RULES = [
  "ENG - Dwellings W/O Basements", "ENG - Local Roads and Streets", "ENG - Shallow Excavations",
  "ENG - Septic Tank Absorption Fields", "WMS - Pond Reservoir Area",
];

async function query(name: string, sql: string) {
  const got = await download(SDA, `soil/${name}.json`, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ query: sql, format: "JSON+COLUMNNAME" }) });
  const table: string[][] = readJson(got.path).Table ?? [];
  const [head, ...rows] = table;
  console.log(name, rows.length, "rows", got.sha256.slice(0, 12));
  return rows.map((r) => Object.fromEntries(head!.map((h, i) => [h, r[i]])) as Record<string, string>);
}

const units = await query("mapunits", `SELECT mu.mukey, mu.musym, mu.muname, mu.farmlndcl, a.slopegraddcp, a.drclassdcd, a.hydgrpdcd, a.niccdcd, a.iccdcd, a.aws0150wta, a.brockdepmin
  FROM mapunit mu LEFT JOIN muaggatt a ON a.mukey = mu.mukey WHERE mu.mukey IN (${inList})`);
const dom = await query("components", `SELECT c.mukey, c.compname, c.comppct_r, c.compkind, c.taxorder, c.drainagecl, c.slope_l, c.slope_h
  FROM component c WHERE c.mukey IN (${inList}) AND c.majcompflag = 'Yes'`);
const interp = await query("interps", `SELECT c.mukey, c.comppct_r, i.mrulename, i.interphrc FROM component c JOIN cointerp i ON i.cokey = c.cokey
  WHERE c.mukey IN (${inList}) AND c.majcompflag = 'Yes' AND i.ruledepth = 0 AND i.mrulename IN (${RULES.map((r) => `'${r}'`).join(",")})`);
const survey = await query("survey_version", `SELECT areasymbol, areaname, saversion, saverest FROM sacatalog WHERE areasymbol = 'HI970'`);

const table = units.map((u) => {
  const comps = dom.filter((c) => c.mukey === u.mukey).sort((a, b) => +b.comppct_r! - +a.comppct_r!);
  // Dominant-component rating; minor components are not represented.
  const top = (rule: string) => interp.filter((i) => i.mukey === u.mukey && i.mrulename === rule).sort((a, b) => +b.comppct_r! - +a.comppct_r!)[0]?.interphrc ?? "";
  return {
    ...u,
    components: comps.map((c) => `${c.compname} ${c.comppct_r}%`).join("; "),
    compkind: comps[0]?.compkind ?? "", taxorder: comps[0]?.taxorder ?? "",
    ...Object.fromEntries(RULES.map((r) => [r, top(r)])),
  } as Record<string, string>;
}).sort((a, b) => a.musym!.localeCompare(b.musym!));

saveJson(dataPath("soil", "mapunit_table.json"), { survey, rules: RULES, table });
const cols = Object.keys(table[0]!);
const csv = (v: unknown) => (/[",\n]/.test(String(v ?? "")) ? `"${String(v).replace(/"/g, '""')}"` : String(v ?? ""));
save(join(REVIEW, "data", "soil_mapunits.csv"), [cols.join(","), ...table.map((r) => cols.map((c) => csv(r[c])).join(","))].join("\n") + "\n");
console.log(JSON.stringify(survey));
