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

`EntityId` is slot index, generation and world. A slot's generation only grows, including across rolled back creations, so a stale, rolled back or foreign id never names another entity. A slot that used every generation is retired. Creating and destroying entities needs exclusive access; destroying removes all components in the same commit. `IsAlive` and `EntityKeyBound` are readable by any execution.

`SimulationWorld.EntityCount` and `EntityKeyBound` can be read from any thread without admission and show the latest lifecycle commit. They never include a running scope's creations or destructions, not even when read from inside it. `SimContext.EntityKeyBound` does include the execution's own staged creations; choose partition bounds there when they must cover them.

Stale ids: `TryGet` and `Has` answer false, `Get`, `Set` and `Add` fail with `entity.stale`, `DestroyEntity` answers false.

## Values and fields

Store values are `unmanaged` structs or primitives. Every instance field, public or private, becomes a leaf `FieldDescriptor` (nested structs use dotted names, auto properties their property name), so no change can go unreported. `Fields` is a read-only view. Registration refuses pointers and `IntPtr`, explicit layouts, fixed buffers, inline arrays and leaves over 16 bytes (`schema.unsupported`). Managed references, strings included, are excluded at compile time; keep text outside the world and store ids.

Equality is bitwise per field: an identical NaN is no change, `-0.0` differs from `0.0`, padding is ignored, and a tag without fields never "changes".

## Access

An operation declares an `AccessSet` of claims: `Read` or `Write` over a store or a `KeyRange` of it, or `Structure` (add and remove members; always the whole store). Keys are entity indices for component stores and cell indices for dense stores. `AccessSet.Exclusive` covers everything and is the default when no access is given. `AccessSet.Union` composes the access of operations that call each other through `Invoke`.

The same object drives both admission and enforcement, and cannot be changed after it was built: `Claims`, like `ExecutionBatch.Nodes`, is a read-only view.

- Two sets conflict when either is exclusive, or they share a store where either claims structure, or a write range overlaps the other's read or write range.
- Every read, write, membership change and lifecycle call is checked before it touches state (`access.undeclared`, `access.structure`, `access.exclusive`).
- A claim covers what may be inspected, not what a query returns. Enumerating a writer walks its write ranges, a reader its readable ranges. Membership only changes under a structure or exclusive claim, so enumeration cannot race it; changing it during enumeration inside one execution fails with `enumeration.modified`.

`SimContext` and all views are `ref struct`s. The compiler rejects storing them, capturing them in a lambda or task, or returning them.

## Admission, batches and threads

`Execute` runs on the calling thread once the request conflicts with nothing running and nothing that asked earlier and still waits. This holds across all callers and batches, so an exclusive request is not starved.

`ExecutionBatch` is a reusable set of operations with order edges (`after:` or `Order`). Unrelated nodes overlap on the thread pool when compatible and serialize in unspecified order when not; use an edge when order matters. Cycles and foreign nodes are refused before anything runs. A failed node skips its dependents only; `Run` returns when all nodes are done. `ExecutionMode.Serial` runs the same nodes on the caller in dependency then insertion order, with the same authority and semantics. There is no global replay: independent parallel work need not match a serial trace.

Rules for bodies:

- Bodies are synchronous and run on the admitted thread. The context cannot follow work to another thread or task.
- Code the world runs cannot call `Execute`, `Setup`, `Run`, `Subscribe`, `Require`, registration or `Dispose` of a subscription (`operation.reentrant`), including from tasks it starts while running. This covers operation and setup bodies, observer callbacks (which may dispose a subscription), invariants and address layouts, also while `Require` or registration runs them. Compose with `Invoke`, or follow up afterwards.
- "Tasks it starts" means work that receives the execution context. Work started without it (`ThreadPool.UnsafeQueueUserWorkItem`, `Thread.UnsafeStart`, or while the caller suppresses context flow) is not recognised and deadlocks if the body waits for a conflicting submission.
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

`Update` visits the claimed write ranges. A body exception or invariant violation stops the pass with earlier writes committed, unless an atomic scope surrounds it.

## Observation

`Subscribe(MutationFilter, callback?)` starts exact retention at a boundary between executions; `Dispose` ends it at one, and retained records remain readable. Filters: stores, fields, subjects, key range, origin (operation name), correlation, instant interval, entity lifecycle, and `Outcomes`. Subjects and key range restrict lifecycle records too, a lifecycle record being keyed by the entity index; outcome records are selected by origin, correlation and time only. The subscription keeps its own read-only copy of the filter collections.

