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
there; exporting then revalidates every placement that uses it.

## Materialize and recompose

`materialize(scene, region)` turns one generated region into a textual declaration that then replaces the
generator for that region. Edit it freely. `recompose(declaration, generated, { protect, bounds, accept })`
updates only placements nobody edited or protected, inside the bounds, and reports the rest as conflicts.
Nothing outside the region changes. The CLI `recompose` command reports; it does not rewrite the committed
declaration.
