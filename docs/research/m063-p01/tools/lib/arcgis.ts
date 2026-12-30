export const STATE_GIS = "https://geodata.hawaii.gov/arcgis/rest/services";
export const NATIVE_WKID = 3750; // NAD83(HARN) / UTM zone 4N, metres: the services' storage CRS

export type Feature = { type: "Feature"; properties: Record<string, any>; geometry: any };
export type Collection = { type: "FeatureCollection"; features: Feature[] };

export async function getJson(url: string, params: Record<string, string>): Promise<any> {
  const res = await fetch(url, { method: "POST", body: new URLSearchParams(params) });
  if (!res.ok) throw new Error(`${res.status} for ${url}`);
  const json = (await res.json()) as any;
  if (json.error) throw new Error(`${url}: ${JSON.stringify(json.error)}`);
  return json;
}

export const layerInfo = (service: string, layer: number) => getJson(`${STATE_GIS}/${service}/MapServer/${layer}`, { f: "json" });

/** Every feature intersecting an envelope (given in the native CRS), following pagination. */
export async function queryAll(service: string, layer: number, envelope: number[], where = "1=1"): Promise<Collection> {
  const url = `${STATE_GIS}/${service}/MapServer/${layer}/query`;
  const base = {
    where, geometry: envelope.join(","), geometryType: "esriGeometryEnvelope", inSR: String(NATIVE_WKID),
    spatialRel: "esriSpatialRelIntersects",
  };
  const expected: number = (await getJson(url, { ...base, returnCountOnly: "true", f: "json" })).count;
  const features: Feature[] = [];
  while (features.length < expected) {
    const page = await getJson(url, {
      ...base, outFields: "*", outSR: String(NATIVE_WKID), orderByFields: "objectid",
      resultOffset: String(features.length), resultRecordCount: "500", f: "geojson",
    });
    if (!page.features?.length) break;
    features.push(...page.features);
  }
  if (features.length !== expected) throw new Error(`${service}/${layer}: got ${features.length} of ${expected}`);
  return { type: "FeatureCollection", features };
}