A `MutationRecord` is a detached value: kind, commit id, stream revision, instant, correlation, origin, store, key, subject, field, typed before and after. Records are per field. Records of one commit share its id. `StreamRevision` increases by one per committed change of a (store, key) address, counted from registration, observed or not. Lifecycle records carry the entity generation instead. Commit ids are unique and increasing, but unrelated commits have no meaningful global order.

With `Outcomes`, refused atomic scopes and immediate writes, aborted scopes and no-op scopes are retained with a reason and commit id 0.

Retention is exact and unbounded: nothing is sampled or dropped, so drain or `Clear` regularly (`Clear` reuses buffers and allocates nothing). Publishing executions append while they still hold their claims, which gives commit order per address. `Snapshot` and `Drain` copy under the same lock publishers use.

Callbacks receive retained records after the publishing execution released its claims, one batch at a time, in retention order. One publisher thread delivers for all that queued meanwhile, so `Execute` can return before its records were delivered, and a slow callback delays the delivering thread but holds no claim. Callback exceptions are counted (`CallbackFaultCount`, `CallbackFaults`) and change nothing; records stay retained.

`MutationExport.WriteJson` writes retained records on demand.

A future persistence revision tracker belongs at the commit boundary (`SimulationWorld.Deliver` and journal publication); nothing tracks dirtiness today.

## Cost model

- Unobserved: a changed write is a claim check, a bitwise comparison, the copy and a revision increment. No records, commit ids, locks or per-entity allocation.
- Observed store: writes of addresses no filter selects build nothing; unselected fields build nothing. `Update` delivers evidence in chunks of 256 entities, then applies that chunk.
- Marking an admitted execution for reentrancy is the only recurring allocation of unobserved execution; see below.
- Warmed component and dense reads and writes and subscription filter matching allocate nothing inside an execution; a test holds that.
- Pooled per-execution buffers keep their largest size, so one very large atomic scope leaves that memory held.
- Broad observation serializes partitions on the subscription and dominates tick time. Single `Set` calls on observed stores take the subscription lock per write.

### Admission allocation

Admission, pooled frames, batch scheduling, waiting for conflicting work and warmed access allocate nothing recurring. Marking the flow for reentrancy allocates, per admitted execution (operation, batch node, setup, administrative call or observer callback dispatch), on x64:

| Ambient `AsyncLocal` values of the caller | Allocated | Before the 2026-12-26 allocation correction |
|---|---|---|
| none (batch nodes on pool threads) | 96 B | 96 B |
| one | 112 B | 184 B |
| two | 128 B | 216 B |

Without ambient values that is a 24 B token, a 40 B `ExecutionContext` and a 32 B value map. It grows with executions, not with entities or atomic scopes: composing many scopes in one operation costs one marking. The sustained tick below has 7 nodes, 672 B.

Zero is not reached, and this cost has **no accepted budget yet**. `ExecutionContext` is immutable, so a marker that reaches tasks started by the body needs a new context, and it needs its own token so that a task outliving the execution is not mistaken for one of a later execution. The alternatives examined each give up a guarantee:

- A thread-local marker allocates nothing but does not reach tasks: a body waiting for a task that submits conflicting work would deadlock instead of being refused.
- A cached context entered with `ExecutionContext.Run` allocates nothing, but has to be cached per caller context, and its reused token refuses a task left over from an ended execution while a later one holds the token. It also retains caller contexts.
- A pooled token alone saves 24 of 96 B and has the same false refusal.

Compared with `d7ac8fd` by BenchmarkDotNet short job (`AdmissionBenchmarks`, `BatchAdmissionBenchmarks`, `TradeBenchmarks`, `DenseStoreBenchmarks`) and 30 s sustained runs: allocation is identical (96 B per operation, 672 B per 7-node batch run and per sustained tick, 0 B per scope inside an operation) except for an empty operation from a caller with one ambient value, 184 B before and 112 B now. Tests in `AdmissionCostTests` hold these figures.

Proposed for planner decision: either an exception of at most 96 B per admitted execution without ambient values (plus the growth above with them), or a changed contract that refuses reentrancy on the executing thread only, which removes the allocation and reintroduces that deadlock.

## Measurements

