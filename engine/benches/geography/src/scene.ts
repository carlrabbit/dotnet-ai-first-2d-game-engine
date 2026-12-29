/**
 * Authored geographic intent composed into a resolved scene. Authoring is in site metres (u east,
 * n north) and game height y; the resolved scene is plain data that export turns into exchange v3.
 * Composition is deterministic: the same declarations, atlas and packages give the same scene.
 */
import { packageOf, type Catalog, type Package } from "./catalog.ts";
import { centimetres, toEngine, type AtlasPoint, type SitePoint } from "./frame.ts";
import { Shape, quantize, type CmPolygon, type XY } from "./geometry.ts";
import { lower, type Rect } from "./lower.ts";
import { footprint } from "./place.ts";
import { canonical, sha256 } from "./random.ts";
import type { MaterializedRegion } from "./materialize.ts";

export type At = SitePoint & { readonly y: number };
export type Placement = { id: string; region: string; asset: string; u: number; n: number; y: number };
export type Roles = Readonly<Record<string, string | null>>;
export type Contribution = { id: string; region: string; asset: string; roles: Roles; u: number; n: number; y: number };
export type Level = "hard" | "preference" | "protection";
export type Constraint = { kind: Level; name: string; satisfied: boolean; detail: string };
export type Location = { context: string; u: number; n: number; y?: number };
export type Walker = { name: string; domains: string[]; connections: string[]; radius: number };
export type Route = { name: string; walker: string; from: Location; to: Location; expect: "Success" | "Unreachable" | "InvalidStart" | "InvalidGoal" | "NoDomain" };
export type Sight = { name: string; role: string; from: At; to: At; blocked: boolean };
export type Region = { name: string; role: string; shape: Shape; protect: boolean };

export type Scene = {
  name: string;
  profile: string;
  origin: AtlasPoint;
  extent: { width: number; height: number };
  contexts: string[];
  placements: Placement[];
  physical: Contribution[];
  materials: Rect[];
  restrictions: Rect[];
  loweringError: { material: string; context: string; square_metres: number }[];
  domains: { id: string; context: string; polygons: CmPolygon[] }[];
  connections: { id: string; from: Location; to: Location; bidirectional: boolean }[];
  walkers: Walker[];
  routes: Route[];
  sight: Sight[];
  regions: Region[];
  constraints: Constraint[];
  facts: string[];
  inputs: { atlas: string; assets: Record<string, string> };
  requiredRoles: string[];
};

type Obstacle = { placement: string; domain: string; margin: number };

export class Composer {
  private readonly placements = new Map<string, Placement>();
  private readonly contributions: (Contribution | { id: string; region: string; roles: Roles; of: string })[] = [];
  private readonly regions = new Map<string, Region>();
  private readonly materialShapes: { context: string; material: string; shape: Shape }[] = [];
  private readonly restrictionShapes: { context: string; shape: Shape }[] = [];
  private readonly domainShapes: { id: string; context: string; shape: Shape }[] = [];
  private readonly obstacles: Obstacle[] = [];
  private readonly connections: Scene["connections"] = [];
  private readonly walkers: Walker[] = [];
  private readonly routes: Route[] = [];
  private readonly segments: Sight[] = [];
  private readonly constraints: Constraint[] = [];
  private readonly facts: string[] = [];
  private readonly contexts = ["ground"];
  private atlasDigest = "none";

  constructor(
    readonly name: string,
    readonly catalog: Catalog,
    readonly origin: AtlasPoint,
    readonly extent: { width: number; height: number },
    private readonly materialized: readonly MaterializedRegion[] = [],
  ) {}

  /** A semantic region: a name for a place, independent of storage or runtime partitions. */
  region(name: string, role: string, shape: Shape, protect = false): Shape {
    if (this.regions.has(name)) throw new Error(`region '${name}' is declared twice`);
    this.regions.set(name, { name, role, shape, protect });
    return shape;
  }

  /** Places one produced package. The id is the region and a slot name: no coordinate, model or file. */
  place(region: string, slot: string, asset: string, at: At): Placement {
    if (!this.regions.has(region)) throw new Error(`unknown region '${region}'`);
    packageOf(this.catalog, asset);
    const id = `${region}/${slot}`;
    if (this.placements.has(id)) throw new Error(`placement '${id}' is declared twice`);
    const placement = { id, region, asset, u: at.u, n: at.n, y: at.y };
    this.placements.set(id, placement);
    return placement;
  }

  /** Physical geometry that follows a placement: role names to produced ground map names, or null. */
  solid(placement: Placement, part: string, roles: Roles) {
    this.contributions.push({ id: `${placement.id}#${part}`, region: placement.region, roles, of: placement.id });
  }

  /** Physical geometry with no visual of its own, such as the overlap that closes a seam. */
  physical(region: string, slot: string, asset: string, roles: Roles, at: At) {
    this.contributions.push({ id: `${region}/${slot}`, region, asset, roles, u: at.u, n: at.n, y: at.y });
  }

