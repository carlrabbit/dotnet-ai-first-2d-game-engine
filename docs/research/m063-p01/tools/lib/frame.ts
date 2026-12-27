// Local metric frame for the atlas: a pure translation of NAD83(HARN) / UTM 4N (EPSG:3750), x east, z north.
// (The engine's X/Z axes and handedness are a consumer decision; nothing here fixes them.)
import proj4 from "proj4";

export const ORIGIN_3750 = { e: 700_000, n: 2_290_000 } as const;
export const UTM4N = "+proj=utm +zone=4 +ellps=GRS80 +towgs84=0,0,0,0,0,0,0 +units=m +no_defs";

export const toLocal = ([e, n]: number[]) => [e! - ORIGIN_3750.e, n! - ORIGIN_3750.n] as [number, number];
export const fromLocal = ([x, z]: number[]) => [x! + ORIGIN_3750.e, z! + ORIGIN_3750.n] as [number, number];
/** Assumes NAD83(HARN) ≈ WGS84 (metre-level difference); good enough for locating, not for survey work. */
export const lonLatToUtm = (lon: number, lat: number) => proj4("WGS84", UTM4N, [lon, lat]) as [number, number];
export const utmToLonLat = (e: number, n: number) => proj4(UTM4N, "WGS84", [e, n]) as [number, number];
