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
      └── at a quiet instant: the blocks still changed ──> one transaction ──> new consistent point
                                                                                   │
                                        explicit save: copy, check, swap ──> save file
```

- **Block:** the saved rows of a fixed range of keys of one store. It is the unit of change tracking, streaming and storage.
- **Pass:** one round of streaming that ends in a consistent point.
- **Consistent point:** a state of the working file that belongs to one simulation instant. Only consistent points can be loaded.
- **Quiet instant:** the coordinator is between host calls, has no unacknowledged fault, and nothing is due at or before its current time.

## Planner decisions

Statements about the engine come from reading the code at `3d5dd97`. No engine code was changed or built for it. The file layout was tried with Microsoft.Data.Sqlite 10.0.16 in a small .NET 10 program on Linux, and with a script. Persistence applies to worlds with a coordinator. Numbers marked *assumption* have no measurement behind them.

### 1. Streaming and the consistent point

**Problem.** Streamed blocks are copied at different instants. A file made of them alone could hold an item in two places or in none.

**Mechanism.**

1. The host calls `Stream(budget)` between advances, for example once per frame. The call copies changed blocks up to the budget into pooled buffers, clears their changed flags and returns. Encoding and writing happen on a background thread.
2. The working file stores these blocks as *pending*, beside the last consistent point and without touching it.
3. Blocks that change again during the pass are streamed again. The pass is ready to close when what is still changed fits a closing limit set by the host, or when another round no longer makes it smaller.
4. The next quiet instant closes the pass. The blocks that are changed at that instant are copied together with the clock and the periodic schedules. One transaction writes them, makes the pending blocks current, deletes the versions they replace and advances the point.

**Why the point is consistent.** A block without a changed flag has not changed since it was copied, so the copy equals its content at the closing instant. Every other block is copied at that instant.

**Crash.** Load ignores pending blocks and uses the last consistent point. The loss is the lag: the time since the instant of that point. The engine reports the lag and the bytes still to stream.

**Slow disk.** The simulation never waits for the disk. When the writer has too many buffers open, `Stream` copies nothing and the lag grows. A failed write sets the flags of its blocks again and reports the error, and the pass does not close until they have been written. If the closing transaction itself fails, its blocks are flagged again and the previous point stays.

**After a load.** IDs are new, so every block counts as changed and the first pass writes the whole world. Until it closes, a crash goes back to the loaded save.

| Alternative | Why not |
|---|---|
| Close as soon as every block was streamed once | The pause would grow with the length of the pass, and so with the world. |
| Copy everything that changed at one instant, again and again | This is the timed snapshot that is ruled out. All changes are copied in one pause. |
| Freeze an instant and keep old values of blocks that change before they are written | No closing copy, but every write in the engine must check whether to keep the old value. |
| Write a log of every change | Always up to date, but it needs a record for each change, a replay on load and regular compaction. |

**Evidence.** `AdvanceTo` settles each instant completely before it moves the clock, so a quiet instant exists after every call that reaches its target. Only closing needs it; streaming can copy at any host boundary, because whatever changes later gets its flag back. In the .NET program, killing the writing process with pending blocks in the file, and again inside the closing transaction, left the previous point loading unchanged both times.

**Cost.** The closing pause is a memory copy of what is changing at that moment, such as moving actors. Repeating rounds before closing keeps it to that: without them, a long first pass of a large world would leave everything that changed meanwhile to the pause. Finding changed blocks scans one byte per block. The first pass writes the whole world and does grow with it. Example with assumed numbers: 35 MB of state at 256 KB per call and 60 calls a second take 2.3 seconds.

**Limit.** "A few seconds" is a target the game reaches through its budget, not something the engine can promise for every disk and every amount of change. That is why the lag is reported.

### 2. Blocks and change tracking

**Mechanism.** Each store gets one changed flag per block, a whole byte. The flag is set where the engine already raises a revision, because every committed change passes there:

| Place | Covers |
|---|---|
| `Store<T>.Write` | Immediate single writes |
| `Journal<T>.ApplyDeferred` | Observed bulk passes |
| `Publish` of the component, sequence, relationship and request journals | Atomic scopes, including adding, removing and entity destruction |
| `RequestQueue.Retire` | Requests that have run |
| `EntityTable.Create` and `Destroy`, `RequestQueue.Allocate` | Issued identities, even when the scope is rolled back |

- The block of a change is `key / keysPerBlock`. Keys are entity slots, pair slots, request slots or cells.
- `keysPerBlock` is a power of two per store that gives about 16 KB of rows *(assumption, to be tuned)*. Sequences use 32 owners because their lengths vary.
- A whole byte is needed because partitioned passes write different keys of one block in parallel. Setting bits in a shared byte would lose flags.
- The last row of the table matters because a rolled back creation still uses up its generation. Game code may keep that ID and store it later, and load must then recognise it as dead (decision 6).
- Flags exist only while persistence is attached. Attaching sets them all.

**Evidence.** All assignments to stored values in `Engine.Simulation` were listed. Each one belongs to one of these places or to a rollback, which restores the old value.

| Alternative | Why not |
|---|---|
| Compare the existing revisions with those last saved | Needs no flag, but finding the changes scans every key of every store. |
| Use observation subscriptions | They build a record per observed field. Saving would cost evidence nobody asked for. |
| One flag per key | Copies less, but the list to walk is far longer and the file gets many tiny rows. |

**Cost.** One byte store per committed change and no allocation. One changed row writes its whole block.

### 3. Encoding

**Recommendation: fixed-width binary, field by field, driven by the engine's `ValueSchema<T>`.**

**Mechanism.** `ValueSchema<T>` already knows the name, type, offset and size of every field of every stored type and refuses types it cannot describe. Streaming copies rows as they are in memory. The background thread then writes each field little-endian in schema order, without padding. Each row carries its key, its entity or pair where it has one, and the value. Requests also carry their insertion number, so that requests due together keep their order.

Identities and definition numbers are written as they are. The file also holds the lists that give these numbers a meaning, and load translates them (decision 6). Streaming therefore needs no lookups.

| Alternative | Why not |
|---|---|
| Source-generated serialization, the preference in the [December notes](../research/technical-architecture-discussions.md#agreed-persistence--concrete-technical-design--2026-12-25) | It works and avoids reflection. But it describes every stored type a second time, and both descriptions must agree. Generic types such as `Stack<TDefinition, TState>` get their final form only in a game, so the generator would have to run in every game project. |
| MessagePack or JSON | Repeats tags or names in every row and still needs the same translation. |
| The raw memory | No encoding step, but it stores padding and depends on the layout chosen by the runtime. |

**Cost.** Reflection runs once per stored type, which registering a store does today anyway. NativeAOT stays out of reach, as it already is, because `ValueSchema<T>` uses `DynamicMethod`.

**Sizes.** Adding up the fields of the stored types gives about 1.7 KB per active character, 140 bytes per individual item and 46 bytes per known fact, without file overhead.

### 4. File layout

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
- `store.layout` holds field names, types and enum members with their numbers as text, so a rejected load can name the difference.
- `name` holds the lists behind stored numbers, for example which item is number 12 of a catalog. Lists that grow during play, such as the activity reason texts, are completed when a pass closes.
- `section` holds the few values that live outside stores.
- The working file uses a write-ahead log with `synchronous=NORMAL`. A killed process loses nothing committed. A power cut may lose the latest points but does not mix them.

| Alternative | Why not |
|---|---|
| A table per store with real columns | Readable with SQL, but this is the game-table model that was ruled out, and its schema changes with every type. |
| One file per block, or one custom file | We would have to build transactions, free space handling and recovery that SQLite has. |

**Evidence.** In the script, replacing, deleting and closing behaved as described and left one row per block. SQLite's `integrity_check` rejected a file cut in half but accepted one with a changed byte inside a block. Each block therefore carries a CRC32C, which .NET has built in.

### 5. Explicit save: copy and swap

1. At a quiet instant, close the running pass at once: copy every block that is still changed. The simulation continues after this copy.
2. In the background, commit the point as usual.
3. `VACUUM INTO` writes a compact copy beside the save file, without a write-ahead log. Pending blocks must not exist at this moment, so streaming holds back until the copy is complete.
4. Flush the copy, reopen it, run `integrity_check` and compare the CRCs and the point.
5. Rename it over the previous save with `MoveFileEx`, replacing and writing through.

"Saved" is reported after step 5. Any failure before it leaves the previous save untouched and is reported. On Windows the rename fails while another program holds the save open; it is retried for a bounded time and then reported. `ReplaceFile` is avoided, because one of its [documented failures](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew#return-value) leaves no file under the save's name.

**Recovery file.** The working file is the crash recovery. Each session writes its own. After a crash the engine offers the old one with its instant; the game decides whether to use it. It is kept until then, and until the new session has its first consistent point.

**Cost.** Each explicit save writes the whole file once more and needs room for a second copy. Its pause copies everything not streamed yet. Right after a load or the start of a game that is nearly the whole world; later it is as short as an ordinary closing.

### 6. Translating identities and numbers

**Problem.** Load creates new IDs, and many stored numbers mean something only in the process that wrote them.

**Mechanism.** First create everything that can be referred to, then fill in the values.

1. Create one entity per saved live entity and reserve one request slot per saved request. Keep a map from saved to new. `RequestQueue` already separates `Allocate` from `Insert`.
2. Write all values and replace every reference through the maps. Since all targets exist, the order does not matter.
3. A reference to something that no longer exists gets an ID that is created and retired at once. It stays dead and stays different from other dead references. This matters for `Historical` relationships, whose pairs are keyed by such IDs. The file stores the highest generation issued per slot; a reference beyond it was never valid and rejects the file.
4. Numbers with a name list go from saved number to name to the number in the new build.

| Stored value | On load |
|---|---|
| `EntityId`, `RequestHandle`, also inside claims, waits, plans and request arguments | New identity |
| `DefinitionId<T>`, including its catalog number | By catalog and definition name |
| `SpatialBody.Definition` and `State`, `ActorInteraction.PassiveRole` | By name from the physical catalog |
| `Mover.Policy`, `Mover.Locomotion`, the area in `NavDestination.Value` | By name of the policy, strategy or area |
| Group and activity numbers in `ActivityRoot`, `PendingActivation`, `PlanHeader`, `MovementOwner` | By group and activity name |
| `ActivityRoot.Reason` and `Blocker` | By text, interned again |
| `TerrainContextId`, `NavigationBody.Contexts`, `Mover.Connection` | By context and connection name |
| `Mover.Route`, `Leg`, `Waypoint`, `Maneuver`, `MovementProgress.Basis` | Reset as for a new corridor, because routes are recalculated. `Maneuver` keeps `DeferredSince` and `Data`. |
| `ActivityRoot.FailedNode` | By node path, for the last run of an actor |
| `ClaimToken.Domain` | Unchanged, because it is computed from the domain's name |
| Game-defined numbers and bits, such as `Item.Categories` | Unchanged |

`ValueSchema<T>` already recognises `EntityId` and `RequestHandle`. It learns `DefinitionId<T>` and `TerrainContextId`. A plain `int` that is really a position, such as `Mover.Policy`, cannot be recognised, so its subsystem declares the field and the list it refers to.

The mover row needs care. `MovementStep` restarts a maneuver only when the corridor changed **and** `Mover.Route` is not zero. Resetting the route alone would therefore carry an old local path onto a new corridor.

| Alternative | Why not |
|---|---|
| Translate while streaming and save names | A lookup for every value written instead of once per load. |
| Turn dead references into "none" | Two historical relationships could collapse into one. |

**Main risk.** A plain number that nobody declares loads without an error and points at the wrong thing. The tests therefore load into a build where every catalog and list is in a different order.

### 7. What is saved, and how a game declares it

**Mechanism.** Every store is declared as saved or as scratch. A world with a store that has none cannot be saved, and the error names it.

| Declaration | Meaning | Examples |
|---|---|---|
| Saved | Written and restored | Bodies, needs, items, claims, knowledge, plans, activities, movers, request queues |
| Scratch | Must be empty when a pass closes, otherwise closing is refused | The staged decision queues that carry tickets |

- Each engine subsystem offers one method that declares its stores, number lists and sections. A game calls it for what it composes and declares its own stores the same way. The declaration types live in `Engine.Simulation`; only a new `Engine.Persistence` project references SQLite.
- Saved state outside stores needs a section. The known case in the engine is the periodic schedules (`NextDue`, `LastSuccess`).
- The spatial index and the navigation structures are derived, live outside stores already and are rebuilt.
- Lists in the examples that repeat what stores hold, such as decision-makers, zombies or facilities, are rebuilt from the stores.
- Not saved: observation history, route buffers, handoff slots, statistics and search workspaces.

**Composing and populating.** Creating a game becomes two steps. Compose registers stores, queues and systems and creates no entity. Populate creates the initial world and runs only for a new game. Otherwise a load would bring back initial objects that the player destroyed. Two examples must change: `PerceptionWorld` populates in its constructor, and `ComposeStaged` in `DecisionMaking.cs` creates its dispatcher entity while composing.

**Names.** Saves refer to stores, groups, policies and periodic systems by name.

- Definition catalogs have no name today; the game gives one when it declares them.
- Periodic systems are not checked for unique names today; that check is added.
- Activity stores are named after C# types (`{group}.{kind}.{type}.{index}`, `activity.pending.{type}`), so renaming or moving a parameter type would make old saves incompatible. A type can therefore state a fixed save name; without one, its C# name is used.

**Limit.** The engine cannot see state that a game keeps in an ordinary C# field. The documentation has to say so, and the continue-after-load tests have to find such state.

### 8. Compatibility

**Mechanism.** A save depends only on what it uses, and that is checked by name when it is used.

| Change in the game | Old save |
|---|---|
| Added definition, store, system, activity or enum member | Loads. New stores start empty. A new periodic system first runs at its next regular instant after the loaded time. |
| Removed or renamed thing that the save does not use | Loads |
| Removed or renamed thing that the save uses, including the last activity an actor ran | Rejected |
| Enum member that now has a different number | Rejected |
| Changed fields of a stored type | Rejected, if the save has rows of it |
| Changed graph of an activity | Rejected, if an actor in the save is in the middle of it |
| Changed map | Rejected |
| Changed value or rule under the same name, such as an item's weight | Loads and continues under the new rule. This is not detected unless it breaks an invariant. |

- The graph of an activity is compared through its node paths, such as `lab.work/0.holding/body/2.lab.poison`, which the compiler already builds.
- The map is compared through a hash of the produced terrain file, which `TerrainContent` does not offer today. Static geometry built in code, such as the walls in `PerceptionWorld`, belongs to the map and is hashed by the game.
- **Why a changed map is rejected:** saved positions are only known to be valid on the map they were made on. After a change an actor could stand inside a new wall, and nothing would notice. The price is that every map edit invalidates old saves. This follows the agreed rule for other incompatible changes and can be relaxed later without a new file format, because context and connection names are stored.
- Load collects all differences and reports them together.

| Alternative | Why not |
|---|---|
| One hash over the whole game | Every added item would reject every old save. |
| A version number raised by hand | Forgetting it once loads a wrong save. |

### 9. Load order

1. Open the file read-only. Check format, integrity, CRCs, map and layouts.
2. Compose a new world. Refuse one that already contains entities.
3. Set the clock and the periodic schedules.
4. Create identities and write all values in **one atomic setup scope**, through restore entry points that game code cannot reach. These skip rules that apply only to gameplay, such as "a historical endpoint must be alive when it is added".
5. Commit. The engine's ordinary commit checks every invariant, builds the spatial index and informs navigation. Persistence needs no second implementation of any of that.
6. Each subsystem checks what one store alone cannot show, for example that claim counts match the claims and that every awaited wakeup exists.
7. Hand over the new world. The old one runs or stays paused until then, as the game decides.

No command is replayed, no removal hook runs and observers see nothing. If any step fails, the new world is dropped; the old world and the files are untouched.

| Alternative | Why not |
|---|---|
| Fill the arrays directly and rebuild indexes separately | Uses less memory, but duplicates every index build and every check, and the copies can drift apart. |
| Replay game operations | Runs rules and side effects a second time. |

**Cost.** The undo record of the commit holds roughly one more copy of the restored rows while loading. The engine keeps such buffers for reuse, so the load must not return them to the world's pool; otherwise the extra copy stays for the whole session.

## Scope

**In scope:** decisions 1 to 9 for all state that `engine/` and its examples hold today. It is one milestone, because explicit save, streaming and recovery use the same blocks; building full saves first and blocks later would rework every subsystem twice. The explicit save is built first and streaming second.

**Not in scope:** migrations, formats of the old engine, world streaming, statistical fidelity, save menus and slot management, compression, encryption, and qualification of Linux or NativeAOT.

## Acceptance

| ID | Outcome |
|---|---|
| AC-01 | Every registered store is declared. Saving a world with an undeclared store is refused and names it. Composing creates no entities. |
| AC-02 | Every kind of store, the clock, the periodic schedules and the request queues are identical after load. References point to the new identities, dead references stay dead and distinct. |
| AC-03 | Work in progress finishes after load with nothing lost, duplicated or left reserved: needs, activities, inventory, claims, knowledge, plans and movement. |
| AC-04 | A game declares its own state the same way. The examples' state survives a load. |
| AC-05 | Changed blocks stream without waiting for the disk. A closed point equals a full copy of the same instant. |
| AC-06 | A crash at any moment loads the last consistent point and never a mixture. Lag and remaining bytes are reported. |
| AC-07 | An explicit save replaces the previous one only after the check. A failure or a kill at any step leaves the previous save loadable. |
| AC-08 | Added content keeps old saves loading. Each incompatible change in decision 8, and each damaged file, is rejected with the reason. |
| AC-09 | A failed load leaves the running world and the files untouched. |
| AC-10 | Change tracking adds no allocation to warmed writes. One `Stream` call copies no more than its budget, or a single block if that is larger. The closing copy follows what changes during one round, not the world. A load leaves no second copy of the state in memory. Repeated passes grow neither retained memory nor the number of stored block versions. |
| DOC-01 | `docs/greenfield/persistence.md` describes the guarantees, how a game declares state, the file, the limits and the commands. Affected contracts are updated. |

No timing is an acceptance criterion.

## Tests

Integration tests on real stores and real SQLite files, with an own temporary directory for each run.

- **Identical after load:** compare each store through its public reader, using the map from saved to new identities. The loading process has created other worlds and catalogs first, and its catalogs and lists are in a different order, so that untranslated numbers fail.
- **Continue after load:** one test per subsystem in AC-03, saved in the middle of work: a suspended activity that holds a claim, a mover part way along its route, one in the middle of a local detour and one waiting at a connection, a deferred plan start, a coalesced request. One settlement scenario saves in one process and continues in another.
- **Streaming:** change, add, remove and destroy between the calls of one pass, including in blocks already streamed. Compare the closed point with a full copy. Show on two world sizes with the same activity that the closing copy has the same size. Block the writer and show that the simulation keeps advancing.
- **Crash:** kill the process with pending blocks written, and inside the closing transaction.
- **Explicit save, on Windows:** fail at each step, kill the process during the copy, and hold the save open from a second handle during the swap.
- **Compatibility:** one case per row of the table in decision 8, plus a truncated file and a changed byte.
- **Allocation:** the existing warmed allocation tests also pass with persistence attached.

## Can it be built and verified?

| Need | Status |
|---|---|
| Windows x64 with the .NET 10 SDK, building and testing from `engine/` | *Documented* in earlier ledgers; the same machine is assumed |
| Microsoft.Data.Sqlite 10.0.16 restores, opens, writes, runs `VACUUM INTO` and swaps the copy | *Checked* on Linux x64 with SDK 10.0.116 |
| Its native library for Windows | *Checked* that a `win-x64` publish contains `e_sqlite3.dll` for x64. *Not checked* that it loads on Carl's machine. |
| A process can be started and killed in the middle of a write | *Checked* on Linux. On Windows *documented*: the older suites in `src/` use the same .NET calls. |
| Replacing a file by rename on Windows, also while it is held open | *Documented* by Microsoft; proved by the tests of AC-07 |

**First step of the implementation, before any engine change:** on the Windows machine, open, write, close and reopen one file with the pinned package, and kill a second process that is writing. If the library does not load, use another SQLitePCLRaw native bundle for the same package. If neither loads, stop and report, because SQLite is part of the agreement.

Power loss cannot be tested here. Flushing before the swap and keeping the previous save are the protection.

## Ledger

[`.execution/M073.md`](../../.execution/M073.md)
