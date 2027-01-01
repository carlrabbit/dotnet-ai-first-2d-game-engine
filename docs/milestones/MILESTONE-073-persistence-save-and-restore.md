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
- `SimulationCoordinator` gets a **hold**. While it is held, `AdvanceTo` returns a new `AdvanceStatus.Held` without moving the clock, and host calls whose `AccessSet` can write throw `time.held`. Reads still work, so the game can keep drawing. It is needed only when the rest of a pass does not fit into memory at once.

**New**, in `Engine.Persistence`:

1. The host calls `Stream(budget)` between advances, for example once per frame. The call walks the changed flags (decision 2), copies changed blocks into pooled buffers up to the budget, clears their flags and returns. One dedicated background thread encodes and writes.
2. The working file stores these blocks as *pending*, beside the last consistent point and without touching it.
3. Blocks that change again during the pass are streamed again. The pass is ready to close when what is still changed fits into the free buffers, or when another round no longer makes it smaller.
4. The next settled instant closes the pass. The blocks that are changed at that instant are copied together with the clock and the periodic schedules. Normally that fits into the free buffers and is done within one call. If it does not, the coordinator is held at this instant, and each further `Stream` call copies as much as buffers have become free. The hold ends with the last copy, not with the last write.
5. The writer stores these blocks as pending too. Its last transaction makes all pending blocks current, deletes the versions they replace and advances the point.

Three rules complete this:

- **A round** copies every block that was flagged when the round began. Another round "no longer makes it smaller" when it ends with at least as many flagged blocks as the round before.
- **Budget.** It limits streaming. The closing copy is limited by the free buffers instead, because a budget there would only cause holds. A call with a positive budget copies at least one block. A call with budget 0 copies nothing for streaming and only reports.
- **Pause between passes.** A new pass starts only when something has changed and `PassPause` has gone by since the last point was written, 1 second of host time by default *(assumption)*. This is not a timer for snapshots: nothing is copied at the end of the pause, a pass merely may begin. Without it, a small active world would close a pass in every frame and write the same moving actors 60 times a second. Example with the sizes of decision 3: 200 moving characters are about 340 KB per pass, so about 20 MB per second instead of 0.3.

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

After a failed write the writer waits 1 second before the next attempt and doubles the wait up to 30 seconds *(assumption)*.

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

**Growth.** `Dirty` grows together with the key arrays in `ComponentStore.Reserve` (the branch that grows `_sparse`), `SequenceStore.ReserveKey`, `RelationshipStore.ReserveSlot`, `RequestQueue.ReserveSlot` and `EntityTable.Create`. Otherwise the first write past the old size would fail in `Publish`, which must not fail. New flags start at 0, because a block without rows needs no row in the file. Dense stores never grow. While persistence is attached, `SimulationWorld.Register` refuses a new store (`store.attached`), because it would have neither a declaration nor flags. No example registers a store after composing.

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
- `BlockShift` is the largest shift, up to 12, at which a block full of rows is at most 16 KB *(assumption, to be tuned)*. Sequences use 5, which is 32 owners, because their lengths vary. Load uses the shift stored in the file, so it can be tuned later without breaking saves.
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

A block is the number of its rows as `int`, then the rows. Before the fields each row has a header:

| Kind | Row header |
|---|---|
| Component | Entity index `int` |
| Dense | None. Every cell of the range is written in order. |
| Sequence | Entity index `int`, capacity class `byte`, count `int`; then the elements |
| Relationship | Slot `int` |
| Request | Slot `int`, generation, insertion number `long` |
| Entity table | Index `int`, current generation, highest issued generation, alive `byte` |

Generations keep the integer type they have in memory.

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
CREATE TABLE name    (list TEXT, number INTEGER, name TEXT, fact TEXT, PRIMARY KEY (list, number));
CREATE TABLE block   (store INTEGER, block INTEGER, point INTEGER, crc INTEGER, data BLOB,
                      PRIMARY KEY (store, block, point));
