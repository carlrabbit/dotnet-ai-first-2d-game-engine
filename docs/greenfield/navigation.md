# Navigation and movement

Operative contract of `Engine.Navigation`, delivered by [M064](../milestones/MILESTONE-064-navigation-and-movement.md). The requirements it was built to are in [navigation planning](navigation-planning.md). Geography is planar X/Z in centimetres; model Y is never read as terrain height.

## Layout and commands

| Path | Content |
|---|---|
| `src/Engine.Navigation` | mesh derivation, queries, movement, the activity subactivity. References Simulation, Gameplay and NetTopologySuite |
| `src/Engine.Simulation/Terrain` | exchange version 2: navigation domains and their validation |
| `src/Engine.Viewer/NavigationDemo.cs` | the rendered journey, scenes `navigation-overhead` and `navigation-oblique` |
| `tests/Engine.Navigation.Tests` | behaviour, geometry oracle, warmed allocation |
| `tests/fixtures/terrain/navigation.json` | the version 2 form of the terrain fixture |

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Navigation.Tests -c Release
dotnet test --project tests/Engine.Navigation.Tests -c Release -- --treenode-filter "/*/*/MovementTests/*"
dotnet test --project tests/Engine.Viewer.Tests -c Release -- --treenode-filter "/*/*/Navigation*/*"
dotnet run -c Release --project src/Engine.Viewer -- capture --scene navigation-oblique --frames 22 --out ../artifacts/greenfield/m064/capture-oblique
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- navigation --out ../artifacts/greenfield/m064/characterization.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Navigation*' --job short --artifacts ../artifacts/greenfield/m064/bdn
```

`ENGINE_GPU_BACKEND` (`direct3d12` or `vulkan`) selects the backend of the rendering tests; the viewer takes `--backend`.

## Exchange version 2

[Terrain content](terrain-content.md) version 1 plus a required `navigationDomains` array; the format is defined in [navigation planning](navigation-planning.md#exchange-v2-extension-shared-with-m063). `TerrainContent.Load` accepts both. Version 1 content keeps every fact it had and supplies no domain: queries over it answer `NoDomain`. Invalid geometry (self crossing or touching rings, zero length or repeated closing edges, holes outside, touching or nested, unknown context, duplicate id) refuses the whole manifest with `terrain.invalid`. Validation is exact integer arithmetic and needs no geometry library.

## Composition

```csharp
var navigation = NavigationService.Compose(world, content, bodies, profiles, new NavigationOptions());
var movement = MovementService.Compose(navigation, coordinator, interval, policies, activityGroups);
var walkTo = group.Add(movement.ForActivity(group).Define("walk-to", pollInterval)); // before Runtime.Seal
```

- `NavigationProfile`: domain ids, circular `Radius`, obstruction role and categories, material cost factors, permitted connection ids and their cost. Profiles with equal domains, radius, role and categories share geometry.
- `navigation.Members` is the component that makes a body count: `Structural(contexts...)` obstructs, in every named context; `Actor(context)` is a mover. A body without it is ignored, whatever its Y.
- `MovementPolicy`: profile, speed in cm/s, material speed factors, `BlockedRetries`, the categories of actors it collides with.

## Geometry

Each profile derives square regions (default 32 m) lazily: the domain union around the region, minus restrictions and structural masks (exact occupied cells, baked yaw), shrunk by the clearance, clipped to the region, split at material boundaries and triangulated in region local coordinates on a 0.001 cm grid. Triangles and portals cover positive shared length only, so point contact never connects. Regions with nothing in or near them are two triangles without any polygon work. A region that cannot be verified or built is unavailable, not partial.

**Tolerances.** For a profile radius `r` the mesh keeps `(r + 1) / cos(pi/16)` from every obstruction: 1 cm covers rounding poses to whole centimetres, the factor covers offset arcs drawn as chords. A passage must therefore be wider than about `2.04 r + 2.04` cm (63.2 cm for `r` = 30) to appear in routes, although a circle of radius `r` would fit from `2r`. Poses and movement are validated exactly against the unshrunk boundaries with radius `r` (slack 1e-6 cm), and endpoints within the mesh margin are accepted.

## Queries

`navigation.Find(context, profile, start, goal, query)` answers `Success`, `NoDomain`, `InvalidStart`, `InvalidGoal`, `Unreachable` or `Unavailable`; nothing is snapped. It takes no entity. The caller owns `NavigationQuery`, which holds waypoints, connection steps, region revisions (`IsCurrent`) and all scratch; warmed queries over unchanged geometry allocate nothing.

A* runs over portal stretches of at most 8 m with material weighted costs, with a distance bound only while no connection is permitted, then the corridor is pulled straight. Routes are good, not provably shortest; in open ground the tests hold them within 10% of the straight line. There is no search budget: proving a goal unreachable explores, and derives, the whole connected part.

## Committed updates

A commit participant over the body and membership stores compares old and new structural state (entity, pose, definition, state, contexts, classification) and drops exactly the regions whose halo the old or new footprint reaches; rollback and net no change drop nothing, and actor movement never does. Consequences for authors:

- an operation that writes either store must also claim the other (`navigation.ReadAccess` or a whole store claim), otherwise it is refused with `access.undeclared` before mutating;
- queries are committed only: inside an atomic scope with staged structural changes they throw `navigation.staged`;
- immediate writes to these stores are journaled, and bulk `Update` does not take the deferred path.

Dropped regions are rebuilt by the next query that needs them. `navigation.Trim()` releases scratch and failed regions.

## Movement

One owner per actor. `Acquire` returns a `MovementReceipt`; `Direction` (normalized, zero stops), `Destination`, `Cancel`, `Release` and `Inspect` take it. A receipt replaced by its owner or outlived by its actor never names newer state. `MovementStatus` is `Idle`, `Active`, `Blocked`, `AwaitingTransition`, `Arrived`, `Unreachable`, `Cancelled`, `Failed`, `Released` or `Superseded`, with a `Terminal` flag.

The coordinator runs one batch per interval: proposals from committed state, resolved in entity index order, published atomically. Elapsed semantic time is measured since the later of the last processed step and the activity's last lifecycle change; blocked and suspended time is spent, never caught up. Speed follows materials in stretches of at most 25 cm. The sub centimetre remainder is kept (at most 0.5 cm per axis) and dropped on blocking, arrival and transition.

**Collision.** A mover is a circle of its profile's radius, by choice of this contract: it is the movement shape and may differ from the actor's physical masks. Actors without a movement record stand for the cells of their collision role map. The whole traversed polyline (corners included, not the chord) must keep clear of walls, of every other actor's committed position, and of sweeps already accepted in the batch. A refused step is refused whole: no sliding, no partial advance, no avoidance and no fairness. A mover therefore stops up to one step short of an obstacle, and followers may wait a step behind a leader. Blocked requests end after `BlockedRetries` consecutive steps. Nothing teleports an actor that a new structure closed over: it reports `InvalidStart`.

**Transitions.** Movement stops at a connection's entry in `AwaitingTransition`. The game calls `CompleteTransition` (with the elevation to present, if it changes) or `RefuseTransition` (retry or fail). Completion rechecks receipt, transition generation, running owner, entry pose and context, exit clearance and occupancy, then commits pose and context together. Direction movement ignores connections.

**Activities.** `ForActivity(group).Define` is Acquire, Go, wait until the request is terminal (polled by the waiting actor alone), require arrival (`movement.not-arrived` otherwise), Release. Movement is owned by the actor's run: ending, suspended or stale runs do not move at once. `ActivityRoot.Changed` and `ActivityGroup.RootClaim`/`TryReadRoot` were added for this; an actor's run counter refuses to wrap.

## Measurements

Windows 11, 8 logical processors, .NET 10.0.15, shared machine. Times are diagnostic.

| Workload | Construction | Retained mesh | Warm work |
|---|---|---|---|
| 29 x 21 km domain, routes of 100 m, 500 m, 2 km | 9, 28, 182 regions; 0.16, 0.56, 5.0 MB allocated | 219 regions, 162 kB | 2 km query about 3 ms, no allocation |
| 100 x 100 m, 576 one metre crates (one per 4 m), 32 m regions | 12 regions, about 0.8 s, 326 MB transient | 13,170 triangles, 27,460 portals, 2.1 MB | 136 m query about 6 ms, 24,000 expansions, no allocation |
| one crate added there | 1 region dropped and rebuilt, about 75 ms, 36 MB transient | | moving a crate drops 2 |

BenchmarkDotNet (short job, MemoryDiagnoser): a route in a crate every 8 m takes 19 us at 10 m and 1.1 ms at 120 m, without allocation.

Movement, one actor per 16 m2, 600 warmed batches, process wide:

| Movers | Intent | Per batch | Allocated in all 600 batches | Retained growth |
|---|---|---|---|---|
| 100 | direction | 0.46 ms | 0 B | 0 |
| 1000 | direction | 1.4 ms | 672 B | 0 |
| 100 | destination | 0.18 ms | 1,392 B | 0 |
| 1000 | destination | 1.6 ms | 1,680 B | 0 |

No garbage collection ran. The small process wide totals do not grow with movers; the caller thread tests measure exactly zero. BenchmarkDotNet's movement cases report 0.5 to 0.9 kB per batch; their movers are not prewarmed and keep reaching underived ground, which is the likely source.

## Limitations

- Region derivation is the expensive part: it runs on the thread of the first query that needs the region and allocates heavily where structures are dense. There is no background build or prewarm API.
- Routes and reachability are conservative by the margin above.
- No crowd avoidance, sliding, flow fields, hierarchy, persistence or streaming; regions once derived are kept until invalidated.
- Elevation is ignored: a structure obstructs its contexts at any height.
- Verified on Windows with Direct3D 12. Vulkan, Linux and NativeAOT are not verified.

## Third party

[NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) 2.6.0, BSD-3-Clause, Copyright (c) 2006-2025 NetTopologySuite Team, Diego Guidi, John Diss, Felix Obermaier, Todd Jackson, Joe Amenta. Pinned in `engine/Directory.Packages.props`, referenced only by `Engine.Navigation`. A distribution must reproduce its license; the engine is not distributed by this delivery.
