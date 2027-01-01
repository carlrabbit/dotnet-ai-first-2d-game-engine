# Milestone — Save and load

**ID:** M073
**State:** ready
**Type:** feature

Proposed as ready by the planner. It takes effect, and authorizes implementation, when Carl merges it to `main`.

## Implementation responsibility

You own the delivery of this milestone as a whole. The agreed architecture, the guarantees, the compatibility table, the acceptance criteria and the refusals described below are binding. The mechanisms are the planner's decisions and the recommended way; if the code shows a better one that keeps the guarantees, use it and explain why. Numbers marked *assumption* are starting values. Bring back only what would change a guarantee or the scope.

## Goal

A game built on `engine/` can save its simulation, load it into a new world that carries on correctly, and come back from a crash with a few seconds lost. `engine/` has no persistence today.

## Agreed with Carl on 2027-01-01

1. **Streaming.** The world streams asynchronously into the save. There are no timed snapshots. Losing a few seconds after a crash is fine.
2. **Explicit save.** It writes a checked copy, then swaps it for the old one.
3. **Size and timing.** The design does not depend on world size. Raw timings decide nothing, because the development machine is shared. Tests are required.
4. **File.** SQLite, holding blocks of state rather than game tables.
5. **Ownership.** Each subsystem declares what it saves. Saving refuses anything undeclared.
6. **Loading.** Build and validate a new world with new runtime IDs, then switch to it.
7. **Guarantee.** State is identical after loading and all running work finishes. The future need not be exactly the same.
8. **Game updates.** Added content keeps old saves loading. Anything else incompatible is rejected with a reason. There are no migrations.

Everything below is decided by the planner, not by Carl.

## How it works

```text
running world ── changed blocks, a few per host call ──> background writer ──> working file (SQLite)
      │                                                                            │
      └── at a settled instant: the blocks still changed ──> one transaction ──> new consistent point
                                                                                   │
                                        explicit save: copy, check, swap ──> save file
```

- **Block:** the saved rows of a fixed range of keys of one store. It is a calculation on the key, not a change of the store's memory. It is the unit of change tracking, streaming and storage.
- **Pass:** one round of streaming that ends in a consistent point.
- **Consistent point:** a state of the working file that belongs to one simulation instant. Only consistent points can be loaded.
- **Settled instant:** the coordinator is between host calls, has no unacknowledged fault, and nothing is due at or before its current time.

## Planner decisions

Every decision has the same parts: what the code has **today**, what **changes** in existing types and methods, what is **new**, and which **contracts** in `docs/greenfield/` are affected. Statements about today come from reading the code at `3d5dd97`. Names of new members and all code below are a sketch: nothing was built, and the implementer may choose better names. The file layout was tried with Microsoft.Data.Sqlite 10.0.16 in a small .NET 10 program on Linux, and with a script. Persistence applies to worlds with a coordinator. Numbers marked *assumption* have no measurement behind them.

**Where the work is**

| Project | Work |
|---|---|
| `Engine.Simulation` | Most of it: change flags, block copy and restore in the five store kinds and `EntityTable`; a settled-instant hook, a hold and a clock restore in `SimulationCoordinator`; nested types in `ValueSchema<T>`; the declaration types |
| `Engine.Persistence` (new) | Streaming, encoding, SQLite, explicit save, load. Only this project references SQLite. It gets `InternalsVisibleTo` from `Engine.Simulation`. |
| `Engine.Gameplay`, `Engine.Navigation`, `Engine.Planning` | One declaration method per subsystem, with its number lists and checks |
| `Engine.Gameplay.Examples` | Composing and populating become two steps |

### 1. Streaming and the consistent point

**Problem.** Streamed blocks are copied at different instants. A file made of them alone could hold an item in two places or in none.

**Today.** `SimulationCoordinator.AdvanceTo` settles one instant completely before it moves `_now`. All host calls take the `_host` lock. `SimulationWorld.Quiescent` runs a change while no operation is admitted. `TryNextDue` finds the next due work. Nothing copies a world.

**Changes.**

- `SimulationCoordinator` gets one internal method that takes `_host` and runs a body through `World.Quiescent`. It also tells the body whether the instant is settled: `Fault is null` and `TryNextDue` finds nothing due at or before `_now`.
- `SimulationWorld` gives persistence its list of stores, which is private today.
- `SimulationCoordinator` gets a **hold**. While it is held, `AdvanceTo` returns a new `AdvanceStatus.Held` without moving the clock, and host calls whose `AccessSet` can write are refused. Reads still work, so the game can keep drawing. It is needed only when the rest of a pass does not fit into memory at once.

**New**, in `Engine.Persistence`:

1. The host calls `Stream(budget)` between advances, for example once per frame. The call walks the changed flags (decision 2), copies changed blocks into pooled buffers up to the budget, clears their flags and returns. One dedicated background thread encodes and writes.
2. The working file stores these blocks as *pending*, beside the last consistent point and without touching it.
3. Blocks that change again during the pass are streamed again. The pass is ready to close when what is still changed fits into the free buffers, or when another round no longer makes it smaller.
4. The next settled instant closes the pass. The blocks that are changed at that instant are copied together with the clock and the periodic schedules. Normally that fits into the free buffers and is done within one call. If it does not, the coordinator is held at this instant, and each further `Stream` call copies as much as buffers have become free. The hold ends with the last copy, not with the last write.
5. The writer stores these blocks as pending too. Its last transaction makes all pending blocks current, deletes the versions they replace and advances the point.

