# Authoring a scene

A scene is an `Example`: a name, an atlas origin, an extent and a `compose` function over a `Composer`
(`examples/coast.ts` is a compact one). Composition is deterministic; randomness comes only from seeded
`distribute`.

1. Record what the atlas says: `siteFacts`, `elevationGrid`, `atlas.features`. Add each interpretation or
   fiction as its own `fact`, never as an observation.
2. Declare `region`s (mark protected ones) and `require` constraints: `hard` and `protection` block export
   when unmet; `preference` is reported.
3. `place` packages by region and slot. The id `region/slot` is stable identity.
4. Declare physics with `solid` (follows a placement) or `physical` (no visual, for joints). Every
   contribution names both `vision` and `movement`, with `null` where it has none. Map names come from the
   package.
5. Declare `material`, `restrict`, `domain`, `obstacle`, `connect` and `walker`.
6. State expectations with `route` and `sight`; `verify` runs them through the engine.

A new package is adopted by adding its id and revision (leading digits of the SHA-256 of `SHA256SUMS`) to
`declarations/catalog.ts`. A changed package fails with `StaleRevision` until the new revision is written
there; exporting then revalidates every placement that uses it. Joined frames must be attachment frames
with the orientation their family requires (identity unless the entry states `facing`), and must meet in
position and orientation where they are placed.

## Materialize and recompose

`materialize(scene, region)` turns one generated region into a textual declaration that then replaces the
generator for that region. The region owns its placements, the physics (`solid`) and domain cuts
(`obstacle`) that follow them, and its independent `physical` contributions. Domains, materials, connections,
walkers, routes and constraints stay shared declarations. Declared content that is duplicated, or whose id
does not belong to the region, is refused. A moved placement takes its physics and cuts with it.

Constraints that depend on placements must be given to `require` as functions: they are judged on the
resolved content, so a manual edit cannot pass on the strength of what was generated. An adopted asset
revision that the declaration predates, or an atlas digest other than the current one, is reported as an unmet
preference; the declaration keeps its provenance and nothing is rematerialized.

`recompose(declaration, generated, { protect, bounds, accept })` updates what nobody edited or protected and
reports the rest as conflicts. Nothing outside the region changes. An update needs both its current and its
new position inside the bounds; `accept` overrides an edit or protection, never the bounds. While something
of an asset is retained unresolved, the declaration keeps the older revision of that asset and the older
atlas digest. The CLI `recompose` command reports; it does not rewrite the committed declaration.
