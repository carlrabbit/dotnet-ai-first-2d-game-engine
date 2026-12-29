/**
 * North up inspection maps of one site: what the atlas records, what was intended, what was composed, what
 * it means to navigation and what is physically solid. Derived output; nothing reads them back.
 */
import { Resvg } from "@resvg/resvg-js";
import type { Atlas } from "./atlas.ts";
import { groundMask, packageOf, type Catalog } from "./catalog.ts";
import { toAtlas, toSite, fromEngine } from "./frame.ts";
import type { Shape, XY } from "./geometry.ts";
import { footprint } from "./place.ts";
import { sha256 } from "./random.ts";
import type { Scene } from "./scene.ts";
import { elevationGrid, windowOf } from "./site.ts";

const size = 800, margin = 40, legendWidth = 300;
const escape = (s: string) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;");
const colour = (name: string) => `hsl(${parseInt(sha256(name).slice(0, 4), 16) % 360},55%,55%)`;
const materials: Record<string, string> = {
  earth: "#a9825a", sand: "#e3cf8e", basalt: "#4d4a4a", grass: "#7ea35a", paving: "#b9b3a7", asphalt: "#555a61",
  verge: "#9c8f74", "tilled-earth": "#6e4b2f",
};

function sheet(scene: Scene, title: string, body: (x: (u: number) => number, y: (n: number) => number, scale: number) => string,
  legend: [string, string][], notes: string[] = []): Buffer {
  const { width, height } = scene.extent;
  const scale = size / Math.max(width, height);
  const x = (u: number) => margin + u * scale, y = (n: number) => margin + (height - n) * scale;
  const bar = width >= 80 ? 20 : 10;
  const rows = legend.map(([name, fill], i) =>
    `<rect x="${size + margin * 2}" y="${margin + i * 20}" width="14" height="14" fill="${fill}"/><text x="${size + margin * 2 + 20}" y="${margin + i * 20 + 12}">${escape(name)}</text>`).join("");
  const foot = notes.map((t, i) => `<text x="${margin}" y="${size + margin * 2 + 16 + i * 16}">${escape(t)}</text>`).join("");
  const total = size + margin * 2 + notes.length * 16 + 24;
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${size + margin * 3 + legendWidth}" height="${total}" font-family="Arial" font-size="12">
<rect width="100%" height="100%" fill="white"/>
<text x="${margin}" y="24" font-size="16">${escape(title)}</text>
<clipPath id="site"><rect x="${margin}" y="${margin}" width="${width * scale}" height="${height * scale}"/></clipPath>
<g clip-path="url(#site)">${body(x, y, scale)}</g>
<rect x="${margin}" y="${margin}" width="${width * scale}" height="${height * scale}" fill="none" stroke="black"/>
${rows}
<path d="M ${size + margin * 2 + 10} ${size - 30} l -8 24 l 8 -6 l 8 6 z"/><text x="${size + margin * 2 + 6}" y="${size - 36}">N</text>
<rect x="${size + margin * 2}" y="${size + 10}" width="${bar * scale}" height="6"/><text x="${size + margin * 2}" y="${size + 32}">${bar} m</text>
${foot}</svg>`;
  return Buffer.from(new Resvg(svg, { font: { loadSystemFonts: true, defaultFontFamily: "Arial" } }).render().asPng());
}

export function mapsOf(scene: Scene, atlas: Atlas, catalog: Catalog): Record<string, Buffer> {
  const { width, height } = scene.extent;
  const out: Record<string, Buffer> = {};
  const path = (shape: Shape, x: (u: number) => number, y: (n: number) => number) =>
    shape.polygons().flatMap((p) => [p.outer, ...p.holes]).map((r) => `M${r.map(([u, n]) => `${x(u)},${y(n)}`).join("L")}Z`).join("");

  const cell = Math.max(width, height) / 80;
  const grid = elevationGrid(atlas, scene.origin, width, height, cell);
  const range = grid.measure();
  out.reference = sheet(scene, `${scene.name}: reference (atlas, ${width} x ${height} m)`, (x, y, scale) => {
    let body = "";
    for (let r = 0; r < grid.rows; r++)
      for (let c = 0; c < grid.columns; c++) {
        const [u, n] = grid.centre(c, r), at = grid.at(u, n);
        const fill = "value" in at ? `hsl(40,30%,${35 + 50 * ((at.value - range.min!) / Math.max(1, range.max! - range.min!))}%)` : at.kind === "absent" ? "#7fb2d9" : "#d0d";
        body += `<rect x="${x(u - cell / 2)}" y="${y(n + cell / 2)}" width="${cell * scale + 0.5}" height="${cell * scale + 0.5}" fill="${fill}"/>`;
      }
    for (const [layer, stroke] of [["coastline", "#05528a"], ["roads", "#111"], ["streams", "#27c"]] as const)
      for (const feature of atlas.features(layer, windowOf(scene.origin, width, height)))
        for (const line of [...feature.lines, ...feature.polygons.flat()])
          body += `<polyline fill="none" stroke="${stroke}" stroke-width="2" points="${line.map((p) => { const q = toSite(scene.origin, p); return `${x(q.u)},${y(q.n)}`; }).join(" ")}"/>`;
    return body;
  }, [["elevation (dark low, light high)", "#b09a70"], ["sea", "#7fb2d9"], ["coastline", "#05528a"], ["road centre line", "#111"], ["stream", "#27c"]],
    [...scene.facts, range.min === undefined ? "elevation unknown" : `shading spans ${range.min.toFixed(1)}-${range.max!.toFixed(1)} m; origin atlas ${scene.origin.east} E ${scene.origin.north} N`]);

  out.intent = sheet(scene, `${scene.name}: intent (authored regions and constraints)`, (x, y) =>
    scene.regions.map((r) => {
      const box = r.shape.isEmpty ? undefined : r.shape.bounds();
      return `<path d="${path(r.shape, x, y)}" fill="${colour(r.name)}" fill-opacity="0.55" fill-rule="evenodd" stroke="${r.protect ? "#c00" : "#333"}" stroke-width="${r.protect ? 4 : 1}"/>` +
        (box ? `<text x="${x((box.minX + box.maxX) / 2)}" y="${y((box.minY + box.maxY) / 2)}" text-anchor="middle">${escape(r.name)}</text>` : "");
    }).join(""),
    scene.regions.map((r) => [`${r.name}: ${r.role}${r.protect ? " (protected)" : ""}`, colour(r.name)] as [string, string]),
    scene.constraints.map((c) => `${c.satisfied ? "met" : "NOT met"} [${c.kind}] ${c.name}: ${c.detail}`));

  const assets = [...new Set(scene.placements.map((p) => p.asset))].sort();
  const kind = (asset: string) => catalog.entries.get(asset)!.tags.includes("transition") ? "ground transition" : asset.replace(/_(r\d+(_b)?|[abcd]|\d+)$/, "");
  const kinds = [...new Set(assets.map(kind))];
  out.composition = sheet(scene, `${scene.name}: composition (${scene.placements.length} placements, ${assets.length} packages)`, (x, y) =>
    [...scene.placements].sort((a, b) => Number(!a.asset.startsWith("ground_") && !/_(straight|corner|inner)_/.test(a.asset)) - Number(!b.asset.startsWith("ground_") && !/_(straight|corner|inner)_/.test(b.asset)) || a.y - b.y)
      .map((p) => `<path d="${path(footprint(packageOf(catalog, p.asset), p), x, y)}" fill="${colour(kind(p.asset))}" stroke="#222" stroke-width="0.4"/>`).join(""),
    kinds.map((k) => [k, colour(k)] as [string, string]));

  const engineShape = (x: (u: number) => number, y: (n: number) => number, rings: readonly { x: number; z: number }[][]) =>
    rings.map((r) => `M${r.map((v) => { const q = fromEngine({ x: v.x / 100, z: v.z / 100 }); return `${x(q.u)},${y(q.n)}`; }).join("L")}Z`).join("");
  const used = [...new Set(scene.materials.map((m) => m.material))].sort();
  out.semantic = sheet(scene, `${scene.name}: semantic (materials, navigable domains, connections)`, (x, y, scale) =>
    scene.materials.map((m) => { const a = fromEngine({ x: m.minX / 100, z: m.minZ / 100 }); return `<rect x="${x(a.u)}" y="${y(a.n)}" width="${((m.maxX - m.minX) / 100) * scale}" height="${((m.maxZ - m.minZ) / 100) * scale}" fill="${materials[m.material] ?? colour(m.material)}"/>`; }).join("") +
    scene.domains.map((d) => `<path d="${engineShape(x, y, d.polygons.flatMap((p: any) => [p.outer, ...p.holes]))}" fill="${colour(d.context)}" fill-opacity="0.25" fill-rule="evenodd" stroke="#064" stroke-width="1"/>`).join("") +
    scene.connections.map((c) => `<line x1="${x(c.from.u)}" y1="${y(c.from.n)}" x2="${x(c.to.u)}" y2="${y(c.to.n)}" stroke="#d0006f" stroke-width="5"/>`).join(""),
    [...used.map((m) => [m, materials[m] ?? colour(m)] as [string, string]), ...scene.contexts.map((c) => [`walkable: ${c}`, colour(c)] as [string, string]), ["connection", "#d0006f"]],
    scene.walkers.map((w) => `walker ${w.name}: domains ${w.domains.join("+")}, connections ${w.connections.join(", ") || "none"}`));

  for (const role of scene.requiredRoles) {
    out[`physical-${role}`] = sheet(scene, `${scene.name}: physical role '${role}'`, (x, y, scale) =>
      scene.physical.map((c) => {
        const name = c.roles[role];
        if (!name) return "";
        const pack = packageOf(catalog, c.asset), mask = groundMask(pack, name), map = pack.maps.get(name)!;
        const fill = `hsl(${Math.round(Math.max(0, 200 - (c.y + map.maxY) * 45))},60%,45%)`;
        let body = "";
        for (let row = 0; row < mask.height; row++)
          for (let column = 0; column < mask.width; column++) {
            if (!mask.set[row * mask.width + column]) continue;
            const u = c.u + (mask.offset[0] + column) * mask.cell, n = c.n - (mask.offset[1] + row) * mask.cell;
            body += `<rect x="${x(u)}" y="${y(n)}" width="${mask.cell * scale + 0.2}" height="${mask.cell * scale + 0.2}" fill="${fill}"/>`;
          }
        return body;
      }).join("") +
      scene.sight.filter((s) => s.role === role).map((s) => `<line x1="${x(s.from.u)}" y1="${y(s.from.n)}" x2="${x(s.to.u)}" y2="${y(s.to.n)}" stroke="${s.blocked ? "#c00" : "#080"}" stroke-width="2" stroke-dasharray="6 3"/>`).join(""),
      [0.5, 1, 2, 3, 4].map((h) => [`top at ${h} m`, `hsl(${Math.round(Math.max(0, 200 - h * 45))},60%,45%)`] as [string, string]).concat([["expected blocked segment", "#c00"], ["expected clear segment", "#080"]]),
      scene.sight.filter((s) => s.role === role).map((s) => `${s.blocked ? "blocked" : "clear"}: ${s.name} (height ${s.from.y} m)`));
  }
  return out;
}