**Why the point is consistent.** A block without a changed flag has not changed since it was copied, so the copy equals its content at the closing instant. Every other block is copied at that instant.

**Crash.** Load ignores pending blocks and uses the last consistent point. The loss is the lag: the time since the instant of that point. The engine reports the lag and the bytes still to stream.

**Memory and allocations**

| Topic | Rule |
|---|---|
| Buffers | A fixed number of equal `byte[]` buffers of 64 KB, allocated when persistence is attached. Example: 64 buffers are 4 MB *(assumption; the host sets the number)*. A larger block uses several buffers. |
| Limit | No call copies more than the free buffers hold, closing and explicit save included. Only a single block larger than all buffers together makes the pool grow, once, and is reported. Only long sequences can cause that. |
| Writer | One encoding buffer, which grows to the largest block because SQLite needs a block in one piece. SQLite's own page cache is native memory and gets a fixed size. |
| Managed allocation | None after warm-up, on the simulation side and on the writer thread. Garbage of the writer would cause collections that also stop the game. Exceptions: new entries in name lists, explicit saves, load, and errors. |

The buffers live as long as the session, so it does not matter whether they lie in the large object heap. Equal size matters, because any free buffer then fits.

**Slow disk or failed write.** The simulation never waits for the disk. When no buffer is free, `Stream` copies nothing and the lag grows. A buffer becomes free only when the transaction with its content has committed. After a failed write the writer therefore tries again from the same buffers, and the error is reported. Nothing has to be copied again, so a closing copy stays a copy of its instant. The blocks of the next pass are streamed only after the point has advanced. Until then the previous point stays valid.

A hold must not depend on a broken disk. A write error ends it: the pass stays open, the simulation continues, and an explicit save that was waiting is reported as failed.

**After a load.** IDs are new, so every block counts as changed and the first pass writes the whole world. Until it closes, a crash goes back to the loaded save.

| Alternative | Why not |
|---|---|
| Close as soon as every block was streamed once | The pause would grow with the length of the pass, and so with the world. |
| Copy everything that changed at one instant, again and again | This is the timed snapshot that is ruled out. All changes are copied in one pause. |
| Let the buffers grow for the closing copy | No hold, but memory and one pause would follow the amount of change, up to a second copy of the world. |
| Freeze an instant and keep old values of blocks that change before they are written | No closing copy, but every write in the engine must check whether to keep the old value. |
| Write a log of every change | Always up to date, but it needs a record for each change, a replay on load and regular compaction. |

**Evidence.** In the .NET program, killing the writing process with pending blocks in the file, and again inside the closing transaction, left the previous point loading unchanged both times. Allocations of the writer were measured, see decision 4.

**Cost.** The closing pause is a memory copy of what is changing at that moment, such as moving actors. Repeating rounds before closing keeps it to that: without them, a long first pass of a large world would leave everything that changed meanwhile to the pause. Finding changed blocks scans one byte per block. The first pass writes the whole world and does grow with it. Example with assumed numbers: 35 MB of state at 256 KB per call and 60 calls a second take 2.3 seconds.

**Limit.** "A few seconds" is a target the game reaches through its budget, not something the engine can promise for every disk and every amount of change. That is why the lag is reported.

**Contracts.** `temporal-execution.md`: the settled instant becomes a stated guarantee, the hold is described, and "not provided: persistence" goes.

### 2. Blocks and change tracking

**Today.** Stores are not divided into blocks and nothing records what changed since a save.

| Store kind | Key | Storage today |
|---|---|---|
| `ComponentStore<T>` | Entity index | `_sparse` (key to slot), dense `Values` and `_owners`; `Revisions` and `Touched` per key |
| `DenseStore<TAddress, T>` | Cell | `Values`, `Revisions` and `Touched`, sized once |
| `SequenceStore<T>` | Entity index | `_descriptors`, `_revisions` and `_touched` per key. Elements lie in `_arenas`, whose private class is called `Blocks`. Those are memory pieces of equal capacity and have nothing to do with the blocks here. |
| `RelationshipStore<TSource, TTarget, TValue>` | Pair slot | `_slots`, `Values`, `Revisions`, `Touched` |
| `RequestQueue<TArgs>` | Request slot | `Values`, `Revisions`, `Touched`, `_generations`, `_states`, `_waves`, `_sequences` |

All five derive from `Store`. `SequenceStore<T>` does not derive from `Store<T>`, so the flags must go into `Store`. `EntityTable` is not a store.

**The memory layout stays.** A block is only a range of keys: `key >> BlockShift`. Reads and the dense arrays do not change, and game code does not change.

**Changes in `Store`:**

```csharp
internal byte[]? Dirty;      // null: not tracked. One byte per block otherwise.
internal int BlockShift;     // keys per block = 1 << BlockShift

internal void MarkChanged(int key)
{
    if (Dirty is not { } dirty) return;
    ref var flag = ref dirty[key >> BlockShift];
    if (flag == 0) flag = 1;
}
```