CREATE TABLE section (name TEXT, point INTEGER, crc INTEGER, data BLOB, PRIMARY KEY (name, point));
```

- `meta` has the keys `format` (1), `point`, `now` (ticks of the instant), `written` (UTC), `build`, `settings`, and `map:{name}` for each map hash. A file without `format`, or with another number, is rejected.
- `meta.point` is the last consistent point, P. Pending blocks carry P+1. Closing sets the number to P+1 in the same transaction, so there is no list of valid blocks to maintain.
- A block that has become empty is written empty while pending, and removed when the pass closes. Deleted entities therefore stay deleted.
- `store.layout` holds the block size and the field names, types and enum members with their numbers as text, one line per field, so a rejected load can name the difference. The entity table is stored like a store, under a reserved name.
- `name` holds the lists behind stored numbers, for example which item is number 12 of a catalog. Lists that grow during play, such as the activity reason texts, are completed when a pass closes.
- `fact` is a value that other saved state was calculated from, today only the unit mass of an item or resource (decision 8).
- `section` holds the few values that live outside stores. Today that is one section, `periodic`: name, next due, last success and exhausted for each periodic system.
- The working file is opened with `locking_mode=EXCLUSIVE` and uses a write-ahead log with `synchronous=NORMAL`. A killed process loses nothing committed. A power cut may lose the latest points but does not mix them.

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

**New**, in `Engine.Persistence`: `Save(path)`, which returns a ticket at once. The ticket reports the result later (decision 10).

1. At the next settled instant, close the running pass at once: copy every block that is still changed, as in decision 1. If the rest does not fit into the free buffers, the coordinator is held and the copy continues in portions while the writer empties them. The simulation continues after the last copy. If the previous pass is still being committed, the coordinator is held until that is done. Otherwise the save would show a later moment than the player chose.
2. In the background, commit the point as usual.
3. `VACUUM INTO` writes a compact copy named `{path}.new` beside the save file, after deleting a leftover of that name, without a write-ahead log. Pending blocks must not exist at this moment, so streaming holds back until the copy is complete.
4. Flush the copy with `FileStream.Flush(flushToDisk: true)`, reopen it, run `integrity_check` and compare the CRCs and the point.
5. Rename it over the previous save with `MoveFileEx`, replacing and writing through.

"Saved" is reported after step 5. Any failure before it leaves the previous save untouched and is reported. On Windows the rename fails while another program holds the save open; it is retried for 5 seconds *(assumption)* and then reported. The copy is deleted after a failure.

| Alternative | Why not |
|---|---|
| Keep the game running and stream with a larger budget until the rest fits | No hold, but the save would show a later moment than the one the player chose; a character could have died in between. With much change it might never get there. |
| Update the save file in place | The only good copy is the file being written. |
| `File.Move` with overwrite | It replaces the file but does not ask Windows to write the rename through. |
| `ReplaceFile`, also used by `File.Replace` | One of its [documented failures](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew#return-value) leaves no file under the save's name. |

**Recovery file.** The working file is the crash recovery. Each session writes its own. Decision 10 says how a game finds, accepts and declines one.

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
| Group and activity numbers in `ActivityRoot`, `ActivityNotice`, `PendingActivation`, `PlanHeader`, `MovementOwner` | By group and activity name. `PendingActivation.Activity` counts deferrable activities across all groups, not the activities of one group. |
| `ActivityRoot.Reason` and `Blocker` | By text, interned again through `ActivityRuntime.Intern` |
| `TerrainContextId`, `NavigationBody.Contexts`, `Mover.Connection` | By context and connection name |
| `Mover.Route`, `Leg`, `Waypoint`, `Maneuver`, `MovementProgress.Basis` | Reset as for a new corridor, because routes are recalculated. `Maneuver` keeps `DeferredSince` and `Data`. |
| `ActivityRoot.FailedNode`, `ActivityBranch.Node`, `Obligation.Node` | Unchanged, because the graph must be equal (decision 8). For an ended run of a changed graph, see there. |
| `ClaimToken.Domain` | Unchanged, because it is computed from the domain's name |
| Game-defined numbers and bits, such as `Item.Categories` | Unchanged |

Within one row the order is fixed: first identities, then declared fields, then types from the innermost to the outermost. A number that is neither in its list nor the declared "none" rejects the file.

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
public interface IPersistentGame
{
    SimulationCoordinator Clock { get; }
    void Declare(SaveDeclaration save);      // once for each attach and each load
    void AfterLoad(SimContext context);      // refill plain C# lists; the context can only read
}

public sealed class SaveDeclaration
{
    public void Saved(Store store, string? saveName = null);
    public void Scratch(Store store);
    public void Names(string list, IReadOnlyList<string> names, int first = 0, int? none = null);
    public void Facts(string list, Func<int, string> fact);                 // unit mass, by number
    public void Reference<T>(string field, string list);                    // a field of T, wherever T is stored
    public void Reference(Store store, string field, string list);          // only in this store; wins over the above
    public void Translate<T>(Func<T, LoadNames, T> translate);              // when a list is not enough
    public void AfterLoad<T>(ComponentStore<T> store, Func<T, T> reset);    // Mover.Route
    public void Map(string name, string sha256);
    public void Check(Func<SimContext, IEnumerable<string>> findings);      // claim counts match the claims
}
```

- `Names` gives position `i` of the list the number `first + i`. `none` is the number that means "nothing", such as 0 for a definition or -1 for a connection, and stays as it is. The list is read again when a pass closes, so it may grow.
- `LoadNames.Map(list, number)` gives the new number. If the name is missing, it records the rejection.
- `Facts` belongs to a list and is compared for every number the save uses.
- The list names of the engine are `definitions.{catalog}`, `physical.definitions`, `physical.states.{definition}`, `physical.roles`, `terrain.contexts`, `terrain.connections`, `navigation.areas`, `movement.policies`, `movement.locomotions`, `activity.groups`, `activity.{group}`, `activity.graph.{group}.{activity}` with one entry per node, `activity.deferrable` and `activity.texts`. Names of a game must not start with these first words.
- Declaring a store or a list twice, a field that does not exist, or a reference to an undeclared list is an error when persistence is attached.

