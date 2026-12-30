// Small SVG map primitives: a view (projected extent to pixels), raster and vector layers, labels and furniture.
import { png } from "./png.ts";
import { linesOf, polygonsOf, type BBox } from "./geom.ts";
import { cellAt, type Grid } from "./raster.ts";
import { ORIGIN_3750 } from "./frame.ts";

export type RGB = [number, number, number];
export const rgb = (hex: string): RGB => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16)) as RGB;
export const esc = (s: unknown) => String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

export type Label = { at: number[]; text: string; size?: number; color?: string; italic?: boolean; bold?: boolean; dot?: boolean };

export class MapView {
  readonly scale: number;
  readonly height: number;
  private boxes: number[][] = [];
  private static ids = 0;
  private parts: string[] = [];
  constructor(readonly x: number, readonly y: number, readonly width: number, readonly extent: BBox) {
    this.scale = width / (extent[2] - extent[0]);
    this.height = Math.round((extent[3] - extent[1]) * this.scale);
  }
  px = (p: number[]): [number, number] => [this.x + (p[0]! - this.extent[0]) * this.scale, this.y + (this.extent[3] - p[1]!) * this.scale];
  add(svg: string) { this.parts.push(svg); return this; }

  /** Per-pixel colour from a grid cell index (nearest neighbour); null leaves the pixel transparent. */
  raster(grid: Grid, colorAt: (cell: number) => [number, number, number, number?] | null) {
    const w = Math.round(this.width), h = this.height, data = new Uint8Array(w * h * 4);
    for (let py = 0; py < h; py++)
      for (let px = 0; px < w; px++) {
        const i = cellAt(grid, this.extent[0] + (px + 0.5) / this.scale, this.extent[3] - (py + 0.5) / this.scale);
        const c = i < 0 ? null : colorAt(i);
        if (c) data.set([c[0], c[1], c[2], c[3] ?? 255], (py * w + px) * 4);
      }
    return this.add(`<image x="${this.x}" y="${this.y}" width="${w}" height="${h}" href="data:image/png;base64,${png(w, h, data).toString("base64")}"/>`);
  }

  private d(line: number[][], close = false) {
    return line.map((p, i) => { const [a, b] = this.px(p); return `${i ? "L" : "M"}${a.toFixed(1)} ${b.toFixed(1)}`; }).join("") + (close ? "Z" : "");
  }
  polygons(geoms: any[], style: string) {
    const d = geoms.flatMap((g) => polygonsOf(g).map((poly) => poly.map((r) => this.d(r, true)).join(""))).join("");
    return d ? this.add(`<path d="${d}" fill-rule="evenodd" ${style}/>`) : this;
  }
  lines(geoms: any[], style: string) {
    const d = geoms.flatMap((g) => linesOf(g).map((l) => this.d(l))).join("");
    return d ? this.add(`<path d="${d}" fill="none" stroke-linejoin="round" stroke-linecap="round" ${style}/>`) : this;
  }
  symbol(at: number[], shape: "circle" | "square" | "triangle" | "diamond", color: string, r = 8, stroke = "#fff") {
    const [a, b] = this.px(at);
    const s = `fill="${color}" stroke="${stroke}" stroke-width="2"`;
    if (shape === "circle") return this.add(`<circle cx="${a}" cy="${b}" r="${r}" ${s}/>`);
    if (shape === "square") return this.add(`<rect x="${a - r}" y="${b - r}" width="${2 * r}" height="${2 * r}" ${s}/>`);
    const pts = shape === "triangle" ? [[0, -r * 1.2], [r, r * 0.8], [-r, r * 0.8]] : [[0, -r * 1.3], [r * 1.3, 0], [0, r * 1.3], [-r * 1.3, 0]];
    return this.add(`<path d="M${pts.map((p) => `${a + p[0]!} ${b + p[1]!}`).join("L")}Z" ${s}/>`);
  }

