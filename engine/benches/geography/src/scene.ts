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
export type Contribution = { id: string; region: string; asset: string; roles: Roles; u: number; n: number; y: number; /** The placement it follows. */ of?: string; part?: string };
/** What a placement cuts out of a domain: its conservative bounds, a disc or a box of half extents. */
export type ObstacleShape = "bounds" | { radius: number } | { half: [number, number] };
export type Obstacle = { placement: string; domain: string; shape: ObstacleShape; margin: number };
export type Check = { satisfied: boolean; detail: string };
/** The content a constraint judges: what will be exported, materialized declarations included. */
export type Resolved = { placements: ReadonlyMap<string, Placement>; physical: readonly Contribution[] };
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
  obstacles: Obstacle[];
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

export class Composer {
  private readonly placements = new Map<string, Placement>();
  private readonly contributions: Contribution[] = [];
  private readonly regions = new Map<string, Region>();
  private readonly materialShapes: { context: string; material: string; shape: Shape }[] = [];
  private readonly restrictionShapes: { context: string; shape: Shape }[] = [];
  private readonly domainShapes: { id: string; context: string; shape: Shape; merge?: { grow: number; shrink: number } }[] = [];
  private readonly obstacles: Obstacle[] = [];
  private readonly connections: Scene["connections"] = [];
  private readonly walkers: Walker[] = [];
  private readonly routes: Route[] = [];
  private readonly segments: Sight[] = [];
  private readonly constraints: { kind: Level; name: string; check: (r: Resolved) => Check }[] = [];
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
    this.contribution({ id: `${placement.id}#${part}`, region: placement.region, asset: placement.asset, roles, u: placement.u, n: placement.n, y: placement.y, of: placement.id, part });
  }

  /** Physical geometry with no visual of its own, such as the overlap that closes a seam. */
  physical(region: string, slot: string, asset: string, roles: Roles, at: At) {
    if (!this.regions.has(region)) throw new Error(`unknown region '${region}'`);
    this.contribution({ id: `${region}/${slot}`, region, asset, roles, u: at.u, n: at.n, y: at.y });
  }

  private contribution(c: Contribution) {
    if (this.contributions.some((held) => held.id === c.id)) throw new Error(`physical contribution '${c.id}' is declared twice`);
    this.contributions.push(c);
  }

  material(context: string, material: string, shape: Shape) { this.materialShapes.push({ context, material, shape }); }
  restrict(context: string, shape: Shape) { this.restrictionShapes.push({ context, shape }); }

  context(name: string) {
    if (!this.contexts.includes(name)) this.contexts.push(name);
  }

  /**
   * Authored walkable extent. Nothing else makes ground walkable. `merge` grows and then shrinks the union
   * of the domain's obstacles, so that obstacles nearer than that are one obstruction.
   */
  domain(id: string, context: string, shape: Shape, merge?: { grow: number; shrink: number }) {
    this.context(context);
    this.domainShapes.push({ id, context, shape, ...(merge ? { merge } : {}) });
  }

  /**
   * Cuts what a placement occupies out of a domain: authored, not inferred by the runtime. It belongs to
   * the placement's region, so it moves and disappears with the placement.
   */
  obstacle(placement: Placement, domain: string, margin = 0, shape: ObstacleShape = "bounds") {
    this.obstacles.push({ placement: placement.id, domain, shape, margin });
  }

  connect(id: string, from: Location, to: Location, bidirectional = true) { this.connections.push({ id, from, to, bidirectional }); }
  walker(walker: Walker) { this.walkers.push(walker); }
  route(route: Route) { this.routes.push(route); }
  sight(sight: Sight) { this.segments.push(sight); }
  /**
   * A constraint. One that depends on placements must be a function: it is evaluated on the resolved
   * content, after materialized declarations replaced what was generated.
   */
  require(kind: Level, name: string, check: (resolved: Resolved) => Check): void;
  require(kind: Level, name: string, satisfied: boolean, detail: string): void;
  require(kind: Level, name: string, check: boolean | ((resolved: Resolved) => Check), detail = "") {
    this.constraints.push({ kind, name, check: typeof check === "function" ? check : () => ({ satisfied: check, detail }) });
  }
  fact(text: string) { this.facts.push(text); }
  basedOn(atlasDigest: string) { this.atlasDigest = atlasDigest; }

  /** The placements declared so far, for checks an example makes on its own composition. */
  current(): Placement[] { return [...this.placements.values()]; }

  resolve(requiredRoles = ["vision", "movement"]): Scene {
    // A materialized region is authoritative for its placements, the physics and obstacles that follow them
    // and its independent physical contributions. Nothing generated for it survives; domains, materials,
    // connections and constraints stay shared declarations.
    const placements = new Map(this.placements);
    let physical = [...this.contributions];
    let obstacles = [...this.obstacles];
    const owned = this.materialized.filter((m) => m.scene === this.name);
    const staleness: typeof this.constraints = [];
    for (const [index, region] of owned.entries()) {
      const name = region.region;
      if (!this.regions.has(name)) throw new Error(`materialized region '${name}' no longer exists`);
      if (owned.findIndex((m) => m.region === name) !== index) throw new Error(`region '${name}' is materialized twice: ownership is ambiguous`);
      for (const [id, p] of placements) if (p.region === name) placements.delete(id);
      physical = physical.filter((c) => c.region !== name);
      obstacles = obstacles.filter((o) => this.placements.get(o.placement)?.region !== name);
      const claim = (id: string, taken: boolean) => {
        if (!id.startsWith(`${name}/`)) throw new Error(`'${id}' does not belong to the materialized region '${name}'`);
        if (taken) throw new Error(`materialized region '${name}': '${id}' is declared twice`);
      };
      for (const p of region.placements) {
        claim(p.id, placements.has(p.id));
        packageOf(this.catalog, p.asset);
        placements.set(p.id, { id: p.id, region: name, asset: p.asset, u: p.u, n: p.n, y: p.y });
        for (const solid of p.solids ?? []) {
          const id = `${p.id}#${solid.part}`;
          claim(id, physical.some((c) => c.id === id));
          physical.push({ id, region: name, asset: p.asset, roles: solid.roles, u: p.u, n: p.n, y: p.y, of: p.id, part: solid.part });
        }
        for (const o of p.obstacles ?? []) {
          if (!this.domainShapes.some((d) => d.id === o.domain)) throw new Error(`'${p.id}': unknown domain '${o.domain}'`);
          obstacles.push({ placement: p.id, ...o });
        }
      }
      for (const c of region.physical ?? []) {
        claim(c.id, physical.some((held) => held.id === c.id));
        physical.push({ id: c.id, region: name, asset: c.asset, roles: c.roles, u: c.u, n: c.n, y: c.y });
      }

      const outside = [...region.placements, ...(region.physical ?? [])]
        .filter((p) => !(p.u >= 0 && p.u <= this.extent.width && p.n >= 0 && p.n <= this.extent.height && Number.isFinite(p.y)));
      staleness.push({ kind: "hard", name: `materialized region '${name}' lies within the site`, check: () => ({ satisfied: outside.length === 0, detail: outside.map((p) => p.id).join(", ") || "all inside" }) });
      if (region.inputs.atlas !== this.atlasDigest)
        staleness.push({ kind: "preference", name: `materialized region '${name}' was declared against the current atlas`, check: () => ({ satisfied: false, detail: `declared against ${region.inputs.atlas.slice(0, 16)}, current ${this.atlasDigest.slice(0, 16)}` }) });
      const stale = Object.entries(region.inputs.assets)
        .filter(([id, revision]) => this.catalog.packages.has(id) && this.catalog.packages.get(id)!.revision !== revision &&
          [...region.placements, ...(region.physical ?? [])].some((p) => p.asset === id))
        .map(([id]) => id);
      if (stale.length)
        staleness.push({ kind: "preference", name: `materialized region '${name}' was declared against the current asset revisions`, check: () => ({ satisfied: false, detail: stale.join(", ") }) });
    }

    // What follows a placement follows where it ended up.
    physical = physical.flatMap((c) => {
      if (!c.of) return [c];
      const p = placements.get(c.of);
      return p ? [{ ...c, asset: p.asset, u: p.u, n: p.n, y: p.y }] : [];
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

    const occupied = (o: Obstacle) => {
      const p = placements.get(o.placement);
      if (!p) return Shape.empty;
      const area = o.shape === "bounds" ? footprint(packageOf(this.catalog, p.asset), p)
        : "radius" in o.shape ? Shape.circle(p.u, p.n, o.shape.radius)
        : Shape.rect(p.u - o.shape.half[0], p.n - o.shape.half[1], p.u + o.shape.half[0], p.n + o.shape.half[1]);
      return area.buffer(o.margin);
    };
    const domains = this.domainShapes.map(({ id, context, shape, merge }) => {
      // Placement order: the same content gives the same rings whether generated or declared.
      let cut = Shape.union(obstacles.filter((o) => o.domain === id).sort((a, b) => (a.placement < b.placement ? -1 : a.placement > b.placement ? 1 : 0)).map(occupied));
      if (merge) cut = cut.buffer(merge.grow).buffer(-merge.shrink);
      return { id, context, polygons: quantize(engine(shape.difference(cut)), `domain '${id}'`) };
    });

    const lowered = lower(this.materialShapes.map((m) => ({ context: m.context, material: m.material, shape: engine(m.shape) })), 0.5);
    const restricted = lower(this.restrictionShapes.map((m) => ({ context: m.context, material: "restricted", shape: engine(m.shape) })), 0.5);

    const assets: Record<string, string> = {};
    for (const x of [...placements.values(), ...physical]) assets[x.asset] = packageOf(this.catalog, x.asset).revision;
    const byId = <T extends { id: string }>(a: T, b: T) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0);
    return {
      name: this.name, profile: this.catalog.profile.name, origin: this.origin, extent: this.extent, contexts: this.contexts,
      placements: [...placements.values()].sort(byId), physical: physical.sort(byId), obstacles,
      materials: lowered.rects, restrictions: restricted.rects,
      loweringError: lowered.error, domains, connections: this.connections, walkers: this.walkers, routes: this.routes,
      sight: this.segments, regions: [...this.regions.values()], facts: this.facts,
      constraints: [...this.constraints, ...staleness].map((c) => ({ kind: c.kind, name: c.name, ...c.check({ placements, physical }) })),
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