`null` has to mean "not tracked". An empty array cannot, because a tracked store without any entry has no keys and no flags yet, and it must still get flags when it grows.

**`MarkChanged` is called here:**

| Place | Covers |
|---|---|
| `Store<T>.Write` | Immediate single writes |
| `Journal<T>.ApplyDeferred` | Observed bulk passes |
| `Publish` of `Journal<T>`, `SequenceJournal<T>`, `RelationshipJournal<…>` and `RequestJournal<TArgs>` | Atomic scopes, including adding, removing and entity destruction |
| `RequestQueue.Retire` | Requests that have run |
| `RequestQueue.Allocate` | A used handle generation, which stays used after a rollback |
| `SequenceStore.Grow` | Capacity. `Reserve` alone commits as *no change* and raises no revision. |

The first four rows are the seven lines that raise a revision today. The last two raise none and would be missed by following revisions alone. `EntityTable` gets its own flag array, set in `Create` and `Destroy`, because a rolled back creation still uses up its generation. Game code may keep that ID and store it later, and load must then recognise it as dead (decision 6).

**Growth.** `Dirty` grows together with the key arrays in `ComponentStore.Reserve` (the branch that grows `_sparse`), `SequenceStore.ReserveKey`, `RelationshipStore.ReserveSlot`, `RequestQueue.ReserveSlot` and `EntityTable.Create`. Otherwise the first write past the old size would fail in `Publish`, which must not fail. New flags start at 0, because a block without rows needs no row in the file. Dense stores never grow. `SimulationWorld.Register` gives a store that is registered later its flags at once.

**New: a copy method per store kind**, an abstract member of `Store` with five implementations. `EntityTable` gets one as well. For components:

```csharp
for (var key = first; key < end; key++)
{
    var slot = SlotOf(key);
    if (slot >= 0) rows.Add(key, _owners[slot], in Values[slot]);
}
```

| Kind | Copied per row | Rebuilt on load |
|---|---|---|
| Component | Owner, value | `_sparse`, slots, spatial index |
| Dense | Value of every cell | Nothing |
| Sequence | Owner, capacity class, elements | Arenas |
| Relationship | Slot, source, target, value | `_pairs`, both adjacency lists, `_active` |
| Request | Slot, generation, `Request<TArgs>` (due, order, correlation, arguments), insertion number | Heap. The wave is always 0, because nothing is due at a settled instant. |
| Entity table | Index, current and highest issued generation, alive | Free list |

- **Why the capacity of a sequence is saved:** an operation with only a key claim may write within the capacity and is refused beyond it (`sequence.capacity`). If a game reserved room ahead, such an operation would start to fail after a load.
- **Why by key and not by position in `Values`:** `ComponentStore.RemoveRaw` moves the last value into the freed slot. One removal would change a second block that no flag names.
- `BlockShift` is chosen per store so that a block holds about 16 KB of rows *(assumption, to be tuned)*. Sequences use 32 owners because their lengths vary.
- **Why a whole byte:** partitioned passes write different keys of one block in parallel. Setting bits in a shared byte would lose flags.
- **Why test before setting:** one cache line holds the flags of 64 blocks. Writing it on every change would make the cores of a partitioned pass take the line from each other each time. Reading a flag that is already set does not.
- Attaching persistence creates the arrays with every flag set.
- Revisions, relationship incarnations and commit numbers are evidence, not state. They are not saved and start again after a load. Nothing in `engine/src` outside `Engine.Simulation` reads them today.

**Evidence.** All assignments to stored values in `Engine.Simulation` were listed. Each one belongs to one of these places or to a rollback, which restores the old value.

| Alternative | Why not |
|---|---|
| Compare the existing revisions with those last saved | Needs no flag, but finding the changes scans every key of every store, and misses the last two rows above. |
| Use observation subscriptions | They build a record per observed field. Saving would cost evidence nobody asked for. |
| One flag per key | Copies less, but the list to walk is far longer and the file gets many tiny rows. |
| Divide the storage itself into blocks | Every read and every index would change, and the copy would still need the same flags. |

**Cost.** One null check per committed change without persistence, one byte read and at most one byte write with it, and no allocation. One changed row writes its whole block: in the measurement of decision 4, a 16 KB block adds about 17 KB to the write-ahead log and is written once more to the file later. Rows that change together share that cost, and a block that changes ten times between two rounds is written once.

**Contracts.** `simulation.md` says that nothing tracks dirtiness and that a tracker belongs to the commit boundary. It now describes the flags, including the two places that are not commits. `simulation.md` on sequence stores: reserved capacity survives a load.

### 3. Encoding

**Today.** `ValueSchema<T>.Fields` lists every leaf field of a stored type as a `FieldLayout` with name, type, offset and size. Each store builds it when it is registered. Three gaps matter:

- The endpoint types of relationships are checked against a schema, but they are not part of the store's `Fields`.
- `EntityId` and `RequestHandle` are single leaves. `DefinitionId<T>` and `TerrainContextId` are not: they appear as `….Catalog` and `….Slot`, and as `….Value` and `….Owner`.
- The schema remembers leaves only. It does not say that four bytes at an offset belong to a `DefinitionId<T>`.

