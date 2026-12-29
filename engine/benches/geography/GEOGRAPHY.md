# Geography Bench

Developer tooling (M063) that turns the immutable Lānaʻi reference atlas and published asset packages into
editable game scenes and exports them as resolved exchange version 3. The engine never depends on it.

| Path | Content |
|---|---|
| `declarations/reference.ts` | Atlas layers: file, class, date, attribution, limits. Facts are cited by layer id. |
| `declarations/catalog.ts` | Adopted package ids and revisions with geographic tags and family interfaces. |
| `declarations/materialized/` | Committed textual declarations that are authoritative for their regions. |
| `examples/` | Hillside (60 m), coast (40 m), settlement (100 m). |
| `games/` | Independent Zombie Survival and Farm-Punk starting points; not games. |
| `src/` | Frames, shapes, grids, atlas, catalog, composition, lowering, export, maps, CLI. |

Other guides: [AUTHORING](AUTHORING.md), [API](API.md), [MODEL-INTEGRATION](MODEL-INTEGRATION.md), [REVIEW](REVIEW.md).

## Inputs

- Atlas: restore `Geography/References/Lanai/2026-12-27` from the Games root to a local directory outside
  Git (copy its `data/` contents). The committed manifest is `docs/research/m063-p01/archive-manifest.json`.
  Never write to the archive.
- Packages: `Artifacts/Sprites/Shared/Terrain/<id>` under the Games root, read only. Neither the producer
  nor its source is run or required.

## Coordinates

Atlas coordinates are EPSG:3750 minus (700000 E, 2290000 N). A site is a translation: `u` east, `n` north,
height `y`. The engine is Y up with `x = u` and `z = -n`; the manifest holds whole centimetres. Elevation has
no stated vertical datum. "unknown" (the source does not say) and "absent" (sea) are different values.

## Commands

From `engine/benches/geography` (Bun 1.4.5), with `$data` the restored atlas and `$games` the Games root:

```powershell
bun install --frozen-lockfile
bun test
bun run typecheck
bun src/cli.ts verify-atlas --data $data
bun src/cli.ts catalog --data $data --games $games
bun src/cli.ts export --data $data --games $games --out ../../../artifacts/greenfield/m063/export
bun src/cli.ts recompose --data $data --games $games --out ../../../artifacts/greenfield/m063/recomposition
bun src/cli.ts characterize --data $data --games $games --out ../../../artifacts/greenfield/m063/characterize
```

`export` without `--out` writes to `<games>/Artifacts/Geography/<scene>`. Produce and verify locally first,
then replace only that scene's directory there ([shared artifacts](../../../docs/greenfield/shared-artifacts.md)).
`--scene` limits a command to one scene. `materialize` rewrites the committed settlement garden declaration
and discards its edits.

Each export holds `manifest.json`, `packages/<id>` (byte identical, receipt verified), `checks.json`,
`provenance.json`, and nothing else. Review maps go to `<games>/Review/GeographyBench/M063/<scene>` (with
`--out`, to `<out>/review/<scene>`). The export is staged in a local temporary directory, validated,
and only then replaces the scene directory, removing what is no longer part of it; a failure before that
leaves the published one untouched. Publication is not atomic and no previous version is kept: repair an
interrupted one by exporting again. Consumers validate the manifest digest and package receipts before use,
as `isCompleteExport` does. From `engine/`:

```powershell
dotnet run -c Release --project src/Engine.Viewer -- verify --manifest $export/manifest.json --checks $export/checks.json
dotnet run -c Release --project src/Engine.Viewer -- capture --scene manifest --manifest $export/manifest.json --profile hv05 --target 30,1,-30 --zoom 0.5 --width 1920 --height 1080 --out $out
dotnet run -c Release --project src/Engine.Viewer -- register --manifest $export/manifest.json --backend vulkan --out $out
```

`register` compares 120 pan, viewport and zoom views with a CPU composition by the producer's rule; large
sites take several minutes. It reports `Color` differences and, of those, `Unexplained`: anything but
another candidate's own sample at a depth the renderer cannot separate from the winner. Pixels beside freely
placed objects are `Ineligible`, because the producer's integer rule does not describe them.

## Limits

- No terrain height, slope or water surface exists at runtime. Relief is authored as modules and contexts,
  and grading is recorded as an interpretation.
- The 10 m elevation model cannot place a step of a few metres; the authored position is an interpretation.
- Physical contributions that only share a face leave a clear segment along it. Overlap them where
  obstruction must be continuous, and add a segment check on the joint.
- Navigation domains are authored; nothing walkable or blocked is inferred from visuals.