| Declaration | Meaning | Examples |
|---|---|---|
| Saved | Written and restored | Bodies, needs, items, claims, knowledge, plans, activities, movers, request queues |
| Scratch | Must be empty when a pass closes, otherwise closing is refused | The staged decision queues that carry tickets |

- A world with a store that has no declaration cannot be saved, and the error names it.
- Each engine subsystem offers one public method `Declare(SaveDeclaration save)` that fills in its part: `Inventory`, `ItemKind`, `OwnerAccess`, the mass and reservoir stores, `Need`, `ClaimDomain`, `ActivityRuntime`, `PlanStore`, `CoalescedRequests`, `MovementService` and `NavigationService`. `PlanStore.Declare` also takes the activity runtime, or null. They keep their stores private where they are private today. A game calls these methods for what it composes and declares its own stores the same way.
- The periodic schedules are written as a section by persistence itself. They are the only known state of the engine outside stores.
- The spatial index and the navigation structures are derived, live outside stores already and are rebuilt.
- Lists in the examples that repeat what stores hold, such as decision-makers, zombies or facilities, are rebuilt from the stores.
- Not saved: observation history, route buffers, handoff slots, statistics and search workspaces.

**Changes: composing and populating.** Creating a game becomes two steps. Compose registers stores, queues and systems and creates no entity. Populate creates the initial world and runs only for a new game. Otherwise a load would bring back initial objects that the player destroyed. Two examples must change: the `PerceptionWorld` constructor calls `Populate`, and `ComposeStaged` in `DecisionMaking.cs` creates its dispatcher entity and captures its ID while composing.

**Changes: names.** Saves refer to stores, groups, policies and periodic systems by name.

- Definition catalogs have no name today; the game gives one when it declares them, through an extension `save.Definitions(name, catalog)` in `Engine.Gameplay`. It fills in the list and the translation of `DefinitionId<T>`. Two catalogs of the same definition type in one game are refused; no example has that.
- `SimulationCoordinator.AddPeriodic`, which both public ways of adding one use, gets a check for unique names (`time.duplicate`).
- Activity stores are named after C# types: `{group}.{kind}.{type}.{index}` in `ActivityGroup.Slot` and `activity.pending.{type}` in `Activation.cs`. Renaming or moving a parameter type would make old saves incompatible. A type can therefore state a fixed save name with an attribute `[SaveName("…")]` in `Engine.Simulation`; without one, its C# name is used. The name is `Type.ToString()` with each type that has an attribute replaced, also inside generic arguments. `activity.pending.{type}` uses `Type.FullName` today. For a generic type that contains the assembly version, so raising a version would reject old saves. It changes to the same rule.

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
| Added definition, store, system, activity or enum member | Loads. New stores start empty, also for entities that already exist; a game whose new rule needs a value there must treat a missing one as its default. A new periodic system first runs at its next regular instant after the loaded time and counts elapsed time from the one before. |
| Removed or renamed thing that the save does not use | Loads |
| Removed or renamed thing that the save uses, including the last activity an actor ran | Rejected |
| Enum member that was removed or now has a different number, in the type of a stored field | Rejected, if the save has rows of that type |
| Changed fields of a stored type | Rejected, if the save has rows of it |
| Changed graph of an activity | Rejected, if an actor in the save is in the middle of it, which includes an ending run that still holds something. An ended run loads, see below. |
| Changed unit mass of an item or resource | Rejected, if the save uses it and the game has a mass policy |
| Changed interval of a periodic system | Loads. The saved next instant stays, the new interval applies from there. |
| Changed map | Rejected |
| Any other changed value or rule under the same name, such as walking speed or the nutrition of a meal | Loads and continues under the new rule. This is not detected unless it breaks an invariant. |

- The graph of an activity is compared through its node paths, such as `lab.work/0.holding/body/2.lab.poison`, which the compiler already builds, together with the kind of each node, the number of branches and the names of the slot stores.
- **An ended run of a changed graph:** the root keeps activity, status, outcome, reason and run number, because plans and movers refer to the run. Its branch and slot records are not loaded. The records the new graph attaches are added with default values, and a failed node that no longer exists is shown as the first node. Without this rule almost every change of an activity would reject almost every save, because each actor keeps the record of its last run.
- **Why a changed unit mass is rejected:** `Weight.Own` and `Weight.Carried` are running totals. They were added up with the old mass. Taking an item out would subtract the new one, and `Weight.CanCarry` then refuses with `mass.inconsistent`, or the total stays wrong for ever. The subsystem that knows the mass, `ItemKind` or `MassReservoirs`, declares it as a fact of the definition. Adding or removing the mass policy itself counts as a changed mass, because the existing items have no weights or stale ones.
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