**Changes.** `ValueSchema<T>` gets a second list, `Nested`: name, type and offset of every struct it walks through, including `T` itself. `Describe` already visits them, so this is one added line there. `Fields` and `IsLeaf` stay exactly as they are.

**Why `DefinitionId<T>` and `TerrainContextId` do not become leaves like `EntityId`.** That would be the smaller change, but it reaches everyone who observes. Two fields such as `Definition.Catalog` and `Definition.Slot` would become one field `Definition`. That changes `Store.Fields`, `FieldDescriptor.Ordinal`, lookups through `Store.Field(name)`, filters and the records themselves. `MutationExport` would change as well: the stock relationship of `ItemKind` has a `DefinitionId<T>` as its target, which is written as an object of its fields today and would become text. No existing test names such a field, so the tests would not have noticed.

**New**, in `Engine.Persistence`: an encoder and a decoder. `Stream` copies rows as they are in memory. The background thread then writes, for each row, its key and the `Size` bytes at `Offset` of each field, in schema order and without padding. On x64 these bytes are little-endian already; any other byte order is refused. Relationships encode source, target and value with three schemas.

- `EntityId` is written as index and generation, `RequestHandle` as slot, generation and the saved number of its queue. The world number is left out, because it only counts worlds within a process. An ID of another world cannot be translated; the writer reports it with store and field, and the pass does not close.
- Definition numbers and other positions are written as they are. The file also holds the lists that give these numbers a meaning, and load translates them (decision 6). Streaming therefore needs no lookups.

