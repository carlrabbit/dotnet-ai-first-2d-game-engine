# Physical scene

Operative contract for metric physical instances in `engine/`, delivered by [M059](../milestones/MILESTONE-059-physical-scene-foundation.md). Scope and authority follow [greenfield engineering](engineering.md). State, access and atomicity are those of the [simulation core](simulation.md); this document states only what is specific to world-positioned bodies.

## Layout and commands

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Simulation/Spatial` | Pose, definitions, geometry, index, queries. No dependencies beyond .NET. |
| `src/Engine.Simulation.Producer` | Headless import of producer physical metadata and ground maps. Uses StbImageSharp; no SDL. |
| `src/Engine.Viewer/PhysicalScene.cs` | Host that reads detached bodies and submits sprites. The only place where simulation and multimedia meet. |
| `tests/Engine.Simulation.Tests/Spatial*` | Geometry oracle, state consistency, import and allocation regressions. Headless. |
| `tests/Engine.Viewer.Tests` | Native registration and yaw readback; needs a GPU. |
| `tests/fixtures/spatial`, `tests/fixtures/production/physical.ts` | Committed produced packages and their authored source. |
| `benchmarks/Engine.Simulation.Benchmarks/Spatial.cs` | BenchmarkDotNet cases and the resource characterization. |

Run from `engine/` in PowerShell 7.

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet test --project tests/Engine.Viewer.Tests/Engine.Viewer.Tests.csproj -c Release
dotnet run -c Release --project src/Engine.Viewer -- capture --scene yard-overhead --out ../artifacts/greenfield/m059/capture/overhead
dotnet run -c Release --project src/Engine.Viewer -- capture --scene yard-oblique --out ../artifacts/greenfield/m059/capture/oblique
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*SpatialBenchmarks*' --artifacts ../artifacts/greenfield/m059/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- spatial --population 10000 --population 100000 --out ../artifacts/greenfield/m059/spatial.json
tests/fixtures/production/regenerate-physical.ps1
```

`ENGINE_GPU_BACKEND=direct3d12|vulkan` selects the backend of the native tests; they write frames to `artifacts/greenfield/m059/frames/<backend>/` (ignored).

## Coordinates

- X and Z are horizontal, Y is up. Positions are `int` centimetres (`WorldPosition`).
- `Yaw` is degrees in [0, 360), positive right-handed about +Y: at 90, local +X points to world -Z. Seen from above with +X right and +Z down this is counter-clockwise, the rotation of producer orientations and of the viewer's sprite yaw. Non-finite values are rejected. There is no pitch or roll and no snapping.
- Definitions are in metres in their produced scene-origin frame.

## Authority

A world-positioned entity has one `SpatialBody`: position, yaw, `PhysicalDefinitionId` and an explicit state number. It lives in a store registered with `SimulationWorld.RegisterSpatial(name, catalog, cellSizeCentimetres = 400)`. Entities without that component have no place in the world. The index is derived from the store; it is not observed, persisted or separately writable.

A `PhysicalCatalog` holds immutable definitions shared by every body. It declares a set of game-defined **roles** (for example `solid`). A definition has named **states** (open, closed); each state has game-authored category bits, bounds, and for *every* role either a `GroundMask` with an elevation interval or `RoleGeometry.Empty`. Missing geometry is an error, never silently solid or free.

A `GroundMask` is packed bits: cell (column, row) starts at `(OffsetX + column, OffsetZ + row)` cells from the origin, columns toward +X, rows toward +Z, at most 2^24 cells. An empty map is exactly 0 x 0; a map with one zero side is refused. With its elevation interval it is a conservative prism, not evidence of 3D shape or clearance.

`PhysicalState.BakedYawDegrees` is the heading the geometry was produced at. A body's yaw applies relative to it, so a pre-rotated sample is not rotated twice.

A write whose definition, state or extent cannot be represented fails with `spatial.invalid`.

## Access and consistency