  /** Greedy placement in priority order; a label that would collide or leave the frame is dropped. */
  labels(items: Label[]) {
    let dropped = 0;
    for (const l of items) {
      const size = l.size ?? 17, w = l.text.length * size * 0.54, [a, b] = this.px(l.at);
      if (a < this.x || a > this.x + this.width || b < this.y || b > this.y + this.height) continue;
      const spots: [number, number, string][] = [[a + 8, b + size * 0.35, "start"], [a - 8, b + size * 0.35, "end"], [a, b - 9, "middle"], [a, b + size + 6, "middle"]];
      const spot = spots.find(([x, y, anchor]) => {
        const x0 = anchor === "start" ? x : anchor === "end" ? x - w : x - w / 2;
        const box = [x0, y - size, x0 + w, y + 4];
        if (x0 < this.x || x0 + w > this.x + this.width || this.boxes.some((o) => box[0]! < o[2]! && box[2]! > o[0]! && box[1]! < o[3]! && box[3]! > o[1]!)) return false;
        this.boxes.push(box);
        return true;
      });
      if (!spot) { dropped++; continue; }
      if (l.dot) this.add(`<circle cx="${a}" cy="${b}" r="3.5" fill="${l.color ?? "#222"}" stroke="#fff" stroke-width="1"/>`);
      this.add(`<text x="${spot[0]}" y="${spot[1]}" text-anchor="${spot[2]}" font-size="${size}" fill="${l.color ?? "#1c1c1c"}"${l.italic ? ' font-style="italic"' : ""}${l.bold ? ' font-weight="bold"' : ""} stroke="#ffffff" stroke-width="3.5" stroke-opacity="0.85" paint-order="stroke">${esc(l.text)}</text>`);
    }
    return dropped;
  }

  /** Clipped layers plus frame, local-grid ticks, scale bar and north arrow. */
  svg(opts: { grid?: number; scaleBar?: number; north?: boolean } = {}) {
    const id = `clip${MapView.ids++}`, { x, y, width: w, height: h } = this;
    let out = `<clipPath id="${id}"><rect x="${x}" y="${y}" width="${w}" height="${h}"/></clipPath><g clip-path="url(#${id})">${this.parts.join("")}</g><rect x="${x}" y="${y}" width="${w}" height="${h}" fill="none" stroke="#333" stroke-width="1.5"/>`;
    const step = opts.grid ?? 5000;
    for (let e = Math.ceil((this.extent[0] - ORIGIN_3750.e) / step) * step; e <= this.extent[2] - ORIGIN_3750.e; e += step) {
      const [a] = this.px([e + ORIGIN_3750.e, this.extent[1]]);
      out += `<line x1="${a}" x2="${a}" y1="${y + h}" y2="${y + h + 7}" stroke="#333"/><text x="${a}" y="${y + h + 24}" font-size="14" text-anchor="middle" fill="#444">x ${e / 1000} km</text>`;
    }
    for (let n = Math.ceil((this.extent[1] - ORIGIN_3750.n) / step) * step; n <= this.extent[3] - ORIGIN_3750.n; n += step) {
      const [, b] = this.px([this.extent[0], n + ORIGIN_3750.n]);
      out += `<line x1="${x - 7}" x2="${x}" y1="${b}" y2="${b}" stroke="#333"/><text transform="translate(${x - 12} ${b}) rotate(-90)" font-size="14" text-anchor="middle" fill="#444">z ${n / 1000} km</text>`;
    }
    const bar = opts.scaleBar ?? 5000, len = bar * this.scale, bx = x + 24, by = y + h - 24;
    out += `<rect x="${bx - 10}" y="${by - 34}" width="${len + 60}" height="48" fill="#fff" fill-opacity="0.85"/>`;
    for (let i = 0; i < 4; i++) out += `<rect x="${bx + (i * len) / 4}" y="${by - 6}" width="${len / 4}" height="8" fill="${i % 2 ? "#fff" : "#222"}" stroke="#222"/>`;
    out += `<text x="${bx}" y="${by - 14}" font-size="15">0</text><text x="${bx + len}" y="${by - 14}" font-size="15" text-anchor="middle">${bar >= 1000 ? bar / 1000 + " km" : bar + " m"}</text>`;
    if (opts.north !== false) {
      const nx = x + w - 34, ny = y + 46;
      out += `<circle cx="${nx}" cy="${ny - 6}" r="30" fill="#fff" fill-opacity="0.85"/><path d="M${nx} ${ny - 30}L${nx + 10} ${ny + 4}L${nx} ${ny - 4}L${nx - 10} ${ny + 4}Z" fill="#222"/><text x="${nx}" y="${ny + 19}" text-anchor="middle" font-size="15" font-weight="bold">N</text>`;
    }
    return out;
  }
}