| Alternative | Why not |
|---|---|
| Source-generated serialization, the preference in the [December notes](../research/technical-architecture-discussions.md#agreed-persistence--concrete-technical-design--2026-12-25) | It works and avoids reflection. But it describes every stored type a second time, and both descriptions must agree. Generic types such as `Stack<TDefinition, TState>` get their final form only in a game, so the generator would have to run in every game project. |
| MessagePack or JSON | Repeats tags or names in every row and still needs the same translation. |
| The raw memory | No encoding step, but it stores padding and depends on the layout chosen by the runtime. |

**Cost.** Reflection runs once per stored type, as registering a store does today. NativeAOT stays out of reach, as it already is, because `ValueSchema<T>` uses `DynamicMethod`.

**Sizes.** Adding up the fields of the stored types gives about 1.7 KB per active character, 140 bytes per individual item and 46 bytes per known fact, without file overhead.

**Contracts.** None changes. `simulation.md` and `relationships.md` keep their field names and export format, and a test holds both.

### 4. File layout

**Today.** `engine/` has no file format for state and no reference to SQLite.

**Changes.** `Directory.Packages.props` gets `Microsoft.Data.Sqlite` 10.0.16, which brings `SQLitePCLRaw.core`. `Engine.slnx` gets `Engine.Persistence` and `Engine.Persistence.Tests`.

**New:**

```sql
CREATE TABLE meta    (key TEXT PRIMARY KEY, value);  -- format, current point, clock, map hash, build
CREATE TABLE store   (id INTEGER PRIMARY KEY, name TEXT UNIQUE, kind TEXT, layout TEXT);
CREATE TABLE name    (list TEXT, number INTEGER, name TEXT, PRIMARY KEY (list, number));
CREATE TABLE block   (store INTEGER, block INTEGER, point INTEGER, crc INTEGER, data BLOB,
                      PRIMARY KEY (store, block, point));
CREATE TABLE section (name TEXT, point INTEGER, crc INTEGER, data BLOB, PRIMARY KEY (name, point));
```

- `meta.point` is the last consistent point, P. Pending blocks carry P+1. Closing sets the number to P+1 in the same transaction, so there is no list of valid blocks to maintain.
- A block that has become empty is written empty while pending, and removed when the pass closes. Deleted entities therefore stay deleted.
- `store.layout` holds the block size and the field names, types and enum members with their numbers as text, so a rejected load can name the difference. The entity table is stored like a store, under a reserved name.
- `name` holds the lists behind stored numbers, for example which item is number 12 of a catalog. Lists that grow during play, such as the activity reason texts, are completed when a pass closes.
- `section` holds the few values that live outside stores.
- The working file uses a write-ahead log with `synchronous=NORMAL`. A killed process loses nothing committed. A power cut may lose the latest points but does not mix them.

**Writing without garbage.** `Microsoft.Data.Sqlite` opens and configures the file. Blocks are written through the lower layer of the same package: statements prepared once with `raw.sqlite3_prepare_v2` on `SqliteConnection.Handle`, and `raw.sqlite3_bind_blob` with a span of the encoding buffer. Measured with 2,000 warmed writes per row on Linux, process-wide:

| Way to write one block | Managed bytes per block |
|---|---|
| Prepared `SqliteCommand` with reused parameters, block of 1 KB or 16 KB | 776 |
| Prepared raw statement with a span, with or without its own transaction | 0 to 3, a few KB over the whole run |

The command has a second problem. It accepts a blob only as a `byte[]` of exactly the right length; `ArraySegment<byte>` and `Memory<byte>` are refused. Blocks differ in length, so each one would need a new array.

| Alternative | Why not |
|---|---|
| A table per store with real columns | Readable with SQL, but this is the game-table model that was ruled out, and its schema changes with every type. |
| One file per block, or one custom file | We would have to build transactions, free space handling and recovery that SQLite has. |

**Evidence.** In the script, replacing, deleting and closing behaved as described and left one row per block. SQLite's `integrity_check` rejected a file cut in half but accepted one with a changed byte inside a block. Each block therefore carries a CRC32C, from `BitOperations.Crc32C`.

**Contracts.** The new `persistence.md` describes the file. `engineering.md` names the new project and package.

### 5. Explicit save: copy and swap

**Today.** Nothing exists, and no existing type changes for this decision.

**New**, in `Engine.Persistence`: `Save(path)`, which returns at once and reports its result later.

1. At the next settled instant, close the running pass at once: copy every block that is still changed, as in decision 1. If the rest does not fit into the free buffers, the coordinator is held and the copy continues in portions while the writer empties them. The simulation continues after the last copy.
2. In the background, commit the point as usual.
3. `VACUUM INTO` writes a compact copy beside the save file, without a write-ahead log. Pending blocks must not exist at this moment, so streaming holds back until the copy is complete.
4. Flush the copy with `FileStream.Flush(flushToDisk: true)`, reopen it, run `integrity_check` and compare the CRCs and the point.
5. Rename it over the previous save with `MoveFileEx`, replacing and writing through.

"Saved" is reported after step 5. Any failure before it leaves the previous save untouched and is reported. On Windows the rename fails while another program holds the save open; it is retried for a bounded time and then reported.

| Alternative | Why not |
|---|---|
| Keep the game running and stream with a larger budget until the rest fits | No hold, but the save would show a later moment than the one the player chose; a character could have died in between. With much change it might never get there. |
| Update the save file in place | The only good copy is the file being written. |
| `File.Move` with overwrite | It replaces the file but does not ask Windows to write the rename through. |
| `ReplaceFile`, also used by `File.Replace` | One of its [documented failures](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew#return-value) leaves no file under the save's name. |

**Recovery file.** The working file is the crash recovery. Each session writes its own. After a crash the engine offers the old one with its instant; the game decides whether to use it. It is kept until then, and until the new session has its first consistent point.

**Cost.** Each explicit save writes the whole file once more and needs room for a second copy. The simulation stands still until everything not streamed yet is copied. Normally that is as short as an ordinary closing. Right after a load or the start of a game it is nearly the whole world, so the hold lasts about as long as the disk needs to write it. Memory stays within the buffers. A game can avoid this by streaming its first pass behind the loading screen, before it advances the clock.

**Contracts.** Only the new `persistence.md`.

### 6. Translating identities and numbers

**Problem.** Load creates new IDs, and many stored numbers mean something only in the process that wrote them.

**Today.**

- `EntityId` is index, generation and world. `SimulationWorld.Id` comes from a counter that starts at 1 in every process. **The world number therefore does not protect a load:** an old ID of world 1 looks valid in world 1 of the next process and can name a different entity. Every ID must be translated.
- `RequestHandle` has the same weakness, and its queue number is the order of registration.
- `RequestQueue` already separates `Allocate` (takes the slot) from `Insert` (fills it).
- `DefinitionCatalog` numbers catalogs with a process-wide counter and gives them no name. `TerrainContent` numbers itself the same way.
- Some references are plain `int` fields, such as `Mover.Policy`.

**Changes.** Restore entry points beside the gameplay ones, all internal to the engine (decision 9 uses them):

| Type | Restore entry point |
|---|---|
| `Frame` | Creates an entity and retires it again without running `BeforeEntityRemoval` hooks, for dead references |
| `RequestQueue<TArgs>` | Reserves slots first, fills them later with their saved order, and continues `_nextSequence` after the highest |
| `RelationshipStore<…>` | Adds a pair without `CheckAlive` |
| `ComponentStore<T>`, `DenseStore<…>`, `SequenceStore<T>` | None needed: adding, writing, and `Attach` with the saved capacity do it |

**New: the translation.** First create everything that can be referred to, then fill in the values.

1. Create one entity per saved live entity and reserve one request slot per saved request. Keep a map from saved to new.
2. Decode each row, then replace every reference in it. `Fields` gives the position of each `EntityId` and `RequestHandle`, `Nested` the position of every other declared type. Since all targets exist, the order does not matter.
3. A reference to something that no longer exists gets an ID that is created and retired at once. It stays dead and stays different from other dead references. This matters for `Historical` relationships, whose pairs are keyed by such IDs. The file stores the highest generation issued per slot; a reference beyond it was never valid and rejects the file.
4. Numbers with a name list go from saved number to name to the number in the new build.

| Stored value | On load |
|---|---|
| `EntityId`, `RequestHandle`, also inside claims, waits, plans, request arguments and relationship endpoints | New identity |
| `DefinitionId<T>`, including its catalog number | By catalog and definition name |
| `SpatialBody.Definition` and `State`, `ActorInteraction.PassiveRole` | By name from the physical catalog |
| `Mover.Policy`, `Mover.Locomotion`, the area in `NavDestination.Value` | By name of the policy, strategy or area |
| Group and activity numbers in `ActivityRoot`, `PendingActivation`, `PlanHeader`, `MovementOwner` | By group and activity name |
| `ActivityRoot.Reason` and `Blocker` | By text, interned again through `ActivityRuntime.Intern` |
| `TerrainContextId`, `NavigationBody.Contexts`, `Mover.Connection` | By context and connection name |
| `Mover.Route`, `Leg`, `Waypoint`, `Maneuver`, `MovementProgress.Basis` | Reset as for a new corridor, because routes are recalculated. `Maneuver` keeps `DeferredSince` and `Data`. |
| `ActivityRoot.FailedNode` | By node path, for the last run of an actor |
| `ClaimToken.Domain` | Unchanged, because it is computed from the domain's name |
| Game-defined numbers and bits, such as `Item.Categories` | Unchanged |

A translation is declared either for a type or for a field (decision 7). A type translation applies wherever the type is stored: a `NavDestination` also occurs in the states and actions a game defines. Types whose numbers only mean something in one process (`DefinitionId<T>`, `TerrainContextId`, `NavDestination`) carry a marker interface from `Engine.Simulation`. A store that contains a marked type without a translation counts as undeclared and refuses the save.

The mover row needs care. `MovementStep` restarts a maneuver only when the corridor changed **and** `Mover.Route` is not zero. Resetting the route alone would therefore carry an old local path onto a new corridor.

| Alternative | Why not |
|---|---|
| Translate while streaming and save names | A lookup for every value written instead of once per load. |
| Turn dead references into "none" | Two historical relationships could collapse into one. |
| Keep the old IDs by forcing index, generation and world | Needs no entity map, but two worlds of one process would share a world number, and the checks for foreign IDs would stop working. |

**Main risk.** A plain number that nobody declares loads without an error and points at the wrong thing. The marker covers the three known struct types, not a plain `int`. The tests therefore load into a build where every catalog and list is in a different order.

**Contracts.** `capability-composition.md` says that persistence would store names, `activity-execution.md` that nothing is persisted and that node IDs are stable for an unchanged definition only. Both now describe what a save relies on. `navigation.md`, `relationships.md` and `coordination.md` say what happens to routes, historical endpoints and claims on load.

### 7. What is saved, and how a game declares it

**Today.** Every store, including request queues, goes through `SimulationWorld.Register`, which refuses a duplicate name. The world therefore knows the full list. Nothing says whether a store matters. `PeriodicSystem` keeps `NextDue`, `LastSuccess` and `_exhausted` in ordinary fields, takes its name from its operation, and does not check it for duplicates.

**New: the declaration**, public in `Engine.Simulation` and free of SQLite:

```csharp
public sealed class SaveDeclaration
{
    public void Saved(Store store, string? saveName = null);
    public void Scratch(Store store);
    public void Names(string list, IReadOnlyList<string> names);          // position -> name
    public void Reference(Store store, string field, string list);        // Mover.Policy -> "movement.policies"
    public void Translate<T>(Func<T, LoadNames, T> translate);            // a type, wherever it is stored
    public void AfterLoad<T>(ComponentStore<T> store, Func<T, T> reset);  // Mover.Route
    public void Check(Func<SimContext, IEnumerable<string>> findings);    // claim counts match the claims
}
```

| Declaration | Meaning | Examples |
|---|---|---|
| Saved | Written and restored | Bodies, needs, items, claims, knowledge, plans, activities, movers, request queues |
| Scratch | Must be empty when a pass closes, otherwise closing is refused | The staged decision queues that carry tickets |

- A world with a store that has no declaration cannot be saved, and the error names it.
- Each engine subsystem offers one method that fills in its part: `Inventory`, `ItemKind`, `OwnerAccess`, the mass and reservoir stores, `Need`, `ClaimDomain`, `ActivityRuntime`, `PlanStore`, `CoalescedRequests`, `Movement` and `NavigationService`. They keep their stores private where they are private today. A game calls these methods for what it composes and declares its own stores the same way.
- The periodic schedules are written as a section by persistence itself. They are the only known state of the engine outside stores.
- The spatial index and the navigation structures are derived, live outside stores already and are rebuilt.
- Lists in the examples that repeat what stores hold, such as decision-makers, zombies or facilities, are rebuilt from the stores.
- Not saved: observation history, route buffers, handoff slots, statistics and search workspaces.

**Changes: composing and populating.** Creating a game becomes two steps. Compose registers stores, queues and systems and creates no entity. Populate creates the initial world and runs only for a new game. Otherwise a load would bring back initial objects that the player destroyed. Two examples must change: the `PerceptionWorld` constructor calls `Populate`, and `ComposeStaged` in `DecisionMaking.cs` creates its dispatcher entity and captures its ID while composing.

**Changes: names.** Saves refer to stores, groups, policies and periodic systems by name.

- Definition catalogs have no name today; the game gives one when it declares them.
- `SimulationCoordinator.AddPeriodic` gets a check for unique names.
- Activity stores are named after C# types: `{group}.{kind}.{type}.{index}` in `ActivityGroup.Slot` and `activity.pending.{type}` in `Activation.cs`. Renaming or moving a parameter type would make old saves incompatible. A type can therefore state a fixed save name; without one, its C# name is used.

| Alternative | Why not |
|---|---|
| Save everything unless it is excluded | A forgotten exclusion saves tickets and positions that mean nothing later. |
| Attributes on the stored types | The same type can be state in one store and scratch in another, and game types would have to know engine lists. |

**Limit.** The engine cannot see state that a game keeps in an ordinary C# field. The documentation has to say so, and the continue-after-load tests have to find such state.

**Contracts.** The "no persistence" limitations in `needs.md`, `inventory.md`, `activity-execution.md`, `relationships.md`, `navigation.md`, `decision-making.md` and `capability-composition.md` go. `temporal-execution.md`: names of periodic systems are unique.

### 8. Compatibility

**Today.** Store names are unique and every store knows its field names and types. `Node.Path` names every node of an activity. `TerrainContent.Load` parses the manifest from a stream and keeps no hash. Nothing compares two builds.

**Changes.** `TerrainContent.Load` also computes a SHA-256 of the manifest file and offers it as a property. The tile packages it names are for drawing and are not part of it.

**New.** A save depends only on what it uses, and that is checked by name when it is used.

| Change in the game | Old save |
|---|---|
| Added definition, store, system, activity or enum member | Loads. New stores start empty. A new periodic system first runs at its next regular instant after the loaded time and counts elapsed time from the one before. |
| Removed or renamed thing that the save does not use | Loads |
| Removed or renamed thing that the save uses, including the last activity an actor ran | Rejected |
| Enum member that now has a different number | Rejected |
| Changed fields of a stored type | Rejected, if the save has rows of it |
| Changed graph of an activity | Rejected, if an actor in the save is in the middle of it |
| Changed map | Rejected |
| Changed value or rule under the same name, such as an item's weight | Loads and continues under the new rule. This is not detected unless it breaks an invariant. |

- The graph of an activity is compared through its node paths, such as `lab.work/0.holding/body/2.lab.poison`, which the compiler already builds.
- Static geometry built in code, such as the walls in `PerceptionWorld`, belongs to the map and is hashed by the game.
- **Why a changed map is rejected:** saved positions are only known to be valid on the map they were made on. After a change an actor could stand inside a new wall, and nothing would notice. The price is that every map edit invalidates old saves. This follows the agreed rule for other incompatible changes and can be relaxed later without a new file format, because context and connection names are stored.
- Load collects all differences and reports them together.

| Alternative | Why not |
|---|---|
| One hash over the whole game | Every added item would reject every old save. |
| A version number raised by hand | Forgetting it once loads a wrong save. |

**Contracts.** `terrain-content.md`: the hash. The table above goes into `persistence.md`.

### 9. Load order

**Today.** `SimulationCoordinator.Setup` runs one exclusive atomic scope. `Frame.Commit` calls `Prepare` on every journal, which checks the invariants and plans the spatial index; then `Publish`, which applies it; and the navigation participants collect their changes in the same commit. `_now` and the periodic schedules can only move through `AdvanceTo`. After every execution `SimulationWorld.Return` puts the frame with its journals back into a pool, and the journals keep the size they reached.

**Changes.**

- `SimulationCoordinator` gets an internal restore of `_now`, allowed only before anything ran. `PeriodicSystem` gets one for `NextDue`, `LastSuccess` and `_exhausted`.
- `Frame` gets a mark that makes `SimulationWorld.Return` drop it instead of pooling it. Without it, the load's undo record, about one more copy of the state, would stay in memory for the whole session.
- The restore entry points of decision 6.

**New**, in `Engine.Persistence`:

1. Open the file read-only. Check format, integrity, CRCs, map and layouts.
2. Compose a new world. Refuse one that already contains entities.
3. Set the clock and the periodic schedules.
4. Create identities and write all values in **one atomic setup scope**, through the restore entry points, which game code cannot reach. These skip rules that apply only to gameplay, such as "a historical endpoint must be alive when it is added".
5. Commit. The ordinary commit checks every invariant, builds the spatial index and informs navigation. Persistence needs no second implementation of any of that.
6. Run the declared checks of each subsystem for what one store alone cannot show, for example that claim counts match the claims and that every awaited wakeup exists.
7. Hand over the new world. The old one runs or stays paused until then, as the game decides.

No command is replayed, no removal hook runs and observers see nothing. If any step fails, the new world is dropped; the old world and the files are untouched.

| Alternative | Why not |
|---|---|
| Fill the arrays directly and rebuild indexes separately | Uses less memory, but duplicates every index build and every check, and the copies can drift apart. |
| Replay game operations | Runs rules and side effects a second time. |

**Cost.** The undo record holds roughly one more copy of the restored rows while loading, and is released afterwards.

**Contracts.** `temporal-execution.md`: the clock can also be set by a load, before the world runs. `simulation.md`: loading is a third origin of state beside setup and gameplay.

## Scope

**In scope:** decisions 1 to 9 for all state that `engine/` and its examples hold today. It is one milestone, because explicit save, streaming and recovery use the same blocks; building full saves first and blocks later would rework every subsystem twice. The explicit save is built first and streaming second.

**Not in scope:** migrations, formats of the old engine, world streaming, statistical fidelity, save menus and slot management, compression, encryption, and qualification of Linux or NativeAOT.

## Acceptance

| ID | Outcome |
|---|---|
| AC-01 | Every registered store is declared. Saving a world with an undeclared store is refused and names it. Composing creates no entities. |
| AC-02 | Every kind of store, including the reserved capacity of sequences, the clock, the periodic schedules and the request queues are identical after load. References point to the new identities, dead references stay dead and distinct. |
| AC-03 | Work in progress finishes after load with nothing lost, duplicated or left reserved: needs, activities, inventory, claims, knowledge, plans and movement. |
| AC-04 | A game declares its own state the same way. The examples' state survives a load. |
| AC-05 | Changed blocks stream without waiting for the disk. A closed point equals a full copy of the same instant. |
| AC-06 | A crash at any moment loads the last consistent point and never a mixture. Lag and remaining bytes are reported. |
| AC-07 | An explicit save replaces the previous one only after the check. A failure or a kill at any step leaves the previous save loadable. |
| AC-08 | Added content keeps old saves loading. Each incompatible change in decision 8, and each damaged file, is rejected with the reason. |
| AC-09 | A failed load leaves the running world and the files untouched. |
| AC-10 | Change tracking adds no allocation to warmed writes. The field names that observers see and the format of `MutationExport` are unchanged. Warmed streaming and closing allocate no managed memory, the writer thread included. One `Stream` call copies no more than its budget, or a single block if that is larger. The closing copy follows what changes during one round, not the world. Copies never need more than the fixed buffers, also for an explicit save right after a load. A load leaves no second copy of the state in memory. Repeated passes grow neither retained memory nor the number of stored block versions. |
| DOC-01 | `docs/greenfield/persistence.md` describes the guarantees, how a game declares state, the file, the limits and the commands. Affected contracts are updated. |

No timing is an acceptance criterion. Reported are allocated bytes, retained memory, bytes copied per call and at closing, and bytes written per changed byte. Times are shown for diagnosis only.

## Tests

Integration tests on real stores and real SQLite files, with an own temporary directory for each run.

- **Identical after load:** save and load in two processes, so that both use the same world number and an ID that was not translated can look valid. Compare each store through its public reader, using the map from saved to new identities. The loading process creates its entities, catalogs and lists in a different order, so that untranslated numbers fail.
- **Continue after load:** one test per subsystem in AC-03, saved in the middle of work: a suspended activity that holds a claim, a mover part way along its route, one in the middle of a local detour and one waiting at a connection, a deferred plan start, a coalesced request. One settlement scenario saves in one process and continues in another.
- **Streaming:** change, add, remove, destroy and reserve sequence capacity between the calls of one pass, including in blocks already streamed, in stores that were empty when persistence was attached, and in stores that grow during the pass. Compare the closed point with a full copy. Show on two world sizes with the same activity that the closing copy has the same size. Block the writer and show that the simulation keeps advancing.
- **Crash:** kill the process with pending blocks written, and inside the closing transaction.
- **Write errors:** fail a write during a pass, after the closing copy and during a hold. The simulation goes on, the previous point loads, and a later retry gives a correct point.
- **Explicit save, on Windows:** fail at each step, kill the process during the copy, and hold the save open from a second handle during the swap.
- **Compatibility:** one case per row of the table in decision 8, plus a truncated file and a changed byte.
- **Allocation and memory:** the existing warmed allocation tests also pass with persistence attached. A warmed run of several passes is measured process-wide, which includes the writer. An explicit save right after a load, of a world many times larger than the buffers, keeps the number of buffers and equals the held instant; while it is held, advancing and writing are refused and reading works.

## Can it be built and verified?

| Need | Status |
|---|---|
| Windows x64 with the .NET 10 SDK, building and testing from `engine/` | *Documented* in earlier ledgers; the same machine is assumed |
| Microsoft.Data.Sqlite 10.0.16 restores, opens, writes, runs `VACUUM INTO` and swaps the copy | *Checked* on Linux x64 with SDK 10.0.116 |
| Writing blocks without managed allocation | *Measured* on Linux x64 with the raw statements of the same package |
| Its native library for Windows | *Checked* that a `win-x64` publish contains `e_sqlite3.dll` for x64. *Not checked* that it loads on Carl's machine. |
| A process can be started and killed in the middle of a write | *Checked* on Linux. On Windows *documented*: the older suites in `src/` use the same .NET calls. |
| Replacing a file by rename on Windows, also while it is held open | *Documented* by Microsoft; proved by the tests of AC-07 |

**First step of the implementation, before any engine change:** on the Windows machine, open, write, close and reopen one file with the pinned package, and kill a second process that is writing. If the library does not load, use another SQLitePCLRaw native bundle for the same package. If neither loads, stop and report, because SQLite is part of the agreement.

Power loss cannot be tested here. Flushing before the swap and keeping the previous save are the protection.

## Ledger

[`.execution/M073.md`](../../.execution/M073.md)