- **Writes need a claim on the whole store.** A narrower write claim on an indexed store is refused with `access.undeclared` when the write is attempted, not when the operation is declared. Spatial queries likewise need read or write access to the whole store. Keyed reads keep ordinary range semantics.
- Membership needs a structure claim; creating and destroying entities needs exclusive access, as for any component.
- Every write path maintains the index: immediate `Set` (each still its own commit), bulk `Update` (earlier writes stay committed on a later failure), `Add`, `Remove`, entity destruction, setup, atomic commit and rollback. An immediate write to an indexed store runs as a one-write atomic commit.
- Inside an atomic scope queries see the scope's creations, moves, state changes and removals. Other executions see committed bodies only.
- Index capacity for the whole commit is reserved before anything is published; applying it cannot fail. A rejected, poisoned or aborted scope leaves the index untouched.
- Observation, evidence and invariants are unchanged.

Check-and-place is atomic when both happen in one scope:

```csharp
var place = Operation.Define<SpatialBody, CommitResult>("place", AccessSet.Exclusive, (context, wanted) =>
    context.Atomic(wanted, placeBody)); // cache the delegate; a method group allocates per call

// placeBody:
context.Spatial(bodies).FindOverlaps(in wanted, solid, solid, results);
if (results.Count != 0)
{
    return Decision.Reject("occupied");
}

context.Write(bodies).Add(context.CreateEntity(), in wanted);
return Decision.Commit;
```

Whether an overlap forbids anything is the game's decision. There is no automatic support, falling or global collision policy.

## Queries

`context.Spatial(store)` returns a `SpatialReader`. Results go into a caller-owned `SpatialResults`, which is cleared, grows when needed, never truncates, holds no duplicates and has no specified order. `Examined` reports broad-phase candidates. A results object is not shared between concurrent queries.

