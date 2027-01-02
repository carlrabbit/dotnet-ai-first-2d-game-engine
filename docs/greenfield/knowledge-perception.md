# Knowledge and perception

Operative contract for game knowledge and spatial sensing in `engine/`, delivered by [M067](../milestones/MILESTONE-067-knowledge-and-perception.md). Scope and authority follow [greenfield engineering](engineering.md). State and atomicity are those of the [simulation core](simulation.md), pairs those of [relationship storage](relationships.md), bodies and geometry those of the [physical scene](spatial.md), and cadence that of [temporal execution](temporal-execution.md).

Three things are kept apart. **Perception** is what a sense reaches now: transient, detached, not state. **Knowledge** is what somebody retained: ordinary relationships, possibly out of date. **Feasibility** is neither: an operation still checks the world when it acts.

## Layout and commands

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Simulation/Spatial` | Segment obstruction, `StaticPhysicalField`, `Sense` and the sensory queries of `SpatialReader`. |
| `src/Engine.Simulation/Terrain/TerrainPhysical.cs` | Exchange v3 declarations. |
| `src/Engine.Simulation.Producer/TerrainPhysicalLoader.cs` | Headless resolution of those declarations into a static field. |
| `src/Engine.Gameplay/Perception` | `Known<TFact>`, `Knowledge`, `ObservationBuffer<T>`. |
| `src/Engine.Gameplay.Examples/PerceptionWorld.cs` | Farm-Punk settlement, survivors and a local horde. |
| `tests/fixtures/terrain/physical.json` | Hand-authored v3 manifest over produced packages. |
| `benchmarks/Engine.Simulation.Benchmarks/Perception*.cs` | Characterization and two BenchmarkDotNet cases. |

Run from `engine/` in PowerShell 7.

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet test --project tests/Engine.Gameplay.Tests/Engine.Gameplay.Tests.csproj -c Release
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- perception --out ../artifacts/greenfield/m067/perception.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*PerceptionBenchmarks*' --job short --artifacts ../artifacts/greenfield/m067/bdn
```

## Knowledge

There is no knowledge store, ontology or query language. A game registers a relationship from whoever knows to its own subject identifier, with `Known<TFact>` as value:

| Part | Meaning |
|---|---|
| `TFact` | Game-typed unmanaged facts, comparable. |
| `ObservedAt` | When the facts were captured, not when they were acquired. |
| `Precedence` | Authored rank of the source; higher wins a tie in time. |
| `Presence` | `Present`, or `Absent`: positively observed not to be there. |

**Identity.** A subject identifier is a game type wrapping the full `EntityId`, registered with `EndpointPolicy.Domain`. It survives destruction of the entity and does not collide with a later entity in the same slot. Recipients use `Live` endpoints.

**Personal and shared.** Personal knowledge has the individual as source. Shared knowledge has a collection entity, such as a settlement, as source; members reach it through a membership relationship. Nothing is copied per member, so granting or revoking membership grants or revokes access to all of it at once.

**Acquisition.** `Knowledge.Acquire` and `Knowledge.Contribute` validate the recipient: alive, and for a contribution an observer who is alive and a member now. They never read the subject, so facts captured before it was destroyed can be acquired afterwards, and nothing is learned from the world by acquiring. Outcomes are `Added`, `Revised`, `Unchanged`, `Outdated`, `RecipientGone` or `NotMember`. Facts from the future fail with `knowledge.future`, an unset presence with `knowledge.presence`. Claims: structure on the knowledge store, read on membership. Run several acquisitions in one atomic scope when they must hold together.

**Revision order** is total: later `ObservedAt`, else higher `Precedence`, else `Present` over `Absent`, else the greater fact. The outcome does not depend on arrival or worker order. `TFact.CompareTo` must return 0 only for interchangeable facts.

**Absence is not nondetection.** A subject missing from a detection list says nothing. Record `Absent` only after `CanSense` says the sense reaches the remembered place and the subject was not detected there.

## Sensing

`Sense(Name, Range, Categories, FieldOfViewDegrees, ObstructionRole, EyeHeight, TargetHeight)` is authored data. `Observer(Id, Position, Facing)`: at yaw 0 it faces world +X, at 90 world -Z.

`SpatialReader.Perceive` queries candidates through the spatial index and applies category, range, field of view and then obstruction. It fills a caller-owned `PerceptionScratch` with detections, nearest first, ties by entity index. Range is the horizontal distance between positions, not to bounds. The field of view edge and the range edge are inside. A coincident candidate is in view. Heights are added to positions for the sight line only. A scratch belongs to one evaluation at a time.

