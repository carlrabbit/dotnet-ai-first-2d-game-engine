# Relationship storage

Operative contract for sparse directed associations in `engine/` simulation, delivered by [M066](../milestones/MILESTONE-066-relationship-storage.md). It extends the [simulation core](simulation.md): the same admission, atomic scopes and observation apply. The store carries no gameplay meaning; [coordination claims](coordination.md) are one layer that gives it some.

Code: `engine/src/Engine.Simulation/Relationships.cs` and `RelationshipEvidence.cs`.

## Model

`RelationshipStore<TSource, TTarget, TValue>` holds at most one value per directed pair. `(a, b)`, `(b, a)` and `(a, a)` are ordinary separate pairs. There is no implicit symmetry, transitivity or traversal.

- Endpoints are `unmanaged`, implement `IEquatable<T>`, are at most 16 bytes and pass the value schema's shape rules (no pointers, explicit layouts, fixed buffers or inline arrays). Enums do not implement the interface; wrap one in a record struct.
- A pair is identified by the endpoints' own `Equals` and `GetHashCode`, which must be consistent and must not change. Record structs compare field by field, so padding never matters.
- The value follows the ordinary value rules: bitwise field equality, invariants through `Require`, tags allowed.

```csharp
var knows = world.RegisterRelationship<EntityId, EntityId, Bond>("knows", EndpointPolicy.Live, EndpointPolicy.Live);
var likes = world.RegisterRelationship<EntityId, ItemId, int>("likes", EndpointPolicy.Live, EndpointPolicy.Domain);

var befriend = Operation.Define<(EntityId A, EntityId B), int>(
    "befriend",
    AccessSet.Of(Access.Structure(knows)),
    (context, pair) =>
    {
        var writer = context.Write(knows);
        writer.Add(pair.A, pair.B, new Bond(1, 0));
        return writer.From(pair.A).Count;
    });
```

## Operations and indexing

`context.Read(store)` gives `Count`, `Contains`, `TryGet`, `Get`, `From(source)`, `To(target)`, enumeration of all pairs and `Storage`. `context.Write(store)` adds `Add` (fails `relationship.exists`), `Set` (fails `relationship.missing`) and `Remove` (`NoChange` when absent). Views are `ref struct`s and enumeration yields copies.

| Operation | Cost |
|---|---|
| Pair lookup | expected O(1), one dictionary |
| Add, remove | amortized O(1) |
| `From`, `To` | O(degree), intrusive doubly linked lists per endpoint |
| Full enumeration | O(present pairs), a dense slot list |

Enumeration order is unspecified. Values may be written during enumeration. Adding or removing any pair of the store after a list or enumerator was obtained makes its next step fail with `enumeration.modified`.

Records live in pooled slots. A removed pair and an endpoint without pairs leave no entry behind once the scope settles; reserved capacity follows the largest population, including what one scope held at once, and never shrinks. Inside a scope, `Storage.Sources` and `Targets` still count endpoints the scope emptied.

## Access and concurrency

Claims cover the whole store: a claim over a key range is refused with `access.keys`. Reading needs `Read`, `Set` needs `Write`, `Add` and `Remove` need `Structure`. Creating or destroying entities needs exclusive access, as before.

**Structural concurrency decision.** Reads of one store run in parallel with each other. Any write or structural change excludes every other use of that store. Operations on different stores overlap as usual. There is no owner partitioning: one pair is linked into two adjacency lists that belong to different owners, so ranges over either endpoint would not isolate a write. Split independent relations into separate stores when they must change concurrently.

## Identity and transactions

The logical address is the typed pair, not a slot. Each committed continuous existence has a store-local **incarnation**, never reused; its revision starts at 1 and increases with each committed change and with the removal. Rolled back and net-empty additions consume incarnations too, so numbers have gaps.

Within one atomic scope:

| Sequence | Net result |
|---|---|
| remove, add the same value | nothing |
| remove, add another value | one change, same incarnation |
| add an absent pair, remove it | nothing |

Changes outside a scope are each their own commit, through the same atomic machinery, so an invariant refusal returns `Rejected` with nothing changed. Rollback restores membership, values, both indices and revisions, and allocates nothing: a removed pair keeps its dictionary entries and slot until the scope settles, so restoring it only relinks.

## Endpoint lifecycle

An `EntityId` endpoint is `Live` or `Historical`; every other type is `Domain` (`relationship.policy` otherwise). Source and target are configured independently.

| Policy | New pair | Entity destroyed |
|---|---|---|
| `Live` | endpoint must be alive | its pairs are removed in the same commit; cost follows its degree |
| `Historical` | endpoint must be alive | pairs stay readable, writable and removable |
| `Domain` | the game owns validity | not observed, also for a wrapper around an `EntityId` |