export type LegendItem = { label: string; color?: string; line?: string; dash?: string; shape?: "circle" | "square" | "triangle" | "diamond"; hatch?: boolean } | { heading: string } | { note: string };

export function legend(x: number, y: number, width: number, items: LegendItem[]) {
  let out = "", cy = y;
  const wrap = (s: string, chars: number) => s.split(" ").reduce((ls: string[], word) => {
    if ((ls[ls.length - 1] + " " + word).trim().length > chars) ls.push(word); else ls[ls.length - 1] = (ls[ls.length - 1] + " " + word).trim();
    return ls;
  }, [""]);
  const text = (s: string, tx: number, size: number, extra = "") => {
    for (const line of wrap(s, Math.floor((width - (tx - x)) / (size * 0.52)))) { out += `<text x="${tx}" y="${cy + size * 0.8}" font-size="${size}" ${extra}>${esc(line)}</text>`; cy += size * 1.28; }
  };
  for (const it of items) {
    if ("heading" in it) { cy += 12; text(it.heading, x, 19, 'font-weight="bold"'); cy += 4; continue; }
    if ("note" in it) { cy += 4; text(it.note, x, 14, 'fill="#555"'); continue; }
    const mid = cy + 8;
    if (it.line) out += `<line x1="${x}" x2="${x + 30}" y1="${mid}" y2="${mid}" stroke="${it.line}" stroke-width="3.5"${it.dash ? ` stroke-dasharray="${it.dash}"` : ""}/>`;
    else if (it.shape === "circle") out += `<circle cx="${x + 15}" cy="${mid}" r="8" fill="${it.color}" stroke="#333"/>`;
    else if (it.shape === "triangle") out += `<path d="M${x + 15} ${mid - 9}l9 16h-18Z" fill="${it.color}" stroke="#333"/>`;
    else if (it.shape === "diamond") out += `<path d="M${x + 15} ${mid - 10}l10 10l-10 10l-10-10Z" fill="${it.color}" stroke="#333"/>`;
    else if (it.shape === "square") out += `<rect x="${x + 7}" y="${mid - 8}" width="16" height="16" fill="${it.color}" stroke="#333"/>`;
    else out += `<rect x="${x}" y="${cy}" width="30" height="17" fill="${it.hatch ? "url(#hatch)" : it.color}" stroke="#555" stroke-width="0.8"/>`;
    text(it.label, x + 42, 16);
    cy += 4;
  }
  return out;
}

export const page = (width: number, height: number, title: string, subtitle: string, body: string, footer: string[]) =>
  `<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}" viewBox="0 0 ${width} ${height}" font-family="Segoe UI, Arial, sans-serif">
<defs><pattern id="hatch" width="9" height="9" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><rect width="9" height="9" fill="#f1f1ee"/><line x1="0" y1="0" x2="0" y2="9" stroke="#c4c4c0" stroke-width="2"/></pattern></defs>
<rect width="100%" height="100%" fill="#fbfbf8"/>
<text x="40" y="48" font-size="34" font-weight="bold">${esc(title)}</text><text x="40" y="78" font-size="18" fill="#444">${esc(subtitle)}</text>
${body}
${footer.map((f, i) => `<text x="40" y="${height - 16 - (footer.length - 1 - i) * 22}" font-size="14" fill="#555">${esc(f)}</text>`).join("")}
</svg>`;
