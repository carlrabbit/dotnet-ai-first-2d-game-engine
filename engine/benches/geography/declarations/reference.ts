/**
 * The reference layers the examples read. Observed facts: never edited here. Game interpretations live in
 * the examples and games and cite these ids. Exact URLs, checksums and attributions are in
 * docs/research/m063-p01/sources.lock.json and archive-manifest.json.
 */
export type LayerDeclaration = {
  readonly id: string;
  readonly file: string;
  readonly class: "observed" | "compiled" | "modelled" | "historical";
  readonly date: string;
  readonly attribution: string;
  readonly limits: string;
};

const layer = (id: string, file: string, kind: LayerDeclaration["class"], date: string, attribution: string, limits: string): LayerDeclaration =>
  ({ id, file, class: kind, date, attribution, limits });
const vector = (id: string, kind: LayerDeclaration["class"], date: string, attribution: string, limits: string) =>
  layer(id, `vector/${id}.geojson`, kind, date, attribution, limits);

export const layers: readonly LayerDeclaration[] = [
  layer("dem", "raster/usgs10m_lanai.tif", "compiled", "retrieved 2026-12-27", "USGS; Hawaii Statewide GIS Program",
    "10 m cells; vertical datum not stated; zero shift against the coastline is not established"),
  vector("coastline", "compiled", "retrieved 2026-12-27", "USGS; Hawaii Statewide GIS Program", "derived from 1983 line graphs"),
  vector("roads", "compiled", "retrieved 2026-12-27", "Hawaii Statewide GIS Program", "centre lines; no surveyed width or surface"),
  vector("soils", "observed", "SSURGO 2026-10-01 (units joined by symbol)", "USDA NRCS", "mapped at 1:24,000; a unit is not a point sample"),
  vector("cah_landcover", "modelled", "edits to 2014", "USGS, US Forest Service, University of Hawaiʻi", "classification, not a current field survey"),
  vector("geology", "compiled", "2007", "Sherrod et al. 2007, USGS", "regional units"),
  vector("pineapple1937", "historical", "1937", "Hawaii Statewide GIS Program", "final QA/QC not performed; outline generalised"),
  vector("alum1980", "historical", "1978-80", "Hawaii Statewide GIS Program", "agricultural use of that survey only"),
  vector("moisture", "modelled", "2012", "Price et al. 2012", "moisture zones"),
  vector("streams", "compiled", "2008", "Hawaii DAR", "permanence conflicts with NHD 2022"),
];