The read claim on the body store is the ordinary spatial one, inside a scope including staged changes.

## Segment obstruction

`IsObstructed` and `TryFindObstruction` answer for one role whether a finite segment runs through geometry: the occupied cells of a ground mask extruded over its elevation interval, placed by position and by yaw less baked yaw. The reported blocker is one of them, not necessarily the nearest.

- Blocked means more than the spatial tolerance (1 µm) of the segment lies deeper than that inside. Touching or running along an exterior face is clear.
- A face shared by two occupied cells of one mask is interior: nothing slips through a seam. Cells that only share a corner leave the corner open.
- A zero-length segment is never obstructed. A vertical one needs footprint interior and positive elevation overlap.
- Holes are open. A definition state selects the geometry; an empty role obstructs nothing.
- Only the explicitly named bodies are ignored, at most two. Geometry that merely contains an endpoint still blocks.
- Contributions are independent; no union is formed. Two bodies or placements that share a face leave that face clear along it. Where obstruction must be continuous, overlap them.

For bodies the query walks the index cells the segment crosses, plus oversize and staged bodies; when the segment spans more cells than the larger of 64 and the body count it scans the bodies instead. `SegmentScratch` deduplicates and counts the work. Nothing is truncated.

## Static physical content

`StaticPhysicalField` holds immutable contributions that are content, not entities: placed references to shared definitions, with one bounding box tree per role over placements whose geometry for that role is not empty. It is safe to query from any thread with per-caller scratch. `Query(area, role, results)` gives bounded candidate access to other consumers of the geometry. `SpatialReader.IsObstructed(from, to, roleName, statics, ...)` composes bodies and field; static placements cannot be ignored.