  material(context: string, material: string, shape: Shape) { this.materialShapes.push({ context, material, shape }); }
  restrict(context: string, shape: Shape) { this.restrictionShapes.push({ context, shape }); }

  context(name: string) {
    if (!this.contexts.includes(name)) this.contexts.push(name);
  }

  /** Authored walkable extent. Nothing else makes ground walkable. */
  domain(id: string, context: string, shape: Shape) {
    this.context(context);
    this.domainShapes.push({ id, context, shape });
  }

  /** Cuts the evaluated footprint of a placement out of a domain: authored, not inferred by the runtime. */
  obstacle(placement: Placement, domain: string, margin = 0) { this.obstacles.push({ placement: placement.id, domain, margin }); }

  connect(id: string, from: Location, to: Location, bidirectional = true) { this.connections.push({ id, from, to, bidirectional }); }
  walker(walker: Walker) { this.walkers.push(walker); }
  route(route: Route) { this.routes.push(route); }
  sight(sight: Sight) { this.segments.push(sight); }
  require(kind: Level, name: string, satisfied: boolean, detail: string) { this.constraints.push({ kind, name, satisfied, detail }); }
  fact(text: string) { this.facts.push(text); }
  basedOn(atlasDigest: string) { this.atlasDigest = atlasDigest; }

  /** The placements declared so far, for checks an example makes on its own composition. */
  current(): Placement[] { return [...this.placements.values()]; }

  resolve(requiredRoles = ["vision", "movement"]): Scene {
    // Materialized regions are authoritative: what was generated for them is replaced, not merged.
    const placements = new Map(this.placements);
    for (const region of this.materialized) {
      if (region.scene !== this.name) continue;
      if (!this.regions.has(region.region)) throw new Error(`materialized region '${region.region}' no longer exists`);
      for (const [id, p] of placements) if (p.region === region.region) placements.delete(id);
      for (const p of region.placements) {
        packageOf(this.catalog, p.asset);
        placements.set(p.id, { id: p.id, region: region.region, asset: p.asset, u: p.u, n: p.n, y: p.y });
      }
    }

    const physical: Contribution[] = this.contributions.flatMap((c) => {
      if (!("of" in c)) return [c];
      const p = placements.get(c.of);
      return p ? [{ id: c.id, region: c.region, asset: p.asset, roles: c.roles, u: p.u, n: p.n, y: p.y }] : [];
    });
    for (const c of physical) {
      const pack = packageOf(this.catalog, c.asset);
      for (const map of Object.values(c.roles)) if (map !== null && !pack.maps.has(map)) throw new Error(`${c.id}: '${c.asset}' has no ground map '${map}'`);
      for (const role of requiredRoles) if (!(role in c.roles)) throw new Error(`${c.id}: the role '${role}' is not declared (use null when empty)`);
    }

    const engine = (shape: Shape) =>
      Shape.union(shape.polygons().map((p) => {
        const flip = (r: readonly XY[]) => r.map(([u, n]) => { const q = toEngine({ u, n }); return [q.x, q.z] as XY; });
        return Shape.polygon(flip(p.outer), p.holes.map(flip));
      }));

    const domains = this.domainShapes.map(({ id, context, shape }) => {
      let free = shape;
      for (const o of this.obstacles.filter((o) => o.domain === id)) {
        const p = placements.get(o.placement);
        if (p) free = free.difference(footprint(packageOf(this.catalog, p.asset), p).buffer(o.margin));
      }
      return { id, context, polygons: quantize(engine(free), `domain '${id}'`) };
    });

    const lowered = lower(this.materialShapes.map((m) => ({ context: m.context, material: m.material, shape: engine(m.shape) })), 0.5);
    const restricted = lower(this.restrictionShapes.map((m) => ({ context: m.context, material: "restricted", shape: engine(m.shape) })), 0.5);

    const assets: Record<string, string> = {};
    for (const x of [...placements.values(), ...physical]) assets[x.asset] = packageOf(this.catalog, x.asset).revision;
    const byId = <T extends { id: string }>(a: T, b: T) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0);
    return {
      name: this.name, profile: this.catalog.profile.name, origin: this.origin, extent: this.extent, contexts: this.contexts,
      placements: [...placements.values()].sort(byId), physical: physical.sort(byId),
      materials: lowered.rects, restrictions: restricted.rects,
      loweringError: lowered.error, domains, connections: this.connections, walkers: this.walkers, routes: this.routes,
      sight: this.segments, regions: [...this.regions.values()], constraints: this.constraints, facts: this.facts,
      inputs: { atlas: this.atlasDigest, assets }, requiredRoles,
    };
  }
}

export const unsatisfied = (scene: Scene) => scene.constraints.filter((c) => !c.satisfied);

/** Identifies the resolved content, so that stale outputs can be told from current ones. */
export const digestOf = (scene: Scene) =>
  sha256(canonical({ ...scene, regions: scene.regions.map((r) => ({ name: r.name, polygons: r.shape.polygons() })) }));

export const cm = centimetres;
export type { Package };
