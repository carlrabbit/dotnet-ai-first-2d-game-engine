# Simulation core

Operative contract for `engine/` simulation, delivered by [M056](../milestones/MILESTONE-056-simulation-core-state-and-execution.md). Scope and authority follow [greenfield engineering](engineering.md). It has no dependency on multimedia, SDL or legacy projects, and multimedia does not depend on it.

## Layout and commands

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Simulation` | Library: world, stores, access, commits, observation, execution. |
| `tests/Engine.Simulation.Tests` | TUnit integration and adversarial tests through the public API. |
| `benchmarks/Engine.Simulation.Benchmarks` | BenchmarkDotNet suites and the sustained workload. |

Run from `engine/` in PowerShell 7. These need no GPU, native library or producer asset.

```powershell
dotnet build -c Release tests/Engine.Simulation.Tests
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*' --artifacts ../artifacts/greenfield/m056/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- sustained --seconds 60 --out ../artifacts/greenfield/m056/sustained.json
```

## Model

A `SimulationWorld` is one logical authority. It owns entity identities and a set of named stores:

- `ComponentStore<T>`: a sparse set holding one attribute type, keyed by entity.
- `DenseStore<TAddress, T>`: one value per address of a fixed `AddressLayout<TAddress>`, independent of entities. `GridLayout` (`CellAddress`) and `LedgerLayout` (`StockAddress`) are provided.

A component store of `SpatialBody` registered with `RegisterSpatial` also maintains a spatial index and requires whole-store claims for writes; see [physical scene](spatial.md).

Sparse directed associations between typed endpoints live in `RelationshipStore<TSource, TTarget, TValue>`; its contract, including its filters and endpoint lifecycle, is [relationship storage](relationships.md) (M066).

Scheduled requests live in a third store kind, `RequestQueue<TArgs>`. Semantic time, clock authority, periodic systems and scheduled execution are in [temporal execution](temporal-execution.md) (M058). The examples below use a standalone world, whose callers supply stamps.

Everything that reads or writes state runs as an execution admitted by the world. There are no writable references to storage: values are `unmanaged` and move by copy, and the bulk update body edits a copy.

## Authoring

```csharp
internal readonly record struct Inventory(int Apples, int Credits);
internal readonly record struct Trade(EntityId Seller, EntityId Buyer, int Apples, int Credits);

var world = new SimulationWorld();
var inventories = world.RegisterComponent<Inventory>("inventory");
inventories.Require("nothing is negative", static (in Inventory i) => i.Apples >= 0 && i.Credits >= 0);

// Setup arranges state: exclusive, atomic, observable with origin "setup".
var (seller, buyer) = world.Setup(context =>
{
    var a = context.CreateEntity();
    var b = context.CreateEntity();
    context.Write(inventories).Add(a, new Inventory(10, 0));
    context.Write(inventories).Add(b, new Inventory(0, 8));
    return (a, b);
});

AtomicBody<Trade> exchange = (context, trade) =>
{
    var state = context.Write(inventories);
    var from = state.Get(trade.Seller);
    if (from.Apples < trade.Apples)
    {
        return Decision.Reject("insufficient stock");
    }

    var to = state.Get(trade.Buyer);
    state.Set(trade.Seller, new Inventory(from.Apples - trade.Apples, from.Credits + trade.Credits));
    state.Set(trade.Buyer, new Inventory(to.Apples + trade.Apples, to.Credits - trade.Credits));
    return Decision.Commit;
};

// Declare once, execute many times.
var trading = Operation.Define<Trade, CommitResult>(
    "exchange",
    AccessSet.Of(Access.Write(inventories)),
    (context, trade) => context.Atomic(trade, exchange));

using var evidence = world.Subscribe(new MutationFilter { Fields = [inventories.Field("Apples")] });
CommitResult result = world.Execute(trading, new Trade(seller, buyer, 3, 2), ExecutionStamp.AtTick(12));
foreach (var record in evidence.Drain())
{
    Console.WriteLine(record); // Apples 10->7 and 0->3, one commit id.
}
```

A periodic system writes in bulk, without a command per entity, and partitions run in parallel:

```csharp
internal readonly record struct Metabolism(float Energy);