`TerrainPhysicalLoader.Load(content, requiredRoles)` resolves [exchange v3](terrain-content.md#exchange-version-3) declarations against produced packages, with the validation of the [producer import](spatial.md#producer-import), and fails with `spatial.import` or returns the whole field.

The field is in world X/Y/Z. It has no navigation context, and navigation does not consume it: what must not be walked through still needs navigation domains or restrictions.

## Evaluation and acquisition

Expensive evaluation and authoritative writing are separate operations. The evaluation runs under read claims and writes detached unmanaged facts, stamped with its instant, into a buffer; the acquisition runs after it (`after` predecessors) and commits them in one atomic scope. Evaluations with compatible claims may overlap, each with its own buffer and scratch.

`ObservationBuffer<T>` is the hand over, not state. Its lifecycle is enforced, not a convention of the body.

**One producer, one world.** `DefineProducer<TArgs>(name, access, body)` creates the only operation that can fill the buffer. A second definition fails with `perception.producer`, whatever its name; identity is the operation, never its name. The first evaluation binds the buffer to its world; evaluating or taking from another one fails with `world.mismatch`. Before that first evaluation `Take` returns no batch and binds nothing. The body receives a fill it can only `Add` to, and returns a `CommitResult`.

**Evaluation is not part of an atomic scope.** Invoking the producer inside one fails with `perception.scope` and leaves the scope uncommittable: a scope can be rolled back while its execution goes on to succeed, and what it read or staged must not be published. A scope body cannot capture the fill (a `ref struct`), so none can add from inside a scope the evaluation opens. Values a body copies out of its own rolled-back scope into its own variables are beyond the buffer's sight; evaluate from committed state.

**Publication follows success.** What the body adds becomes available only when the whole execution it ran in has ended successfully: the body returned without rejecting, nothing threw afterwards, and the operation the world dispatched did not return a rejected `CommitResult`. Otherwise it is discarded, including when the producer was composed into a parent that failed after it. Until then nobody can take it, the producing execution included, and acknowledging a fault exposes nothing. A root operation with another result type succeeds by returning.

**One user of the storage at a time.**

| State | Who may use the storage | Ends |
|---|---|---|
| Filling | The producing execution. | With that execution: published or discarded. |
| Published | Nobody; immutable. | Taken once, or replaced by an evaluation of a later instant. |
| Taken | The execution that took it. | On disposal, or with that execution however it ends. |

The core does both endings with one internal hand-off settled at the end of an execution, before its claims are released; it is not a public transaction participant. No lock or time-out is involved: every change of state is one compare-and-swap or one write by the owner.

**Acquisition.**

- `Take` returns the output once, only to the matching occurrence of the same instant (`SensoryOccurrence`: instant and, for a request, its handle). Of competing consumers exactly one gets it.
- Published output survives bounded advancement within its instant.
- Disposing the batch drops it whether the acquisition committed, was rejected or failed. An execution that does not dispose it drops it when it ends. There is no implicit retry.
- While the buffer is filling, holds output of the same instant or is taken, the producer is rejected (`perception.pending`) without running its body. Only output nobody took expires by its instant: a later evaluation never reclaims a batch whose execution still runs.
- At most once applies to each successfully published batch, not to an occurrence. Producing again at the same instant after a batch was consumed or discarded is allowed and publishes a new batch, taken under the same matching rules. Which consumer sees which batch is ordered by the authored predecessors; the coordinator does not run a producer registered as one source twice for an occurrence.

**Handles own one generation.** Every evaluation starts a new one. A batch is read by `Count`, indexer and `foreach`, which copy items out and check ownership, so no view of the reused storage is handed out. Copies of a batch are the same batch: once one is disposed, or its execution has ended, `Found` is false, `Count` is 0, the indexer fails with `perception.closed` and disposal does nothing. A fill cannot leave its evaluation body (the compiler enforces that), and is checked against its generation all the same.

A buffer is used where both halves run at one instant. A purely transient consumer, such as a zombie that only updates its own target, writes its own component and needs neither buffer nor knowledge.

## Measurements

Recorded 2026-12-27–28 on an Intel Core i7-8650U, Windows 11 build 26300, .NET 10.0.15, Release. One shared machine; times are diagnostic.

Reference composition: 500 clones reading one settlement collection fed by 8 scouts over 40 facilities, 100 survivors looking every 500 ms in 4 cohorts, 200 zombies every 200 ms in 4 staggered cohorts, 320 static placements. 40 simulated seconds after warmup:

| | Serial | Parallel |
|---|---|---|
| Sensory queries / bodies examined | 48,320 / 4,821,790 | same |
| Sight tests / detections | 598,225 / 324,090 | same |
| Index cells / static nodes visited | 1,128,810 / 8,241,700 | same |
| Unique candidates / mask tests / full scans | 4,705,075 / 595,630 / 0 | same |
| Acquisitions revised / unchanged | 104,280 / 1,040 | same |
| Allocated, process-wide; collections | 376 B; 0 | 664 B; 0 |

Allocation is process-wide and varies between processes: repeated runs gave 376 B serial in all but the first after a build (12,712 B), and 664 to 1,880 B parallel. The revision before C02 varies in the same way.

`PerceptionScenarioTests` compares knowledge and acquisition counts between serial, parallel and bounded runs.

Retention, unchanged over the run: 7 shared records (3,500 if copied per clone), 3,280 personal records in capacity 4,096, 500 memberships, 39 KB of deduplication scratch, a 31 KB static field. One 8 s walk observed: 35,840 mutation records in 8,548 commits, 24,476 of them personal knowledge.

Static content, one visual placement per square metre and one physical contribution per ten:

| | 10,000 visual | 100,000 visual |
|---|---|---|
| Physical placements | 1,000 | 10,000 |
| Field bytes accounted / heap growth | 92,792 / about 110 KB | 1.1 / 1.1 MB |
| 10,000 sight lines: nodes, candidates, mask tests | 179,602 / 52,363 / 9,402 | 261,561 / 37,421 / 10,000 |
| Candidate capacity of 10,000 area queries | 32 | 32 |
| Allocated by 20,000 warmed queries | 304 B | 304 B |

C02 BenchmarkDotNet short job (not rerun for localized C03): one 8 s walk of the composition 130 ms, 1,000 composed sight lines 0.98 ms, no allocation reported for either. The walk includes 72 evaluations handed over through buffers to 24 acquiring operations.

## Limitations

Sight is geometric only: no light, sound, partial visibility, or size of the target beyond one point. The static field is immutable; anything that opens or breaks is a body. Static content is validated only by the headless loader; rendering a v3 scene does not imply it. Declared knowledge and membership records are [saved](persistence.md); derived sensing fields and temporary buffers are rebuilt or reset. No fidelity levels or aggregate horde perception; decision policy is separate. Windows x64 only; Linux and NativeAOT are unqualified.

Inventory opportunities use actual local contents and authored observations; retained knowledge is not access or transfer authorization. See [inventory](inventory.md) for the M068 integration and competitive collection example.