1. Open the file read-only. SQLite refuses it while a running session holds it (`file.locked`). Check format, integrity, CRCs, map and layouts.
2. Compose a new world. Refuse one that already contains entities.
3. Set the clock and the periodic schedules.
4. Create identities and write all values in **one atomic setup scope**, through the restore entry points, which game code cannot reach. These skip rules that apply only to gameplay, such as "a historical endpoint must be alive when it is added".
5. Commit. The ordinary commit checks every invariant, builds the spatial index and informs navigation. Persistence needs no second implementation of any of that.
6. Run the declared checks of each subsystem for what one store alone cannot show, for example that claim counts match the claims and that every awaited wakeup exists.
7. Put the new coordinator on hold and call the game's `AfterLoad`, which refills lists from the stores in the order the stores give. Then end the hold.
8. Hand over the new world. The old one runs or stays paused until then, as the game decides.

No command is replayed, no removal hook runs and observers see nothing. If any step fails, the new world is dropped; the old world and the files are untouched.

| Alternative | Why not |
|---|---|
| Fill the arrays directly and rebuild indexes separately | Uses less memory, but duplicates every index build and every check, and the copies can drift apart. |
| Replay game operations | Runs rules and side effects a second time. |

**Cost.** The undo record holds roughly one more copy of the restored rows while loading, and is released afterwards.

**Contracts.** `temporal-execution.md`: the clock can also be set by a load, before the world runs. `simulation.md`: loading is a third origin of state beside setup and gameplay.

### 10. What a game calls

**Today.** A game composes its stores and systems in a constructor and calls `SimulationCoordinator.AdvanceTo` from its loop. Nothing has a lifetime beyond that.

**New**, public in `Engine.Persistence`. The names are a sketch; what each member does is binding.

```csharp
public sealed record PersistenceOptions
{
    public required string RecoveryDirectory { get; init; }     // created when missing
    public required string Build { get; init; }                 // shown to people, never compared
    public string Settings { get; init; } = "";                 // the game's own text, needed to compose
    public int Buffers { get; init; } = 64;                     // of 64 KB each, at least 4
    public TimeSpan PassPause { get; init; } = TimeSpan.FromSeconds(1);
}

public sealed class PersistenceSession : IDisposable
{
    public static PersistenceSession Attach(IPersistentGame game, PersistenceOptions options, SavedFile? replaces = null);
    public StreamStatus Stream(int budget);                     // bytes
    public SaveTicket Save(string path);
    public bool Finish(SaveTicket ticket, TimeSpan timeout);    // blocks, for "save and quit"
    public void End();                                          // orderly end: removes the recovery file
    public void Dispose();                                      // without End: keeps it, like a crash
}

public readonly record struct StreamStatus(
    long Copied, long Remaining, SimulationInstant? Point, SimulationDuration Lag, bool Held, PersistenceIssue? Error);

public sealed class SaveTicket
{
    public SaveState State { get; }                             // Pending, Saved, Failed
    public SimulationInstant? Instant { get; }                  // the moment the save shows, once it is fixed
    public PersistenceIssue? Error { get; }
}

public sealed record PersistenceIssue(string Code, string Message, string? Store = null, string? Name = null);

public sealed record SavedFile(string Path, SimulationInstant Instant, DateTimeOffset Written, string Build, string Settings, PersistenceIssue? Problem)
{
    public static SavedFile Inspect(string path);               // reads the header only
    public static IReadOnlyList<SavedFile> FindRecovery(string directory);   // newest first
    public void Delete();
}

public static class SavedGame
{
    public static LoadResult<TGame> Load<TGame>(string path, Func<TGame> compose) where TGame : class, IPersistentGame;
}

public sealed record LoadResult<TGame>(TGame? Game, IReadOnlyList<PersistenceIssue> Issues) where TGame : class;
```

**A host that uses all of it:**

```csharp
MyGame game;
SavedFile? recovery = SavedFile.FindRecovery(options.RecoveryDirectory).FirstOrDefault();
if (recovery is { Problem: null } && AskPlayer(recovery.Instant, recovery.Written))
{
    var loaded = SavedGame.Load(recovery.Path, MyGame.Compose);
    game = loaded.Game ?? throw new InvalidOperationException(loaded.Issues[0].Message);
}
else
{
    recovery?.Delete();                                          // declined
    recovery = null;
    game = MyGame.Compose();
    game.Populate();                                             // only a new game creates its start world
}

var session = PersistenceSession.Attach(game, options, replaces: recovery);
SaveTicket? saving = null;

while (running)                                                  // once per frame
{
    game.Clock.AdvanceBy(step);                                  // AdvanceStatus.Held while a large save is copied
    if (savePressed && saving is null) saving = session.Save(savePath);
    var status = session.Stream(budget: 256 * 1024);             // status.Lag, status.Error for a warning
    if (saving is { State: not SaveState.Pending }) { Show(saving); saving = null; }

    if (loadPressed)
    {
        var loaded = SavedGame.Load(savePath, MyGame.Compose);
        if (loaded.Game is null) { Show(loaded.Issues); continue; }   // the old game simply goes on
        session.End();
        session.Dispose();
        game = loaded.Game;
        session = PersistenceSession.Attach(game, options);
    }
}

session.Finish(session.Save(savePath), TimeSpan.FromSeconds(30));
session.End();
session.Dispose();
```

