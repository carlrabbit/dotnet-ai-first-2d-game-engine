# Lānaʻi atlas source archive, edition 2026-12-27

Private copy of the source files behind the M063 P01 atlas. It is shared reference data for both games, not a game derivative or a transfer package. The raw data is not in Git.

- **Location:** owner's Google Drive, `Games/Geography/References/Lanai/2026-12-27/`.
- **Contents:** `data/` (same layout as the tools' `M063_DATA` directory), `sources.lock.json` (acquisition lock as committed), `manifest.json` and this file.
- **Manifest:** `manifest.json` in the archive, committed here as [archive-manifest.json](archive-manifest.json). Each entry gives relative path, bytes, SHA-256, kind, source URL, edition, retrieval date, attribution and restriction.

## Size

The manifest lists 79 files, 154,123,416 bytes. `manifest.json` and this file are not listed in it.

| Group | Files | Bytes |
|---|---:|---:|
| `data/vector/` | 45 | 70,278,400 |
| `data/soil/` (NRCS archive) | 1 | 45,226,569 |
| `data/docs/` | 30 | 21,369,598 |
| `data/raster/` | 2 | 17,175,194 |
| `sources.lock.json` | 1 | 73,655 |

## What is original

- Documents, the elevation GeoTIFF, the NRCS `.7z` and the owner-supplied plan are the bytes as received.
- The 45 vector files are **normalized**: GeoJSON merged from paged state GIS queries. The raw responses and service metadata responses were not retained.
- `*.meta.json` sidecars record retrieval. The tools need them to reuse a file instead of fetching it again.

## Missing and restricted

- Every file named in the acquisition lock is archived, and each matched the lock's checksum before copying.
- `data/docs/economy/Lanai-map.jpg` is not in the lock and has no sidecar. Its URL comes from the saved MEDB page that references it.
- Nothing was withheld from the private copy. **Do not redistribute:** no redistribution terms were reviewed or granted for the MEDB page and images, the CEDS report or the Community Plan. State GIS layers rely on the download page's public-domain statement; individual layers state no terms of their own, and several carry credits (see each entry).
- Left out because they can be regenerated: extracted text and plan page images, the extracted soil database and its derived table, and generated maps. Investigation scratch files and probe responses were also left out.
- Never acquired: the items listed under gaps in `FINDINGS.md`.

## Restore

From a checkout of this research folder, with Bun 1.4.5:

1. Copy the **contents** of the edition's `data/` directory into a new, empty directory outside Git. Do not point `M063_DATA` at the archive itself, because the tools write into it.
2. Check the copy against the manifest. In PowerShell, from that new directory, with `$manifest` set to the path of `manifest.json`:

```powershell
(Get-Content $manifest -Raw | ConvertFrom-Json).files | Where-Object path -like 'data/*' | Where-Object { $p = $_.path.Substring(5); -not (Test-Path $p) -or (Get-FileHash $p -Algorithm SHA256).Hash -ne $_.sha256 } | ForEach-Object path
```

No output means every file is present and identical.

3. Set `M063_DATA` to the new directory, then from `tools/`:

```sh
bun install --frozen-lockfile
bun soils.ts        # extracts the NRCS archive (needs Windows tar or bsdtar) and builds the unit table
bun summarize.ts
bun overlay.ts
bun candidates.ts
bun render.ts
```

`bun cp_extract.ts` re-extracts plan text and pages if wanted. Do not run `acquire.ts` to restore: it contacts the services and rewrites the lock.

## Verification on 2026-12-28

- All 79 destination files matched their local originals by size and SHA-256, read through the Drive for desktop mount. No destination file existed beforehand.
- A restore from the archive into an empty directory ran the five scripts above without fetching data, and left every committed table and all 12 maps unchanged.
- Drive's server listed the edition folder as private with the owner as its only permission. Sizes of the manifest and five data files matched on the server; server-side checksums were not checked.
- Local originals were not deleted.

A later edition goes in a new dated directory. Never overwrite a file in this one.