Recorded 2026-12-26 on an Intel Core i7-8650U laptop (4 cores, 8 logical), Windows 11 build 26300, .NET 10.0.15 (SDK 10.0.404), Release, workstation GC. BenchmarkDotNet 0.15.8 default job with `MemoryDiagnoser`; populations are built in global setup. These are observations of one machine, not budgets.

One op is one tick over all entities (three fields change per entity). Allocation is per op, not per entity. "Every change" retains one of the three fields for every entity and clears after each tick.

| Metabolism tick | Unobserved | One subject | Every change | Allocated |
|---|---|---|---|---|
| 1,000 entities | 22.7 us | 37.5 us | 141 us | 96 B |
| 10,000 entities | 226 us | 373 us | 1.39 ms | 96 B |
| 100,000 entities | 2.33 ms | 3.85 ms | 14.3 ms | 96 B |

That is about 23 ns per entity update unobserved (43 million per second on one thread) and 143 ns when each entity produces a retained record.

| Other workloads | 1k | 10k | 100k | Allocated per op |
|---|---|---|---|---|
| Full scan (read every entity) | 10.2 us | 141 us | 1.04 ms | 96 B |
| Sparse join (1 in 16 wounded) | 1.56 us | 13.6 us | 151 us | 96 B |

| Workload | Result | Allocated per op |
|---|---|---|
| Spawn and destroy 100 / 1,000 / 10,000 entities with two components | 26 us / 224 us / 2.24 ms | 192 B (two operations) |
| Dense grid growth, 10,000 / 100,000 cells | 170 us / 1.66 ms | 96 B |
| One cross-store trade, scope within one operation, unobserved / observed | 325 ns / 811 ns | 0 B |
| One cross-store trade, own operation, unobserved / observed | 535 ns / 982 ns | 96 B |

Partitioned tick of 100,000 entities. Effort 32 adds 32 square roots per entity.

| Partitions | Serial, effort 0 | Parallel, effort 0 | Serial, effort 32 | Parallel, effort 32 |
|---|---|---|---|---|
| 1 | 2.35 ms | 2.42 ms | 22.4 ms | 22.5 ms |
| 2 | 2.71 ms | 1.62 ms | 23.1 ms | 12.5 ms |
| 4 | 2.78 ms | 1.42 ms | 23.5 ms | 6.96 ms |
| 8 | 2.76 ms | 1.26 ms | 23.2 ms | 6.50 ms |

Cheap updates scale poorly (1.9x at 8 partitions against one), heavier ones well (3.5x on 4 physical cores). A partitioned pass walks the sparse index, about 15% slower than the whole-store walk of one partition. A batch allocates about 96 B per node.

Sustained tick: four metabolism partitions of 100,000 entities and a 10,000 cell growth pass in parallel, a sparse read after the partitions, then 200 atomic trades. 5 s warmup, 60 s measured per policy. Latency is wall time of the whole batch; GC pause is the runtime's own total (`GC.GetTotalPauseDuration`).

| Observation | Ticks (per s) | p50 / p95 / p99 / max ms | Allocated per tick | Gen0/1/2 collections | GC pause total |
|---|---|---|---|---|---|
| None | 34,366 (573) | 1.71 / 2.04 / 2.34 / 4.74 | 672 B | 5 / 0 / 0 | 1.75 ms |
| One subject | 19,520 (325) | 3.06 / 3.52 / 4.27 / 11.6 | 672 B | 3 / 0 / 0 | 0.91 ms |
| Every energy change | 4,315 (72) | 12.9 / 21.8 / 25.8 / 74.5 | 688 B | 0 / 0 / 0 | 0 ms |

The maxima are single samples on a laptop without core pinning; the 74 ms outlier had no GC pause to explain it. Watching one subject still costs a selection check on every write of the observed store.

A correction on the same day (access failure poisoning, read-only metadata, administrative reentrancy, committed entity counts, lifecycle key filtering) left allocation per op unchanged in the trade, dense growth, metabolism and lifecycle suites, compared by BenchmarkDotNet short job before and after. The tables above are the original default-job results.

## Limitations

Windows x64 and .NET 10 are the only qualified target; Linux and NativeAOT are unqualified (field offsets use `DynamicMethod`). No persistence, temporal scheduling, discrete events, spatial structures or derived views. Component iteration order is storage order and changes with removals and rollbacks. A store is at most one `int` key space; there are no multi-store query abstractions. Atomic scopes have no savepoints. Stores cannot be removed. Store types are engine code and not an extension point for games.