**Settings.** Some options of a game decide which stores exist, such as the number of groups in `PerceptionScale` or the lanes in `DecisionOptions`. A load must compose with the options of the save. The game puts them into `Settings` as text in its own format, and reads them with `SavedFile.Inspect` before it composes. The engine only stores the text.

**Lifetime**

- `Attach` needs a composed game and can come before or after the first `AdvanceTo`. It calls `Declare`, checks it, allocates flags and buffers, creates the working file and starts the writer thread. When something is undeclared or wrong it throws a `PersistenceException` with **all** issues and leaves the world unchanged.
- A world has at most one session (`session.attached`). After `Dispose` a new one can be attached; it starts with every block flagged.
- `End` abandons the running pass, closes the working file and deletes it. `Dispose` alone keeps it, so an unhandled exception that runs through a `using` block does not delete the recovery. Both wait for the transaction the writer is in, end a hold, fail a pending save with `save.cancelled`, remove the flags and can be called twice.

**Threads**

- `Attach`, `Stream`, `Save`, `Finish`, `End` and `Dispose` are host calls. They take the lock of the coordinator like `AdvanceTo` and cannot be called from inside an operation.
- There are no events and no callbacks. The game reads `StreamStatus` and `SaveTicket`. The ticket can be read from any thread.
- `Load`, `Inspect`, `FindRecovery` and `Delete` touch no running world and can run on any thread, for example behind a loading screen. `compose` and `AfterLoad` run on the thread that calls `Load`.

**Saving**

- `Save` copies within the call if the world is at a settled instant and the rest fits into the buffers. Otherwise later `Stream` calls carry on, also with budget 0. A game must therefore keep calling `Stream` until the ticket is no longer pending, or use `Finish`, which does this itself and waits for the writer. `Finish` returns false when the time is up; the save stays pending.
- After `AdvanceStatus.BudgetExhausted` the instant is not settled. The save then shows the instant at which the next `AdvanceTo` settles, and `Finish` returns false at once.
- During a hold of an ordinary pass, `Save` uses the point that is being closed, since it has the same instant.
- `Save` does not wait for the pause between passes.
- One save at a time. A second one while another is pending fails at once with `save.busy`.
- A world with an unacknowledged fault cannot be saved: `save.faulted`, also when the fault appears while the save is waiting.
- The directory of `path` must exist. The game chooses names and extensions.

**Recovery**

- The working file is `{guid}.recovery` in the recovery directory. SQLite puts a `-wal` file beside it. `Delete` and `End` remove both.
- A session keeps its file locked. `FindRecovery` skips locked files, so a second running game is not offered as a crash. It deletes files without a consistent point, because they can never be loaded.
- To accept, load the file and attach with `replaces`. The new session deletes the old file when its own first point is written. A second crash before that still finds the old one. To decline, call `Delete`. Ignoring the file keeps it.
- A file that cannot be read is listed with its `Problem`, so the game can say so and delete it.

**Status and errors**

- `Lag` is `Now` minus the instant of the last point, in simulated time. Before the first point, `Point` is null and the lag counts from the instant of `Attach`. `Copied` is for this call. `Remaining` is an estimate: the number of flagged blocks times their size.
- `Error` is the last error that keeps a pass from finishing. It is null again after the next success. `Stream` does not throw for problems of disk or content.
- `Load` returns all issues together and throws only what `compose`, `Declare` or `AfterLoad` throws.

| Code | Reported by | Meaning |
|---|---|---|
| `store.undeclared`, `declaration.invalid`, `session.attached` | `Attach` | See above. `Load` reports the first two as issues. |
| `store.scratch` | `Error`, ticket | A scratch store was not empty at closing |
| `id.foreign` | `Error`, ticket | A stored ID belongs to another world |
| `file.write` | `Error`, ticket | The disk refused; the message has the SQLite or system error |
| `save.busy`, `save.faulted`, `save.cancelled`, `save.check`, `save.swap` | Ticket | See above and decision 5. `save.check`: the copy did not pass. |
| `file.missing`, `file.locked`, `file.format`, `file.damaged` | `Load`, `Problem` | The file itself |
| `world.populated` | `Load` | `compose` created entities |
| `content.store`, `content.layout`, `content.name`, `content.fact`, `content.graph`, `content.map` | `Load` | The rows of the table in decision 8; the issue names the store and the thing |
| `state.invalid` | `Load` | An invariant or a declared check failed |

| Alternative | Why not |
|---|---|
| Events or `Task` for results | The result would arrive on the writer thread, or a game that awaits the save before its next `Stream` call would wait for ever. |
| `Dispose` removes the recovery file | A `using` block would delete it on exactly the exception it exists for. |
| The engine loads the recovery on its own | Whether to lose the time since the last explicit save or to keep it is the player's choice. |
| A lock file beside the recovery file | The exclusive lock of SQLite already ends with the process. |

**Evidence.** Tried on Linux with SQLite 3.55 in a script, not with the pinned package: a second process gets "database is locked" while the writer lives. After the writer is killed, the same file opens read-only and contains everything committed. `VACUUM INTO` works under that lock, and the copy has no write-ahead log.

