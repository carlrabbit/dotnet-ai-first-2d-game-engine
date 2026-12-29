// Local (out-of-Git) data store. Override with M063_DATA; default is a sibling of the repository.
import { mkdirSync, readFileSync, writeFileSync, existsSync } from "node:fs";
import { createHash } from "node:crypto";
import { join, resolve, dirname } from "node:path";

export const TOOLS = resolve(import.meta.dir, "..");
export const REPO = resolve(TOOLS, "../../../..");
export const DATA = resolve(process.env.M063_DATA ?? join(REPO, "..", "m063-geography-data"));
export const REVIEW = resolve(TOOLS, "..", "review");

export const dataPath = (...p: string[]) => join(DATA, ...p);
export const sha256 = (b: Uint8Array | string) => createHash("sha256").update(b).digest("hex");

export function save(path: string, content: Uint8Array | string) {
  mkdirSync(dirname(path), { recursive: true });
  writeFileSync(path, content);
}
export const readJson = <T = any>(path: string): T => JSON.parse(readFileSync(path, "utf8")) as T;
export const saveJson = (path: string, value: unknown) => save(path, JSON.stringify(value, null, 1) + "\n");

/** Fetch bytes once, keep them locally, and describe what was retrieved. `force` refetches. */
export async function download(url: string, rel: string, init?: RequestInit, force = false) {
  const path = dataPath(rel);
  let retrieved: string;
  const meta = path + ".meta.json";
  if (!force && existsSync(path) && existsSync(meta)) retrieved = readJson(meta).retrieved;
  else {
    const res = await fetch(url, { ...init, headers: { "User-Agent": "geography-research-client", ...(init?.headers ?? {}) } });
    if (!res.ok) throw new Error(`${res.status} ${res.statusText} for ${url}`);
    save(path, new Uint8Array(await res.arrayBuffer()));
    retrieved = new Date().toISOString().slice(0, 10);
    saveJson(meta, { url, retrieved, contentType: res.headers.get("content-type"), lastModified: res.headers.get("last-modified") });
  }
  const bytes = readFileSync(path);
  return { path, rel, url, retrieved, bytes: bytes.length, sha256: sha256(bytes) };
}
