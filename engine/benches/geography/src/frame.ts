/**
 * Coordinate frames. The reference atlas is EPSG:3750 (NAD83(HARN) / UTM 4N) minus a fixed origin:
 * x east, z north, metres. The engine is Y up and right handed, so with x east its +Z points SOUTH.
 * A site is a translation within the atlas; no scale, rotation or datum change happens here.
 */
export const ATLAS_ORIGIN_3750 = { e: 700_000, n: 2_290_000 } as const;

/** A point of the atlas frame, metres east and north of the atlas origin. */
export type AtlasPoint = { readonly east: number; readonly north: number };

/** A point relative to a site origin: metres east (u) and north (n). Authoring uses these. */
export type SitePoint = { readonly u: number; readonly n: number };

/** The engine's ground plane: metres along +X (east) and +Z (south). */
export type EnginePoint = { readonly x: number; readonly z: number };

export const fromProjected = (e: number, n: number): AtlasPoint => ({
  east: e - ATLAS_ORIGIN_3750.e,
  north: n - ATLAS_ORIGIN_3750.n,
});

export const toProjected = (p: AtlasPoint): [number, number] => [
  p.east + ATLAS_ORIGIN_3750.e,
  p.north + ATLAS_ORIGIN_3750.n,
];

export const toSite = (origin: AtlasPoint, p: AtlasPoint): SitePoint => ({ u: p.east - origin.east, n: p.north - origin.north });
export const toAtlas = (origin: AtlasPoint, p: SitePoint): AtlasPoint => ({ east: origin.east + p.u, north: origin.north + p.n });

/** North is engine -Z. Negative zero is normalized so that round trips compare equal. */
export const toEngine = (p: SitePoint): EnginePoint => ({ x: p.u + 0, z: 0 - p.n });
export const fromEngine = (p: EnginePoint): SitePoint => ({ u: p.x + 0, n: 0 - p.z });

/** Metres to signed Int32 centimetres, the exchange unit. Refuses what the manifest cannot hold. */
export function centimetres(metres: number): number {
  const value = Math.round(metres * 100) + 0;
  if (!Number.isFinite(value) || value < -2147483648 || value > 2147483647) throw new Error(`${metres} m is not representable`);
  return value;
}