**Contracts.** The new `persistence.md`.

## Every store and what happens to it

This is the complete list of stores registered by `engine/src` at `3d5dd97`. `Engine.Viewer` composes worlds with only `bodies` for its demos; they are not saved and do not change. `EntityId` and `RequestHandle` are always translated and are marked **ID**. All other numbers are written unchanged unless the last column says otherwise.

**`Engine.Simulation`**

| Store | Row | Kept | Needs translation |
|---|---|---|---|
| A spatial store, in the examples `bodies` | `SpatialBody` | Saved | `Definition` (from 1, none 0), `State` per definition |
| `{name}.pending` of `CoalescedRequests` | `CoalescedEntry` | Saved | ID of the request |
| `{name}.requests` of `CoalescedRequests` | `CoalescedRequest` | Saved | ID |

**`Engine.Gameplay`**

| Store | Row | Kept | Needs translation |
|---|---|---|---|
| A reservoir store | `Reservoir` | Saved | `Resource` |
| `{need}` | State of the game | Saved | What the game's type holds |
| `{need}.hold` | `NeedHold<TCondition>` | Saved | None; `Owner` is a token chosen by the game |
| `{domain}.claims` | Sequence of `Claim<TPool>` | Saved | ID of the expiry, pool; owner and domain hash unchanged |
| `{domain}.members` | `EntityId` to `TPool`, count | Saved | ID, pool |
| `{domain}.numbers` | `long` | Saved | None |
| `{domain}.expiry` | Queue of `ClaimExpiry<TPool>` | Saved | ID, pool |
| `inventory.items`, `.containers`, `.weights` | `Item`, `Container`, `Weight` | Saved | None; bits are chosen by the game |
| `inventory.locations`, `.attachments` | `EntityId` to `EntityId`, role | Saved | ID. Check: attachments are exactly the locations with a role. |
| `inventory.owners` | `Owned` | Saved | ID |
| `{kind}.stock` | `EntityId` to definition, amount | Saved | ID, definition |
| `{kind}.stacks` | `Stack<TDefinition, TState>` | Saved | Definition, and what `TState` holds |
| `{kind}.items` | `ItemOf<TDefinition>` | Saved | Definition |
| `{group}.activity` | `ActivityRoot` | Saved | ID of the cleanup, `Activity` in the list of the group, `Reason` and `Blocker` (none 0) |
| `{group}.branch.{n}` | `ActivityBranch` | Saved | ID of the wakeup |
| `{group}.wake` | Queue of `ActivityWake` | Saved | ID |
| `{group}.notice.{n}` | Queue of `ActivityNotice` | Saved | ID, group |
| `{group}.state.{type}.{i}` | State of the activity | Saved | What the type holds |
| `{group}.hold.{type}.{i}` | `Obligation<TArgs>` | Saved | What `TArgs` holds |
| `{group}.interest.{type}.{i}` | `Interest<TWatch>` | Saved | ID of the waiter, what `TWatch` holds |
| `activity.pending` | `PendingActivation` | Saved | ID, `Group`, `AwaitedGroup`, `Activity` in the list of deferrable activities |
| `activity.pending.{type}` | Parameters | Saved | What the type holds |

**`Engine.Planning` and `Engine.Navigation`**

| Store | Row | Kept | Needs translation |
|---|---|---|---|
| `{plans}.actions` | Sequence of actions of the game | Saved | What the game's type holds |
| `{plans}.plan` | `PlanHeader` | Saved | `Group`, if the plan store belongs to an activity runtime: `PlanStore.Declare(save, runtime)`. With null as runtime the number is unchanged and is 0. |
| `navigation.bodies` | `NavigationBody` | Saved | `Contexts`, a bit for each context |
| `movement.movers` | `Mover` | Saved | `Owner.Group` in the list given to movement (none -1), `Policy`, `Locomotion`, `Goal`, `Connection` (none -1), ID of the target. Route state is reset, see decision 6. |
| `movement.interactions` | `ActorInteraction` | Saved | `PassiveRole` |

**`Engine.Gameplay.Examples`**, beside the stores above that the examples compose

| Store | Kept | Needs translation |
|---|---|---|
| `barricade-site` | Saved | None |
| `synthesizer`, `synthesis-completion`, `synthesis-receipt` | Saved | ID, `Recipe` |
| `flashlight` | Saved | Definition |
| `farm.member-of`, `farm.depot-knowledge` | Saved | ID, also inside `DepotId` |
| `decision.deciders`, `decision.member-of` | Saved | ID |
| `decision.places`, `decision.zombies`, `decision.wanting` | Saved | None |
| `decision.intents`, `decision.chasing` | Saved | `NavPoint.Context` |
| `decision.knows`, `decision.settlement-knows` | Saved | ID, `PlaceGood.Good`, a position in the goods catalog counted from 0 |
| `decision.actions` | Saved | ID, `Good`, `Recipe` |
| `decision.cursor` | Saved | None. It is a position in `_deciders`, which `AfterLoad` refills in the order of the store. The next round may begin with another actor, which the agreed guarantee allows. |
| `decision.produce.{lane}`, `decision.commit` | Scratch | Nothing. They hold handoff tickets and are scheduled and run within one instant. |
| `decision.lane.{lane}` | Scratch | Nothing. It is never filled and only carries access rights. |
| `member-of`, `settlement-knows`, `survivor-knows` | Saved | ID, also inside `FacilityId` and `SubjectId` |
| `scout`, `survivor-{i}` | Saved | None; `Route` is a position the example assigned |
| `horde-{i}` | Saved | ID of the target |