A `default` or foreign-world entity endpoint fails every call with `relationship.endpoint`; a dead one on `Add` fails with `entity.stale`. Identity includes the generation, so a reused entity slot is a different endpoint. Removing and re-adding a historical pair in one scope continues it even when the endpoint is dead; a pair that was absent when the scope began cannot be added for a dead endpoint. A self pair with any live side is removed once.

## Evidence

Records are `MutationRecord`s with the usual commit id, instant, origin and correlation:

- kinds `RelationshipAdded`, `Changed` and `RelationshipRemoved`, one record per observed field, or one without a field for a tag;
- `IsRelationship`, `Source<T>()`, `Target<T>()` (exact registered types), `BoxedSource`, `BoxedTarget`, `Incarnation`;
- `StreamRevision` is the revision within the incarnation;
- `Key` is -1 and `Subject` is default.

The identity is one immutable object per observed incarnation, shared by its records, so retained evidence never follows a reused slot. `MutationExport` writes `source`, `target` and `incarnation`, and no `key`.

Exported endpoints follow the endpoint type's value schema and never a `ToString` of that type:

| Endpoint type | JSON |
|---|---|
| integers, `decimal`, finite `float` and `double` | number; `SimulationInstant` and `SimulationDuration` as their tick or microsecond count |
| `bool` | boolean |
| `char` | string; a surrogate code unit as its number |
| `Guid`, `Int128`, `UInt128`, `Half`, non-finite numbers | string |
| `EntityId` registered directly as the endpoint | string, as `subject` is written: `entity:3.1` |
| `EntityId` inside a composite | `{"Index":3,"Generation":1,"World":2}` |
| `RequestHandle`, direct or inside a composite | `{"Slot":0,"Generation":1,"World":2,"Queue":0}` |
| any other struct | object of its leaf fields, private ones included, named as `Fields` names them (nested ones dotted); enums inside it as their names |

So `ItemId(3)` exports as `{"Value":3}`. An identifier the game owns may hold an entity or request of any world, so those carry their world. A direct entity endpoint is always of the store's world and omits it, as `subject` does.

Export identifies endpoints within one process: world numbers are assigned per process, and records of several worlds mixed into one document are not told apart by store names or direct entity strings. Identity that an endpoint type keeps outside its declared fields' values (bytes of a `StructLayout` size that no field covers, or `NaN` payloads distinguished by a custom `Equals`) is not exported.

Filters: `Sources = EndpointSet.Of(...)`, `Targets = EndpointSet.Of(...)` and `Pairs = PairSet.Of(...)` select relationship records only and compose (all must match) with stores, fields, origin, correlation and time. A set matches endpoints of exactly its type. `Keys` and `Subjects` **never** select relationship records, so a slot number can never be mistaken for an entity. To follow all pairs of one entity, subscribe once by source and once by target. `Outcomes` records are selected as for every other store.

## Cost and limits

Warmed, unobserved lookup, adjacency, updates, balanced churn, rejected scopes and entity destruction with pairs allocate nothing, as do observed value updates of incarnations that already have evidence (`RelationshipAllocationTests`). The first record of each new observed incarnation allocates its identity object, so observed structural churn allocates. `MutationRecord` did not grow.

Measured 2026-12-27, Windows 11 build 26300, i7-8650U, .NET 10.0.15, Release, `long` endpoints and an 8 byte value; shared machine, timings diagnostic only.

| | 10k pairs | 100k pairs |
|---|---|---|
| Retained managed memory, populated (per pair) | 2.2 MB (220 B) | 18.7 MB (187 B) |
| Allocated over 20,000 mixed steps (340,000 replaced pairs) | 0 B | 0 B |
| Capacity and heap after the window | unchanged | unchanged |
| Pair lookup | 31 ns | 33 ns |
| Value update outside a scope | 242 ns | 263 ns |
| One pair replaced inside a scope | 316 ns | 439 ns |
| Traversal of a degree 100 hub | 1.8 us | 3.5 us |

From `engine/`:

```powershell
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- relationships --out ../artifacts/greenfield/m066/relationships.json
```

```powershell
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*RelationshipBenchmarks*' --job short --artifacts ../artifacts/greenfield/m066/benchmarkdotnet
```

Pairs in both directions are [saved](persistence.md), historical pairs with dead endpoints included; a load restores them without the rule that an added endpoint is alive.

Not provided: range or partition claims, ordered adjacency, graph queries, migration of existing associations. Linux and NativeAOT are unqualified.