| Query | Meaning |
|---|---|
| `Query(area, results, categories)` | Bodies whose world bounds intersect or touch a closed box. |
| `QueryRadius(center, radius, results, categories)` | Bodies whose bounds come within a horizontal distance, at any elevation. |
| `FindOverlaps(candidate, role, otherRole, results, ignore, categories)` | Narrow phase: bodies whose `otherRole` geometry shares positive volume with the candidate's `role` geometry. |
| `TryGetBounds(id, out bounds)` | Conservative world bounds of one body. |
| `IsObstructed(from, to, role, scratch, ...)`, `TryFindObstruction` | Whether a finite segment runs through role geometry; semantics in [knowledge and perception](knowledge-perception.md#segment-obstruction), which also adds sensory queries (M067). |

`AllCategories` matches every body, including one without categories.

**Contact.** Positive area of two transformed occupied cells *and* a positive overlap of the elevation intervals are required. Overlap no deeper than 1 µm is contact, not occupancy. Quarter turns are computed exactly. World bounds are rounded outward to whole centimetres and enclose the authored bounds and every map, so the broad phase omits nothing the narrow phase would find. `Query` and `QueryRadius` answer about these bounds, not occupied cells.

## Index and cost

A sparse uniform X/Z grid (4 m cells by default) over a hash table and a pooled node array. Negative coordinates use floor division. Empty cells are removed; capacities keep their largest size.

- A body whose bounds cover more than 256 cells is kept in an oversize list that every grid query examines.
- A query covering more cells than the larger of 64 and the body count walks the bodies.
- Inside an atomic scope a query additionally evaluates every body the scope has touched: O(touched bodies) per query, independent of population. This was accepted in place of an overlay index; batch placements that query after each of very many staged writes are quadratic in that number.
- The narrow phase walks the occupied cells of the smaller map and tests only the cells of the other one they can reach.
- Warmed queries, overlap checks, immediate, atomic and bulk movement allocate nothing, including admission and commit; `SpatialAllocationTests` holds this. Growth of results, journals, index capacity and pooled frames is one-time.

## Producer import

`ProducerPackage.Load(directory).State(selection)` reads a schema 3 package at the pin in `dependencies/sprite-bench.json`. The selection names the state, categories, spatial time and orientation index, baked yaw, and for each role a map name (or none, declaring it empty) with an optional elevation interval; the default interval is the sample's height bounds. A sample, single asset or composition, is one rigid definition; per-instance ownership is not inferred from composition maps.

Only `spatial.maps` is read. At the pinned revision it holds the ground maps; the producer lists sprite-lattice maps under `visual.maps`, so a package with both imports its ground maps and the sprite maps are ignored.

Schema, meters, unit orientation quaternions (squared norm within 1e-8 of 1; the producer rounds components to 1e-9), a finite declared baked yaw, `+x`/`+z` map axes, references, finite ordered bounds, offsets and dimensions, safe relative paths, 8-bit RGBA PNG headers, binary pixels and cell counts are validated; the declared baked yaw must equal the orientation's rotation. Failures are `SimulationException` with code `spatial.import`. Nothing is inferred from visual pixels and no texture is loaded. The runtime has no producer dependency.

## Rendering

`PhysicalScene` copies committed bodies in one read operation and submits them in metres relative to a caller origin. An exact overhead camera rotates the sprite by the physical yaw. Other elevations show the authored direction nearest to `camera azimuth - yaw`; the committed fixtures have eight, so the picture can differ from the physical heading by up to 22.5 degrees. Physical yaw stays free.

## Fixtures

`tests/fixtures/spatial` (about 130 KB) holds the producer's own `shell_survey` (maps only, used headlessly) and top and eight-direction packages of an asymmetric barricade and a gate, closed and open, authored in `production/physical.ts` so that each has matching visuals and ground maps, plus `barricade_mixed`, the barricade with a sprite map beside its ground map. `provenance.json` records revision, tool versions, commands and manifest hashes. `regenerate-physical.ps1` needs git, Bun and Blockbench; `-SurveyOnly` skips Blockbench and `-Checkout` clones from a local repository, which is only read. Regeneration on the recording host reproduced the 73 files then committed byte for byte; cross-host identity is not promised. `barricade_mixed` was added later by one run of the recorded command, with its provenance entry appended by hand.

## Measurements

Recorded 2026-12-26 on an Intel Core i7-8650U laptop (4 cores, 8 logical), Windows 11 build 26300, .NET 10.0.15, Release. One machine, not idle-controlled; timings are diagnostic, not budgets. The population is one body per 3 x 3 m around the origin (80% 1 m crates, 10% L shapes, 5% 3 m pillar sets, 5% doors), 4 m cells.

BenchmarkDotNet short job with `MemoryDiagnoser`, 10,000 bodies, one admitted operation per op:

| Operation | Mean | Allocated |
|---|---|---|
| 10 x 10 m area query | 1.62 us | 0 B |
| Overlap check | 0.73 us | 0 B |
| Atomic relocation | 0.66 us | 0 B |
| Immediate move | 0.75 us | 0 B |

Resource characterization:

| | 10,000 bodies | 100,000 bodies |
|---|---|---|
| One atomic bulk setup (time, allocated) | 0.13 s, 6.8 MB | 0.06 s, 58 MB |
| Retained managed memory after setup (entities, store, journal, index) | 4.2 MB | 38 MB |
| Cell memberships / occupied cells | 19,335 / 5,645 | 193,147 / 56,473 |
| Index memory reserved after setup / after movement | 1.49 / 1.95 MB | 15.2 / 19.9 MB |
| Area query candidates examined / returned (mean) | 26.3 / 14.0 | 26.9 / 14.2 |
| Overlap broad-phase candidates / hits (mean) | 5.9 / 0.05 | 6.1 / 0.05 |
| 200,000 each of overlap check, relocation and query after warmup | 0.62 s | 1.04 s |
| Allocated during them; gen0/1/2 collections | 0 B; 0 / 0 / 0 | 0 B; 0 / 0 / 0 |

Candidate counts follow local density, not population. The setup times are single samples; the smaller population ran first and includes JIT warmup.

## Limitations

Windows x64 only; Linux and NativeAOT are unqualified. No terrain geometry (resolved terrain is [content](terrain-content.md), not spatial bodies), pathfinding, movement controllers, continuous collision, physics, support propagation, parent/child transforms, picking or streaming. Declared spatial body records are [saved](persistence.md) with definition/state names translated on load; the spatial index is reconstructed, not persisted. Geometry is 2D occupancy with one elevation interval per role. The index is a single-level grid without geographic locking: any writer of a spatial store excludes its queries. The importer does not reject symbolic links inside a package directory, and validates but does not use per-instance root transforms (their quaternions are not checked for unit length).