**State outside stores**

| State | On load |
|---|---|
| Clock, periodic schedules | Saved by persistence itself |
| `_deciders` and `_zombies` of `DecisionWorld`, the dispatcher entity | Refilled in `AfterLoad` from `decision.deciders`, `decision.zombies` and `decision.cursor` |
| `Clones`, `Survivors`, `Zombies`, `Facilities`, `Settlement` of `PerceptionWorld` | Refilled in `AfterLoad` from its stores. The movement of the example depends on the position in `Survivors`, so each survivor goes back to the position in its `Route`. |
| `ObservationBuffer` fields of `PerceptionWorld` | Empty at a settled instant: filled and consumed by systems with equal interval |
| `DecisionCounters`, `Acquisitions`, statistics, search workspaces, caches, route buffers | Not saved, start empty |

## Delivery order

Only dependencies are fixed. Each stage leaves `engine/` building and its tests passing.

| Stage | Needs | Works afterwards |
|---|---|---|
| 1. Windows check | Nothing | The SQLite choice stands or is reported (PRE-01) |
| 2. Declarations | 1 | Every engine subsystem and example declares its stores; composing and populating are separate; names are unique. Nothing is saved yet. |
| 3. Explicit save and load | 2 | `Attach`, `Save`, `Finish` and `Load` in their final form and file format, with all translations and compatibility checks |
| 4. Streaming | 3 | `MarkChanged` and the passes. From here a save copies only what is still changed. |
| 5. Recovery | 4 | `FindRecovery`, `replaces`, `End`, and the tests with a killed process |
| 6. Contracts | 2 to 5 | `persistence.md` and the affected contracts |

**How the explicit save works before streaming exists.** In stage 3 nothing maintains the flags yet, so each `Save` first sets all of them. The world then goes through the same buffers, hold, writer and closing transaction as later. Stage 4 removes that one step and adds the calls to `MarkChanged`. Copy methods, encoding, file, hold, swap and load do not change, and `Stream` exists from stage 3 because it carries a pending save.

Stage 3 comes before stage 4 because a comparison of a streamed point with a full copy needs the full copy.

## Scope

**In scope:** decisions 1 to 10 for every store listed above. It is one milestone, because explicit save, streaming and recovery use the same blocks; building full saves first and blocks later would rework every subsystem twice.

**Not in scope:** migrations, formats of the old engine, world streaming, statistical fidelity, save menus and slot management, compression, encryption, and qualification of Linux or NativeAOT.

## Acceptance

Each row is delivered and recorded on its own. The ledger has the same IDs.

