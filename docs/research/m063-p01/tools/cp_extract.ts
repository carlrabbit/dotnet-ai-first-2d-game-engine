// Extracts text and embedded page images from the owner-supplied community plan PDF (kept outside Git).
// Usage: bun cp_extract.ts [first] [last]
import { getDocument, OPS } from "pdfjs-dist/legacy/build/pdf.mjs";
import { Resvg } from "@resvg/resvg-js";
import { readdirSync } from "node:fs";
import { dataPath, readJson, save, saveJson, sha256 } from "./lib/store.ts";
import { png } from "./lib/png.ts";
import { pdfPages } from "./lib/pdf.ts";

const dir = dataPath("docs", "community-plan");
const file = readdirSync(dir).find((f) => f.endsWith(".pdf"))!;
const path = `${dir}/${file}`;
const bytes = new Uint8Array(await Bun.file(path).arrayBuffer());
console.log(file, bytes.length, sha256(bytes));
const lockPath = `${import.meta.dir}/../sources.lock.json`, lock = readJson(lockPath);
lock["owner/community_plan"] = {
  title: "Lānaʻi Community Plan 2016 with Ordinance 4343, Bill 67 (2016) front matter and map book", suppliedAs: `owner's Drive Transfer folder, ${file}`,
  file: `docs/community-plan/${file}`, bytes: bytes.length, sha256: sha256(bytes), retrieved: lock["owner/community_plan"]?.retrieved ?? new Date().toISOString().slice(0, 10),
};
saveJson(lockPath, lock);
const pages = await pdfPages(path);
save(path.replace(/pdf$/, "txt"), pages.map((t, i) => `=== page ${i + 1}\n${t}`).join("\n"));

const assets = (d: string) => `${import.meta.dir}/node_modules/pdfjs-dist/${d}/`; // decoders shipped with pdfjs-dist
const doc = await getDocument({ data: bytes, verbosity: 0, wasmUrl: assets("wasm"), standardFontDataUrl: assets("standard_fonts") }).promise;
const [first = 1, last = doc.numPages] = process.argv.slice(2).map(Number);
for (let n = first; n <= last; n++) {
  if (!process.argv[2] && pages[n - 1]!.trim().length > 200) continue; // an explicit range extracts text pages too
  const page = await doc.getPage(n);
  const ops = await page.getOperatorList();
  const images: any[] = [];
  for (let i = 0; i < ops.fnArray.length; i++) {
    if (ops.fnArray[i] !== OPS.paintImageXObject && ops.fnArray[i] !== OPS.paintInlineImageXObject && ops.fnArray[i] !== OPS.paintImageMaskXObject) continue;
    const a = ops.argsArray[i][0];
    const id = typeof a === "string" ? a : a.data;
    const img: any = typeof id === "string" ? await new Promise((ok) => (id.startsWith("g_") ? page.commonObjs : page.objs).get(id, ok)) : a;
    if (img?.data) images.push(img);
  }
  console.log(n, images.map((m) => `${m.width}x${m.height} k${m.kind ?? "mask"}`).join(" ") || "no image");
  const m = images.sort((a, b) => b.width * b.height - a.width * a.height)[0];
  if (!m) continue;
  const rgba = new Uint8Array(m.width * m.height * 4);
  const stride = m.kind === 1 || m.kind === undefined ? (m.width + 7) >> 3 : 0;
  for (let y = 0; y < m.height; y++) for (let x = 0; x < m.width; x++) {
    const i = y * m.width + x;
    if (m.kind === 2) rgba.set([m.data[i * 3], m.data[i * 3 + 1], m.data[i * 3 + 2], 255], i * 4);
    else if (m.kind === 3) rgba.set(m.data.subarray(i * 4, i * 4 + 4), i * 4);
    else { const v = (m.data[y * stride + (x >> 3)] >> (7 - (x & 7))) & 1 ? 255 : 0; rgba.set([v, v, v, 255], i * 4); }
  }
  const full = png(m.width, m.height, rgba);
  // Downscale to a readable review copy.
  const w = Math.min(1600, m.width), h = Math.round((m.height * w) / m.width);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${w}" height="${h}"><image width="${w}" height="${h}" href="data:image/png;base64,${full.toString("base64")}"/></svg>`;
  save(`${dir}/pages/p${String(n).padStart(3, "0")}.png`, new Resvg(svg).render().asPng());
}