var metabolism = world.RegisterComponent<Metabolism>("metabolism");
using var batch = new ExecutionBatch();
foreach (var range in KeyRange.Partition(world.EntityKeyBound, 4))
{
    var drain = Operation.Define<float, int>(
        "metabolize",
        AccessSet.Of(Access.Write(metabolism, range)),
        (context, amount) => context.Write(metabolism).Update(
            amount,
            static (EntityId _, ref Metabolism m, float by) => m = m with { Energy = m.Energy - by }));
    batch.Add(drain, 0.1f);
}

world.Run(batch, ExecutionStamp.AtTick(13)).ThrowIfFailed();
```

Pass a `static` or cached delegate to `Atomic` and `Update` on hot paths; a method group or capturing lambda allocates per call.

## Identity and lifecycle

`EntityId` is slot index, generation and world. A slot's generation only grows, including across rolled back creations, so a stale, rolled back or foreign id never names another entity. A slot that used every generation is retired. Creating and destroying entities needs exclusive access; destroying removes all components in the same commit. `SimulationWorld.BeforeEntityRemoval` lets a domain drop, inside that same scope and before memberships go, what would otherwise name the entity (claim domains use it). A hook runs for every destroyed entity, must touch only what that entity owns or is named by, and cannot destroy another; one that throws poisons the scope. `IsAlive` and `EntityKeyBound` are readable by any execution.

`SimulationWorld.EntityCount` and `EntityKeyBound` can be read from any thread without admission and show the latest lifecycle commit. They never include a running scope's creations or destructions, not even when read from inside it. `SimContext.EntityKeyBound` does include the execution's own staged creations; choose partition bounds there when they must cover them.

Stale ids: `TryGet` and `Has` answer false, `Get`, `Set` and `Add` fail with `entity.stale`, `DestroyEntity` answers false.

## Values and fields

Store values are `unmanaged` structs or primitives. Every instance field, public or private, becomes a leaf `FieldDescriptor` (nested structs use dotted names, auto properties their property name), so no change can go unreported. `Fields` is a read-only view. Registration refuses pointers and `IntPtr`, explicit layouts, fixed buffers, inline arrays and leaves over 16 bytes (`schema.unsupported`). Managed references, strings included, are excluded at compile time; keep text outside the world and store ids.

Equality is bitwise per field: an identical NaN is no change, `-0.0` differs from `0.0`, padding is ignored, and a tag without fields never "changes".

## Access

An operation declares an `AccessSet` of claims: `Read` or `Write` over a store or a `KeyRange` of it, or `Structure` (add and remove members of a component store, or schedule, cancel and reschedule on a request queue; always the whole store). Keys are entity indices for component stores and cell indices for dense stores. `AccessSet.Exclusive` covers everything and is the default when no access is given. `AccessSet.Union` composes the access of operations that call each other through `Invoke`.

The same object drives both admission and enforcement, and cannot be changed after it was built: `Claims`, like `ExecutionBatch.Nodes`, is a read-only view.

- Two sets conflict when either is exclusive, or they share a store where either claims structure, or a write range overlaps the other's read or write range.
- Every read, write, membership change and lifecycle call is checked before it touches state (`access.undeclared`, `access.structure`, `access.exclusive`).
- A claim covers what may be inspected, not what a query returns. Enumerating a writer walks its write ranges, a reader its readable ranges. Membership only changes under a structure or exclusive claim, so enumeration cannot race it; changing it during enumeration inside one execution fails with `enumeration.modified`.

`SimContext` and all views are `ref struct`s. The compiler rejects storing them, capturing them in a lambda or task, or returning them.

## Admission, batches and threads

`Execute` runs on the calling thread once the request conflicts with nothing running and nothing that asked earlier and still waits. This holds across all callers and batches, so an exclusive request is not starved.

`ExecutionBatch` is a reusable set of operations with order edges (`after:` or `Order`). Unrelated nodes overlap on the thread pool when compatible and serialize in unspecified order when not; use an edge when order matters. Cycles and foreign nodes are refused before anything runs. A failed node skips its dependents only; `Run` returns when all nodes are done. `ExecutionMode.Serial` runs the same nodes on the caller in dependency then insertion order, with the same authority and semantics. There is no global replay: independent parallel work need not match a serial trace.

Rules for bodies:

- Operation and setup bodies, observer callbacks, invariants and address layouts are synchronous and run on one thread. The context cannot follow work to another thread or task.
- On that thread they cannot call `Execute`, `Setup`, `Run`, `Subscribe`, `Require`, registration or `Dispose` of a subscription of the same world (`operation.reentrant`), also not by way of another world. A callback may dispose a subscription. Compose with `Invoke`, or follow up afterwards.
- **Do not start authoritative work from inside an operation or callback.** The refusal does not follow work to another thread or task. Such work is admitted like any independent caller: it waits for conflicting claims, so a body that waits for it deadlocks, and nothing detects that. For background computation, read detached values in one operation, compute outside, and submit the result in another.
- No external I/O or waiting on other executions inside a body; waiting for a conflicting execution deadlocks.
- Callers that block in `Execute` or `Run` should not be thread pool threads in large numbers, because batches need the pool.

## Mutation and atomicity

Outside an atomic scope each changed write is its own commit and stays factual even if the operation later fails. `Set` returns `Committed`, `NoChange` or `Rejected` (store invariant).

`context.Atomic(args, body)` publishes all changes of the body together or none:

- Reads inside see the scope's writes (`Set` returns `Staged`). Writes go straight to storage with an undo journal; the claims held until commit or rollback keep everyone else out.
- Invariants are checked on net values at commit, so intermediate values may break them. All validation, evidence building and capacity reservation precede publication. Publication only increments revisions, and rollback only assigns into existing storage, so neither can fail for supported failures. Process termination is not covered.
- The body rejects with `Decision.Reject`, an invariant rejects with `"store: reason"`, and an exception aborts and propagates. A failed access poisons the scope even if the body catches it: an undeclared or foreign or missing store, a stale or absent entity, a refused membership or lifecycle call, an address the layout rejects, throws on or resolves outside its cells, and membership changed during enumeration. A nested `Atomic` joins its parent (`Staged`); its rejection or exception rejects the whole scope. There are no savepoints.
- Exceptions of game code caught by the body, from a plain `Invoke`, a helper or an `Update` body, are ordinary C#: what was written before stays staged.
- A net effect of nothing is `NoChange` with commit id 0. A→B→A inside a scope reports nothing; across commits it reports two transitions.

`Add`, `Remove`, `CreateEntity` and `DestroyEntity` outside a scope each form an atomic commit of their own. `Setup` is one atomic scope and throws `setup.rejected` if an invariant refuses it. `Require` adds an invariant between executions and refuses one that existing values already violate.

A store that feeds a derived structure with cross store invalidation (today [navigation](navigation.md#committed-updates)) is journaled on every write, takes no deferred bulk path, and admits a writer only with whole store claims on the other inputs.

`Update` visits the claimed write ranges. A body exception or invariant violation stops the pass with earlier writes committed, unless an atomic scope surrounds it.

## Observation

`Subscribe(MutationFilter, callback?)` starts exact retention at a boundary between executions; `Dispose` ends it at one, and retained records remain readable. Filters: stores, fields, subjects, key range, origin (operation name), correlation, instant interval, entity lifecycle, and `Outcomes`. Subjects and key range restrict lifecycle records too, a lifecycle record being keyed by the entity index; outcome records are selected by origin, correlation and time only. The subscription keeps its own read-only copy of the filter collections.

A `MutationRecord` is a detached value: kind, commit id, stream revision, instant, correlation, origin, store, key, subject, field, typed before and after. Records are per field. Records of one commit share its id. `StreamRevision` increases by one per committed change of a (store, key) address, counted from registration, observed or not. Lifecycle records carry the entity generation instead. Commit ids are unique and increasing, but unrelated commits have no meaningful global order.

With `Outcomes`, refused atomic scopes and immediate writes, aborted scopes and no-op scopes are retained with a reason and commit id 0.

Retention is exact and unbounded: nothing is sampled or dropped, so drain or `Clear` regularly (`Clear` reuses buffers and allocates nothing). Publishing executions append while they still hold their claims, which gives commit order per address. `Snapshot` and `Drain` copy under the same lock publishers use.

Callbacks receive retained records after the publishing execution released its claims, one batch at a time, in retention order. One publisher thread delivers for all that queued meanwhile, so `Execute` can return before its records were delivered, and a slow callback delays the delivering thread but holds no claim. Callback exceptions are counted (`CallbackFaultCount`, `CallbackFaults`) and change nothing; records stay retained.

`MutationExport.WriteJson` writes retained records on demand.

While a [persistence](persistence.md) session is attached every saved store and the entity table keep one byte flag for each logical key. A flag is set at publication; a rollback never clears one and sets it for a sequence it restores, and two changes are flagged although they are not commits that raise a revision: a sequence's `Reserve`, and an entity creation that is rolled back, which still uses up its generation. Without a session the cost is one null check for each committed change. A store cannot be registered while a session is attached (`store.attached`). State has a third origin beside setup and gameplay: a load, which restores identities and rows in one atomic scope and skips rules that apply only to gameplay.

## Cost model

- Unobserved: a changed write is a claim check, a bitwise comparison, the copy and a revision increment. No records, commit ids, locks or per-entity allocation.
- Observed store: writes of addresses no filter selects build nothing; unselected fields build nothing. `Update` delivers evidence in chunks of 256 entities, then applies that chunk.
- Warmed, unobserved admission, batch scheduling and waiting for conflicting work allocate nothing; see below.
- Warmed component and dense reads and writes and subscription filter matching allocate nothing inside an execution; a test holds that.
- Pooled per-execution buffers keep their largest size, so one very large atomic scope leaves that memory held.
- Broad observation serializes partitions on the subscription and dominates tick time. Single `Set` calls on observed stores take the subscription lock per write.

### Allocation

After warmup and capacity establishment, independently admitted operations, reusable serial and parallel batches and the sustained unobserved workload allocate nothing; `AllocationTests` holds this, counting worker threads for the parallel batch. One-time allocations remain: pooled frames and buffers grow to their high-water size, and each thread allocates its boundary stack the first time it enters a world, so a thread pool that replaces threads pays that again.

The reentrancy refusal is a thread-local stack of the worlds the thread is inside. Until the 2026-12-26 amendment it also followed tasks started by the body through an `AsyncLocal` marker, which cost 96 B per admitted execution (112 or 128 B for a caller with one or two ambient values, 184 or 216 B before the intermediate correction in `8b3c108`). `ExecutionContext` is immutable, so no examined allocation-free design kept that detection, and the milestone amendment removed the requirement.

## Sequences, coalesced requests and handoff

**Sequence store.** `world.RegisterSequence<T>(name)` holds one variable-length unmanaged sequence per entity. An unattached owner differs from an attached empty one. `Attach`, `Reserve`, `Remove` and growth need a structural claim; `Replace`, `Append`, `Truncate` and `Clear` within capacity can use a key claim and are never widened. Writes beyond capacity are refused before anything changes. Reads copy out. Bulk changes need an atomic scope; rollback restores content, capacity, membership and revision. Each net committed change raises the owner's revision by one; a net no-op does not. Observation selects sequence creation, removal, element and length changes by owner and position. Entity destruction removes the sequence. Reserved capacity survives a [load](persistence.md). Storage is reused capacity-class blocks, never compacted; `Measure()` reports owners, elements, blocks in use, retained, high water and bytes. Block addresses are not identity.

**Coalesced requests.** `CoalescedRequests(clock, name, minimumDelay)` keeps at most one outstanding request per entity. `Request` merges reason bits and keeps the earliest due time, never postponing; `Cancel` withdraws. A handler calls `TryTake`, which returns the merged reasons only for the current generation, so a superseded delivery takes nothing. `minimumDelay` applies after a consumption. A delivery whose execution rolls back keeps its reasons for the next ask. After a fault consumed a request, acknowledge the fault, then call `Recover` with the failed handle; retry policy is the game's.

**Handoff pipeline.** `HandoffPipeline<TProposal, TAction>(world, slots, actionsPerSlot)` carries detached results from producers to consumers. `TryBegin` opens one batch and `TryAssign` hands out slots. A published slot becomes readable only when the whole producer execution succeeds, and `TryTake` hands it out once, reporting taken, stale, missing, failed or duplicate. A new batch is refused while work of the current instant is unsettled or leased; advancing time retires what was not taken. Nothing here is authoritative: a game recovers by gathering again. Register consumers `after` producers.

## Measurements

Recorded 2026-12-26 on an Intel Core i7-8650U laptop (4 cores, 8 logical), Windows 11 build 26300, .NET 10.0.15 (SDK 10.0.404), Release, workstation GC. BenchmarkDotNet 0.15.8 default job with `MemoryDiagnoser`; populations are built in global setup. These are observations of one machine; timings are diagnostic, not budgets. Timings in the micro-benchmark tables are from that default job, taken before the synchronous boundary amendment. Allocation figures are from a later short job of the whole matrix on the amended code, where every case reports no allocation.

One op is one tick over all entities (three fields change per entity). Allocation is per op, not per entity. "Every change" retains one of the three fields for every entity and clears after each tick.

| Metabolism tick | Unobserved | One subject | Every change | Allocated |
|---|---|---|---|---|
| 1,000 entities | 22.7 us | 37.5 us | 141 us | 0 B |
| 10,000 entities | 226 us | 373 us | 1.39 ms | 0 B |
| 100,000 entities | 2.33 ms | 3.85 ms | 14.3 ms | 0 B |

That is about 23 ns per entity update unobserved (43 million per second on one thread) and 143 ns when each entity produces a retained record.

| Other workloads | 1k | 10k | 100k | Allocated per op |
|---|---|---|---|---|
| Full scan (read every entity) | 10.2 us | 141 us | 1.04 ms | 0 B |
| Sparse join (1 in 16 wounded) | 1.56 us | 13.6 us | 151 us | 0 B |

| Workload | Result | Allocated per op |
|---|---|---|
| Spawn and destroy 100 / 1,000 / 10,000 entities with two components | 26 us / 224 us / 2.24 ms | 0 B |
| Dense grid growth, 10,000 / 100,000 cells | 170 us / 1.66 ms | 0 B |
| One cross-store trade, scope within one operation, unobserved / observed | 325 ns / 811 ns | 0 B |
| One cross-store trade, own operation, unobserved / observed | 535 ns / 982 ns | 0 B |

Partitioned tick of 100,000 entities. Effort 32 adds 32 square roots per entity.

| Partitions | Serial, effort 0 | Parallel, effort 0 | Serial, effort 32 | Parallel, effort 32 |
|---|---|---|---|---|
| 1 | 2.35 ms | 2.42 ms | 22.4 ms | 22.5 ms |
| 2 | 2.71 ms | 1.62 ms | 23.1 ms | 12.5 ms |
| 4 | 2.78 ms | 1.42 ms | 23.5 ms | 6.96 ms |
| 8 | 2.76 ms | 1.26 ms | 23.2 ms | 6.50 ms |

Cheap updates scale poorly (1.9x at 8 partitions against one), heavier ones well (3.5x on 4 physical cores). A partitioned pass walks the sparse index, about 15% slower than the whole-store walk of one partition.

Sustained tick: four metabolism partitions of 100,000 entities and a 10,000 cell growth pass in parallel, a sparse read after the partitions, then 200 atomic trades. 5 s warmup, 60 s measured per policy. Latency is wall time of the whole batch; GC pause is the runtime's own total (`GC.GetTotalPauseDuration`).

| Observation | Ticks (per s) | p50 / p95 / p99 / max ms | Allocated per tick | Gen0/1/2 collections | GC pause total |
|---|---|---|---|---|---|
| None | 40,780 (680) | 1.52 / 1.98 / 2.32 / 11.6 | 0 B | 0 / 0 / 0 | 0 ms |
| One subject | 24,908 (415) | 2.42 / 3.04 / 4.10 / 31.4 | 0 B | 0 / 0 / 0 | 0 ms |
| Every energy change | 3,912 (65) | 15.3 / 19.4 / 21.1 / 24.7 | 0 B | 0 / 0 / 0 | 0 ms |

"0 B" is the integer per-tick figure: the whole process allocated 2,792 / 1,552 / 328 bytes over the three 60 s measurement windows. The maxima are single samples on a shared laptop without core pinning. Watching one subject still costs a selection check on every write of the observed store.

## Limitations

Windows x64 and .NET 10 are the only qualified target; Linux and NativeAOT are unqualified (field offsets use `DynamicMethod`). No general derived views; the one spatial index is described in [physical scene](spatial.md). Component iteration order is storage order and changes with removals and rollbacks. A store is at most one `int` key space; there are no multi-store query abstractions. Atomic scopes have no savepoints. Stores cannot be removed. Store types are engine code and not an extension point for games.