| ID | Outcome |
|---|---|
| PRE-01 | On the Windows machine the SQLite library loads and a process that is writing can be killed, checked before any engine change. |
| AC-01A | Every store in the list above is declared as listed. Attaching a world with an undeclared store is refused and names every such store. |
| AC-01B | Composing creates no entity, in all examples. Populating is a separate step. Loading into a composed world with entities is refused. |
| AC-01C | Saved names are stable: catalogs are named, periodic systems have unique names, a type can state a fixed save name, and no name contains an assembly version. |
| AC-02A | Component stores, dense stores and the entity table are identical after load. |
| AC-02B | Sequences are identical after load, including reserved capacity. |
| AC-02C | Relationships are identical after load in both directions, including historical pairs with dead endpoints. |
| AC-02D | Request queues are identical after load and deliver in the same order. |
| AC-02E | The clock and the periodic schedules are identical after load. |
| AC-02F | IDs point to the new identities. Dead references stay dead and distinct. An ID beyond the issued generations rejects the file. |
| AC-02G | Every number with a name list is translated by name, shown with every list in a different order. |
| AC-03A | Needs, their holds and reservoirs carry on after load. |
| AC-03B | Running, suspended and ending activities carry on after load, with their conditions, delays, held obligations and notices. |
| AC-03C | Pending activations and coalesced requests are delivered once after load. |
| AC-03D | Inventory carries on after load: contents, attachments, owners, stock, stacks and carried mass. |
| AC-03E | Claims carry on after load: they expire or are released once, and nothing stays reserved. |
| AC-03F | Knowledge and memberships carry on after load. |
| AC-03G | Bound and unbound plans carry on after load from the same step. |
| AC-03H | Movement carries on after load: part way along a route, in a local detour, waiting at a connection and paused. |
| AC-04A | A game declares its own stores, references, lists and checks with the same public types as the engine. |
| AC-04B | The state of every example world survives a load, and its lists are refilled. |
| AC-05A | The simulation never waits for the disk while streaming. With a blocked writer it keeps advancing and only the lag grows. |
| AC-05B | A closed point equals a full copy of the same instant, whatever changed between the calls of the pass. |
| AC-05C | A world that does not change writes nothing, and passes keep the pause between them. |
| AC-06A | A crash at any moment loads the last consistent point and never a mixture. |
| AC-06B | Point, lag, remaining bytes, hold and error are reported as decision 10 says. |
| AC-06C | A crashed session's file is found, accepted, declined, kept and replaced as decision 10 says. A running one is not offered. |
| AC-06D | After a write error in any phase the simulation goes on, the previous point loads, and a later attempt gives a correct point. |
| AC-07A | An explicit save replaces the previous one only after the check. |
| AC-07B | A failure or a kill at any step leaves the previous save loadable. |
| AC-07C | The save shows the instant at which it was asked for, or the next settled one. During the hold, writing is refused and reading works. |
| AC-07D | The ticket, a second save, `Finish`, `End` and `Dispose` behave as decision 10 says. |
| AC-08A | Added content of every kind in decision 8 keeps old saves loading. |
| AC-08B | A removed or renamed thing rejects the save only if the save uses it. |
| AC-08C | Changed fields and enum members of stored types are rejected. |
| AC-08D | A changed activity graph is rejected for a run in progress and loads for an ended one. |
| AC-08E | A changed map is rejected, through the hash of the manifest or the one the game gives. |
| AC-08F | A changed unit mass is rejected if the save uses it. |
| AC-08G | Damaged, truncated and foreign files are rejected. |
| AC-08H | A rejected load reports all differences together with the codes of decision 10. |
| AC-09 | A failed load leaves the running world and the files untouched. |
| AC-10A | Warmed writes allocate nothing, with and without persistence attached. |
| AC-10B | Warmed streaming and closing allocate no managed memory, the writer thread included. |
| AC-10C | A `Stream` call copies no more than its budget while streaming, or one block if that is larger. |
| AC-10D | Copies never need more than the fixed buffers, also for an explicit save right after a load. The one exception is a single block larger than all of them. |
| AC-10E | The closing copy follows what changes during one round, not the size of the world. |
| AC-10F | A load leaves no second copy of the state in memory. |
| AC-10G | Repeated passes grow neither retained memory nor the number of stored block versions. |
| AC-10H | The field names that observers see and the format of `MutationExport` are unchanged. |
| AC-11 | The host example of decision 10 works from a new game to a recovery, with the public interface only. |
| DOC-01 | `docs/greenfield/persistence.md` describes the guarantees, how a game declares state, the calls, the file, the limits and the commands. |
| DOC-02 | The contracts named in decisions 1 to 10 are updated. |

No timing is an acceptance criterion. Reported are allocated bytes, retained memory, bytes copied per call and at closing, and bytes written per changed byte. Times are shown for diagnosis only.

## Tests

Integration tests on real stores and real SQLite files, with an own temporary directory for each run.

- **Identical after load:** save and load in two processes, so that both use the same world number and an ID that was not translated can look valid. Compare each store through its public reader, using the map from saved to new identities. The loading process creates its entities, catalogs and lists in a different order, so that untranslated numbers fail.
- **Continue after load:** one test per row of AC-03, saved in the middle of work: a suspended activity that holds a claim, a mover part way along its route, one in the middle of a local detour and one waiting at a connection, a deferred plan start, a coalesced request. One settlement scenario saves in one process and continues in another.
- **Streaming:** change, add, remove, destroy and reserve sequence capacity between the calls of one pass, including in blocks already streamed, in stores that were empty when persistence was attached and in stores that grow during the pass. Compare the closed point with a full copy. Show on two world sizes with the same activity that the closing copy has the same size. Block the writer and show that the simulation keeps advancing.
- **Crash and recovery:** kill the process with pending blocks written, and inside the closing transaction. Then find, load, decline and replace the file as in decision 10. A file of a running session is not offered.
- **Write errors:** fail a write during a pass, after the closing copy and during a hold. The simulation goes on, the previous point loads, and a later retry gives a correct point.
- **Explicit save, on Windows:** fail at each step, kill the process during the copy, and hold the save open from a second handle during the swap.
- **Host:** the example of decision 10 runs as a test on `DecisionWorld`: new game, run, save, load, continue, crash, recover.
- **Compatibility:** one case per row of the table in decision 8, including an ended run of a changed graph, plus a truncated file and a changed byte.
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

**First step of the implementation (PRE-01), before any engine change:** on the Windows machine, open, write, close and reopen one file with the pinned package, and kill a second process that is writing. Also check there that the file of a running writer cannot be opened by another process, and that it can after the kill. If the library does not load, use another SQLitePCLRaw native bundle for the same package. If neither loads, stop and report, because SQLite is part of the agreement.

Power loss cannot be tested here. Flushing before the swap and keeping the previous save are the protection.

## Ledger

[`.execution/M073.md`](../../.execution/M073.md)
