# Milestone — Persistence: save and restore

**ID:** M073
**State:** draft
**Type:** feature

This draft authorizes no implementation.

## Implementation responsibility

You own delivery of this milestone as a whole. It condenses earlier planning: intent, design, findings, assumptions and expected outcomes. Planning is informed guidance, not a script. Choose the technical approach that best achieves the outcomes within the invariants below, and explain consequential choices and discoveries. Ask the owner only when progress needs information, authorization or a product decision you cannot reasonably establish.

## Goal and target capability

A game built on `engine/` can save its authoritative simulation and later load it into a new world that continues correctly, and recovers from a crash with little lost progress. Both games need this. `engine/` has no persistence today.

## Settled

### Owner decision: verification standard (2027-01-01)

A loaded run **does not have to match** the run that was never interrupted. The save does not preserve memory layout: dense store order, relationship link order or free lists.

Delivery must show that:

- state is identical right after loading, compared by identity and not by storage position;
- work in progress then finishes, with nothing lost or duplicated;
- each subsystem has a test that continues after a load, because comparing state alone can miss state that was never saved.

Order with a defined meaning is state, not layout, for example the order of scheduled requests under [temporal execution](../greenfield/temporal-execution.md#advancement-and-ordering).

Reasons: no requirement asks for an exact match; the agreed concurrency direction excludes complete deterministic replay; and the save format stays independent of store layout. Rejected: saving memory order, and requiring a match with the uninterrupted run. Accepted cost: forgotten state is harder to detect. Changing today's order-dependent behaviour is **not** part of this milestone (see the follow-up list at the end).

### Owner decisions: architecture round (2027-01-01)

- **Loading creates new runtime IDs.** A save never restores them. References are written as labels that mean something only inside that save. No GUIDs, because nothing names an entity outside its own save.
- **A working file receives the changed blocks,** as the December design describes, instead of every save writing all state anew.
- **Changed state is streamed, not snapshotted on a timer.** While the game runs, changed blocks flow asynchronously into the working file. The accepted loss of a few seconds after a crash is the lag of that stream.
- **Copy and swap.** An explicit save is published by copying the working file, checking the copy and renaming it over the previous save. See [Working file and publication](#working-file-and-publication).
- **Raw timings decide nothing here,** because the development machine is shared. Acceptance uses bytes, allocations, retained memory and structural checks, as [performance policy](../greenfield/performance.md) already requires. Durations may be reported as diagnostics.

### Settled by earlier agreements

From [Persistence — concrete technical design, 2026-12-25](../research/technical-architecture-discussions.md#agreed-persistence--concrete-technical-design--2026-12-25) unless noted. Research is not authority by itself; these become binding when this milestone is `ready`.

- In-memory authoritative simulation with checkpoint persistence. Gameplay does not run on a database.
- SQLite through Microsoft.Data.Sqlite directly. No EF Core, no relational domain model.
- Subsystem-owned persistence contracts. A coordinator owns consistency, publication and recovery.
- **Coverage:** identities, facts, relationships, knowledge, intentions, activity and process continuations, the clock, pending scheduled work, reservations, fidelity ownership and relevant random state. Indices, caches, presentation and executors are rebuilt. `engine/` has no random source, world streaming or statistical fidelity today, so those add no state here.
- Immutable definitions, produced initial world and mutable save state are separate. Saves reference compatible content. Deletions are preserved.
- Round trips within the same supported build. Incompatible saves are rejected safely. No legacy saves, cross-version support, migration framework or event sourcing.
- Activities resume from persisted position, waits, claims and cleanup duties, never from .NET async state ([activity execution](../research/technical-architecture-discussions.md#agreed-activity-execution--2026-12-25)).
- **Recovery loss:** losing a few seconds after a crash is acceptable, inconsistent recovery is not ([residency and persistence, 2026-12-24](../research/simulation-time-and-fidelity-2026-12-20.md#agreed-world-residency-streaming-and-persistence--2026-12-24)). The loss is the lag of the stream, see [Streaming and recovery points](#streaming-and-recovery-points).
- Runtime definition IDs are not persistence identities; stable authored names are ([project guidance](../PROJECT-GUIDANCE.md)).

### Planner decisions (2027-01-01)

Taken under the pinned guide's planner scope; the owner can revise them.

- **One milestone** for explicit save, revision blocks, streaming and recovery points. They are one capability, and capture contracts shaped without blocks would be reworked in every subsystem. Build the explicit save first.
- **Compatibility follows what a save uses.** Added content keeps older saves loading, as [project guidance](../PROJECT-GUIDANCE.md) requires. See Compatibility.

## Architecture and invariants

The invariants are binding. Named techniques are recommendations unless marked otherwise.

### Placement

- A new `Engine.Persistence` project owns the coordinator of capture and load, SQLite, the file format and publication. It is the only project that references SQLite, so headless simulation keeps no native dependency.
- The capture and restore contracts live where `Engine.Simulation` stores can implement them, and each subsystem project implements its own. Restore is a dedicated controlled path into stores, not gameplay operations.

### Composition and coverage

- Composing a world (registering stores, queues, operations, periodic systems, participants) is separate from populating it. Composition creates no entities, values or requests. Load composes and restores; it never seeds the initial population, so destroyed initial objects stay destroyed. The staged decision composition creates a dispatcher entity while composing today (`DecisionMaking.cs`, `ComposeStaged`) and must move that into population.
- **Fail closed:** every registered store is either persisted or explicitly declared derived or scratch. Saving a composition with an unaccounted store is refused.
- State that lives outside stores needs its own persistence contract or moves into a store. The engine cannot detect hidden C# fields, so the contract must be documented. Known cases: the coordinator clock and periodic schedules, activity reason texts, and the example's decision-maker, zombie and stocking lists. This list comes from reading code and may be incomplete.

### Identities

The rule: a load gives every entity and request a new runtime identity, and every saved reference points to the new one.

- A reference is saved as a label local to the save. The label may be built from the entity's slot and generation, so that it stays the same while the session runs and unchanged blocks remain valid. It is only a name; load never restores it as an ID. Request handles work the same way.
- References to destroyed entities stay dead after load, and two different ones stay different, because a relationship with a historical endpoint can use them as keys.
- Load rejects a label that the save does not declare.
- **Process-local numbers are translated, never copied.** `EntityId` and `RequestHandle` carry a process-wide world number, `DefinitionId<T>` carries a process-wide catalog number, and activity reason codes are interned at run time. Definitions are saved by catalog name and stable definition name. Audit every stored value type for further such numbers, including entity slots held in plain integers. `TerrainContextId` is a confirmed case: it carries a process-wide content number.
- How values are written is [proposal 2](#2-value-encoding).
- Observation is not saved. Subscriptions, retained records, commit ids, stream revisions and relationship incarnations restart in a loaded world, and observers subscribe again. No stored value was found to refer to them; the audit confirms it.

### Technical proposals

Planner proposals from reading the code at `3d5dd97`; nothing was built in the engine. They say how the rules in this section are met. **The owner has not accepted them yet.**

#### 1. Blocks and change tracking

**Recommendation: one changed flag per block, set where the engine already counts revisions.**

- A block is a fixed range of a store's keys: entity slot for components and sequences, pair slot for relationships, request slot for queues, cell for dense stores. The entity table gets blocks of entity slots as well.
- Keys per block is a power of two, chosen from the row size for about 16 KB of raw data: 32 movers of about 400 bytes, or 512 bodies of 24 bytes. The number is stored in the file. Sequences vary in length and use a fixed 32 owners.
- Every committed change already passes one of seven places that raise a per-key revision: `Store<T>.Write`, `Journal<T>.ApplyDeferred` and `Publish`, the `Publish` of the relationship, sequence and request journals, and `RequestQueue.Retire`. Each also sets the flag of block `key / keysPerBlock`. Entity creation and destruction set theirs where `Frame.Commit` calls `PublishEntities`.
- The flag is a whole byte, not a bit. Partitioned passes write different keys of one block in parallel: two threads storing the same byte value is harmless, while setting bits would lose updates.
- The flag array grows with the store's other arrays, under the structure claim. Setting a flag allocates nothing. Rolled back scopes never reach these places.

| Alternative | Why not |
|---|---|
| Compare the existing per-key revisions with the last streamed ones | No new write, but finding the changes scans every key of every store. |
| Subscribe to observation | It builds records only for observed fields, and the December design keeps the two apart. |
| Flag every key | Smaller captures, but a much longer list to walk and many small rows. |

Cost: one changed row writes its whole block. In the larger assumed world, 7,000 movers that all move are about 220 blocks or 2.8 MB for each pass.

#### 2. Value encoding

**Recommendation: fixed-width binary, field by field, driven by the engine's own `ValueSchema<T>`.**

- Capture copies the rows of a block as they are in memory. Encoding runs in the background, so the pause is a memory copy.
- Each field is written little-endian at its declared width, in schema order and without padding. A block starts with its row count; each row has its key, the owner or pair where there is one, and the value. Requests also carry their place among requests that are due together.
- **Numbers are written unchanged and translated only on load.** An entity is its slot and generation, a definition its position in its catalog. World and catalog numbers are dropped. The file keeps the name lists those positions refer to, so a saved position becomes a name and then the position in the new build. Streaming needs no lookups.
- `ValueSchema<T>` knows `EntityId` and `RequestHandle` as types, but today splits `DefinitionId<T>` and `TerrainContextId` into plain numbers. Both become recognised types there, for persistence only, so that observation keeps its fields.
- A plain `int` that means a position, such as `Mover.Policy` or an activity's reason, cannot be recognised. Its subsystem declares the field and the name list it refers to.

| Alternative | Why not |
|---|---|
| Source-generated serialization, preferred in December | It would work: [`UnsafeAccessor`](https://learn.microsoft.com/dotnet/api/system.runtime.compilerservices.unsafeaccessorattribute) reaches private fields, also of structs and generic types. But it adds a second description of every stored type beside `ValueSchema<T>`, and the two must agree. Stores of generic types, such as `Stack<TDefinition, TState>`, get their final type only where a game uses them, so the generator would have to run in every game project and find them there. |
| MessagePack or JSON | Field tags or names in every row, and they still need the same translation. |
| Writing the raw memory | Fastest, but contains padding and depends on the compiler's layout. |

**This departs from the December preference, and the owner can veto it.** December also named dense binary encodings as a candidate. What generation would gain:

- **Startup:** the schema reflects once for each stored type. Registering a store already does that today, so persistence reuses the result. The cost is not measured.
- **NativeAOT:** it has [no runtime code generation](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#limitations-of-native-aot-deployment), and `ValueSchema<T>` uses `DynamicMethod`. Generating only the serializer would not change that, because every store needs the schema. If NativeAOT becomes a goal, the schema itself should be generated, and the encoding would follow without a change to the file.

#### 3. File schema and manifest

**Recommendation: one row per block version, and a single number as the manifest.**

```sql
CREATE TABLE meta  (key TEXT PRIMARY KEY, value);  -- format, point, clock, build, world content hash
CREATE TABLE name  (list TEXT, position INTEGER, name TEXT, PRIMARY KEY (list, position));
CREATE TABLE store (id INTEGER PRIMARY KEY, name TEXT UNIQUE, kind TEXT, keys_per_block INTEGER, layout TEXT);
CREATE TABLE block (store INTEGER, block INTEGER, point INTEGER, data BLOB, PRIMARY KEY (store, block, point));
CREATE TABLE section (name TEXT, point INTEGER, data BLOB, PRIMARY KEY (name, point));  -- state outside stores
```

- `meta.point` names the last consistent point, P. Streamed blocks are written as point P+1 and are therefore pending.
- Closing a pass writes the remaining blocks and the sections as P+1 and sets `meta.point` to P+1, in one transaction. That one number is the manifest.
- Load takes, for each block, the highest version not above `meta.point`. Pending rows are above it and are ignored.
- A block whose rows are all gone is written empty, so a deletion replaces the older version.
- After closing, versions replaced by a newer one at or below P+1 are deleted.
- `store.layout` lists field names, types and enum members as text, so a rejected load can name the difference. Members added to an enum are accepted.
- `block` keeps SQLite's normal row ids: [SQLite advises](https://www.sqlite.org/withoutrowid.html) against `WITHOUT ROWID` for large rows.

| Alternative | Why not |
|---|---|
| A manifest row for each block | Rewrites thousands of rows at every point to say what one number says. |
| A table for each store with real columns | Readable with SQL, but it is the relational model the December design excludes, and its schema changes with every type. |
| Two files used in turn | Each needs its own change tracking, and every block is written twice. |

#### 4. Identity translation

**Recommendation: allocate all new identities first, then fill in the values.**

- The entity table is saved with each slot's live generation and the highest generation ever issued. The request queues are saved the same way.
- Load first creates one entity for each saved live entity and reserves one request for each pending one, and keeps two maps from saved to new identities. Only then does it write values, so any value can refer to any identity, in any order.
- A saved reference whose generation was issued but is no longer live is a **dead reference**. Load issues a new identity for it, retires it at once and remembers it, so it stays dead and different from every other. A generation that was never issued means a damaged file and is rejected.
- Requests enter their queue in their saved order, which gives them new sequence numbers in the same order.

What the audit of the stored engine types found:

| Stored value | Treatment |
|---|---|
| `EntityId`, `RequestHandle`, also inside `DepotId`, `ActivityWaiter`, `ClaimToken` and similar | New identity. |
| `DefinitionId<T>` | By catalog and definition name. |
| `PhysicalDefinitionId`, `SpatialBody.State`, `ActorInteraction.PassiveRole` | Plain numbers; by name from the physical catalog. |
| `Mover.Policy`, `Mover.Locomotion`, `NavDestination.Value` for an area | Plain numbers; by name. |
| `MovementOwner.Group`, `PlanHeader.Group`, `ActivityRoot.Activity`, groups and activity in `PendingActivation` | Plain numbers; by name of the group or activity. |
| `ActivityRoot.Reason` and `Blocker` | By reason text, interned again. |
| Node and branch numbers of activities | Unchanged; valid because the graph shape must match. |
| `TerrainContextId`, `NavigationBody.Contexts`, `Mover.Connection` | Position unchanged, because the produced world must be identical; only the process-wide owner is renewed. |
| `Mover.Route`, `MovementProgress.Basis` | Reset. |
| `ClaimToken.Domain` | Unchanged; it is a hash of the domain's name. |
| Bits and numbers a game defines, such as `Item.Categories`, `ClaimOwner.Key` or `Zombie.Index` | Unchanged. Changing their meaning is a changed rule, which is not detected. |
| `PlaceGood.Good` in the examples | A catalog position in a plain number; the example declares it or stores a `DefinitionId`. |

| Alternative | Why not |
|---|---|
| Translate while reading, in dependency order | References run both ways: components hold request handles and requests hold entities. |
| Turn dead references into "none" | Two historical relationships could then collapse into one. |

**Main risk:** a plain number nobody declared loads without an error and points at the wrong thing. The tests therefore load into a build in which every catalog and name list is in a different order.

#### 5. Compatibility check

**Recommendation: check what is used at the moment it is translated.**

- Before any value is read: file format, hash of the produced world, and the options a game declares as meaning-changing must be equal.
- For each store that has rows: the store must exist, and its saved field list must equal the current one. A store without rows may be missing.
- A name is looked up only when a value refers to it. An unused definition may therefore have been removed, and no list of used names has to be kept while the game runs.
- Each activity that is in progress is compared by its graph shape.
- The load collects every difference it finds before it gives up and reports them together.

| Alternative | Why not |
|---|---|
| One hash over the whole composition | Every added item would reject every older save, which project guidance rules out. |
| A version number raised by hand | Forgetting it loads a wrong save. |

#### 6. Load order and rebuilding

**Recommendation: restore as one setup commit, so that the engine's own commit checks the result.**

1. Open the file read-only, run SQLite's integrity check and the checks of proposal 5.
2. Let the game compose a new world without populating it. Nobody observes it yet.
3. Set the clock and the periodic schedules. A periodic system that the save does not know becomes due at its first regular instant after the loaded time.
4. Allocate identities, then write all values and requests inside one exclusive scope, like `Setup` today, through restore entry points that only the persistence contract can reach. They skip gameplay rules, for example the one that a historical endpoint must be alive when it is added.
5. Commit. `Journal.Prepare` then checks every invariant, and publishing builds the spatial index and tells navigation about structural bodies, exactly as for ordinary changes. Navigation detail is built on demand anyway.
6. Each subsystem checks what no single store can, for example that claim counts match claims and that every outstanding wakeup exists. Then the world is handed over.

If any step fails, the new world is dropped.

| Alternative | Why not |
|---|---|
| Write straight into the arrays and rebuild indexes separately | Less memory, but a second way to build every index and check every invariant, which can drift from the first. |
| Replay gameplay operations | Runs rules and side effects again. |

**Cost:** during a load, the undo record of the commit holds about one more copy of the component data.

#### 7. Game state and world setup

**Recommendation: state belongs in stores; what is left is either derived or a named section.**

- A composition becomes two steps: compose, which registers everything and creates nothing, and populate, which only a new game calls. `PerceptionWorld` populates in its constructor and `ComposeStaged` creates a dispatcher entity; both move to the second step.
- The example lists of decision-makers, zombies, clones, survivors and facilities repeat what stores already hold, so they are rebuilt from the stores and not saved. Single entities such as the settlement or the dispatcher need a store of their own or a section.
- A section is a named block of bytes with a capture and a restore function, for the few values that do not fit a store, such as the activity reasons. It is captured at closing and can translate identities with the same maps.
- A store is declared derived or scratch at registration. A scratch queue, such as the staged decision queues that carry pipeline tickets, must be empty at capture; otherwise the save is refused.

| Alternative | Why not |
|---|---|
| Games serialize their own object as they like | Hides state from the coverage check and from translation. |
| Populate, load over it and delete the rest | Initial objects that were destroyed would return, and removal rules would run. |

#### Left to the implementer

Each of these can change later without touching the contract or saved games: the default stream budget, tuning the block size, buffer pooling, SQLite settings and statements, how long a failed rename is retried, and the test fixtures and measurement harness. Navigation after load is settled under [Load](#load).

### Consistent boundary

- Every capture, of one streamed block or of a consistent point, is a coordinator host operation at a settled instant: no execution running, no unacknowledged fault, and nothing due at or before the current time. Otherwise it is refused with a reason, and the host advances first. The rule is what is still due, not the advance status: a budget-limited call that stopped between instants is settled.
- At a settled instant no wave position, dispatched request or handoff slot needs saving. Handoff and observation buffers are scratch. Background computation held by the host outside stores is not saved; the state that caused it must let it be asked again.
- Persistence is offered for coordinated worlds.
- The host drives the stream between advances and sets its budget, the amount captured per call. There is no snapshot timer, and the coordinator gets no wall clock.

### Load

- Load builds a new inactive world, validates format, compatibility and integrity, restores all stores, then restores continuations, rebuilds derived structures and checks invariants. Only then can the world be used.
- Restoring replays no command, runs no gameplay operation, removal hook or reroll, and reports no gameplay mutations to observers.
- A failed load leaves no usable world and touches neither the running world nor the files.
- Navigation routes are recalculated. A saved route serial or leg index must never be applied to a newly calculated route. Two stored values hold that serial, `Mover.Route` and `MovementProgress.Basis`; a restarted route counter could collide with either, so both are reset on load.

### Compatibility

[Project guidance](../PROJECT-GUIDANCE.md) requires that stable authored identities support additive content across saves. The December design requires round trips within the same supported build and safe rejection, and excludes arbitrary cross-version support. Both hold: same-build round trips are guaranteed, a later build that only adds content also loads, and there is no migration of anything else. Items are authored in C#, so the build identity is recorded for diagnostics and is not a reason to reject.

A save depends only on what it uses, by name:

- definitions, by catalog name and stable definition name;
- stores, queues, periodic systems, activity groups, movement policies and locomotions, by unique stable name. Saved positions in such lists (`Mover.Policy`, `Mover.Locomotion`, `PlanHeader.Group`, the area index in `NavDestination.Value`, catalog positions such as `PlaceGood.Good`) are translated through those names;
- the stored layout of each persisted value type;
- the graph shape of each activity that has saved progress, because progress is saved as node positions;
- the content hash of the produced world, and the game-declared options that change what saved values mean.

Added definitions load; stores and systems that the save does not know start empty, and an added periodic system is next due after the loaded time. A missing or renamed entry that the save uses, a changed layout or activity shape, or a changed produced world rejects the load and names the difference.

**Accepted consequence:** a changed rule or value with the same name and layout is not detected. The old save loads and continues under the new rules. Load still checks invariants, so a change that breaks one rejects the save.

### Working file and publication

A save must never be lost to a failed or interrupted write.

- Changed blocks are streamed into a working file while the game runs. An explicit save captures what is still missing and publishes.
- A failed or interrupted save or stream leaves the previous valid one loadable.
- A SQLite transaction alone is not enough for durable publication; journal and write-ahead files are handled explicitly.
- Explicit saves and recovery points are separate, and a late background write never supersedes a newer one.

**Owner decision (2027-01-01): copy and swap.** The steps and rules below are the planner's elaboration of it.

1. **Capture the rest.** At a settled instant, every block still changed since it was last streamed, its deletions and the non-store state are copied into detached memory. The simulation pauses only for this step.
2. **Commit a consistent point.** In the background, one SQLite transaction writes them and advances the file's consistent point. This is the same step that ends a stream pass, see [Streaming and recovery points](#streaming-and-recovery-points).
3. **Publish.** SQLite copies the working file to a temporary file beside the save. That copy is closed without journal files, flushed, reopened and checked, then renamed over the previous save. Until the rename, the previous save is untouched.

Rules that follow:

- "Saved" is reported after the rename, not after capture. Exit waits for it. A failure is reported and the previous save stays.
- One write runs at a time. Streaming waits between the commit of an explicit save and the end of its copy, while the simulation continues.
- A consistent point is committed only after every streamed block it relies on has been written. If a write fails, its blocks are dirty again and the point is not committed.
- Loading assigns new runtime identities, so labels change and every block is dirty after a load. The stream writes them progressively; until the first consistent point, a crash goes back to the loaded save.
- Each session uses its own working file. One left by a crash is kept until the new session has committed its first consistent point and the host has accepted or declined recovery.
- On Windows, do not use `ReplaceFile` without a backup name: its [documented error 1176](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew#return-value) leaves no file under the save's name. Prefer a same-directory `MoveFileEx` with replace and write-through, and prove it with the failure tests below.
- On Windows the rename fails while another program holds the save open. Retry for a bounded time, then report the failure; the previous save stays and the working file still holds the instant.

| Alternative | Why not |
|---|---|
| Update the published save in place, in one transaction | Least disk work, but the only good copy is the file being written, and each save slot needs its own change tracking. |
| Close the working file and rename it into place | No copy, but streaming must first rebuild a complete working file. |

Cost: an explicit save rewrites the whole file in the background and briefly needs room for a second copy.

**Expected size (estimate, not a measurement).** Summing the fields of the stored types at `3d5dd97` gives about 1.7 kB per active character without items and knowledge, 140 B per individual item, 46 B per known fact and 500 B per zombie. File overhead is not included.

| Assumed world | Raw state |
|---|---|
| 500 characters with 100 known facts each, 1,000 zombies, 15,000 items, 10,000 stock rows | about 6 MB |
| 2,000 characters with 200 known facts each, 5,000 zombies, 70,000 items, 50,000 stock rows | about 35 MB |

The populations are planning assumptions. Knowledge and items dominate, and a large per-cell field would add to this: one million cells at 4 bytes is 4 MB.

### Streaming and recovery points

- Stores define persistence blocks. Dirtiness is tracked at the commit boundary for every change, including additions, removals and deletions, whether or not anything observes.
- Dirty tracking keeps warmed unobserved writes allocation free ([performance policy](../greenfield/performance.md)).
- **Streaming.** Between advances, a budgeted number of changed blocks is copied into detached memory and marked as streamed; serializing and writing run in the background. A streamed block that changes again, or whose write fails, is dirty again. Streamed blocks come from different instants, as the December design allows.
- **Streamed blocks are pending.** The working file keeps them beside the blocks of the last consistent point and never overwrites those. One number in the file names that point, see [proposal 3](#3-file-schema-and-manifest). A crash in the middle of a stream therefore loads the last consistent point and ignores pending blocks.
- **Closing a pass.** A pass ends when every block that was dirty at its start has been streamed. At the next settled instant, only the blocks still dirty and the non-store state are captured, and one transaction commits them and advances the point. Replaced versions are then removed.
- **Why this is consistent:** a block that is not dirty has not changed since it was streamed, so its streamed content is also its content at the closing instant. All other blocks are captured at that instant.
- **Cost:** the closing capture follows what changed during the pass, not the world size. Blocks that change all the time, such as those of moving actors, are in every closing capture, so the stream may leave them for it. No pass starts while nothing has changed.
- **Loss after a crash** is the time since the last consistent point: at most the running pass, its closing commit and what followed. The budget controls it. The coordinator reports that lag in simulation time and the amount still pending, so a game can hold it to a few seconds.
- An explicit save does not depend on the stream to be correct. It uses whatever was streamed and captures the rest, even if nothing was streamed.

| Alternative | Why not |
|---|---|
| Capture all changes on a fixed timer | The whole change set is copied at once, and the stream exists to avoid that. |
| Freeze an instant and keep the old content of blocks that change before they are written | No closing capture, but every write must check for it, and the December design rules out general copy-on-write. |

## Scope and exclusions

**In scope:** all authoritative engine state (simulation core, spatial bodies, needs, activities, inventory and items, claims, knowledge and perception, plans, movement), game-registered state, explicit save, load with validation, revision blocks, streaming with recovery points, and the example compositions needed to prove them.

**Not in scope:** legacy persistence or formats, cross-version migration, event sourcing, world streaming, statistical fidelity, save UI and slot management beyond the publication rules above, compression or encryption, several processes writing one slot, Linux and NativeAOT qualification, and the order-dependent behaviour below.

## Acceptance and material obligations

- **AC-01:** Composition is separable from population, every registered store is accounted for, and saving an unaccounted store or loading into a populated world is refused.
- **AC-02:** Entities and component, sequence, relationship and dense stores round-trip with new runtime identities, every reference and process-local number translated, and dead references still dead.
- **AC-03:** Clock, periodic schedules and request queues round-trip, including order among due requests, and capture is refused outside a settled instant.
- **AC-04:** Needs, activities (including waits, pending activations, cleanup duties and reason texts), inventory and items, claims, knowledge and coalesced requests continue correctly after load.
- **AC-05:** Plans and movement continue after load; routes and other navigation structures are rebuilt and no saved route position is applied to a new route.
- **AC-06:** Games register their own persisted state through the same contract, and the example's state outside stores survives a load.
- **AC-07:** Load activates only a fully validated world, without gameplay side effects, and a failure leaves running world and files untouched.
- **AC-08:** Incompatible, corrupt or truncated saves are rejected with a reason that names the difference.
- **AC-09:** Explicit save publishes under the rules above; after a failure, a process kill at any step, or a save file held open by another program, the previous valid save still loads and the failure is reported.
- **AC-10:** Block-wise dirty tracking streams only changed blocks; a consistent point built from streamed blocks and a closing capture loads to the same state as a full capture of that instant; dirty tracking adds no warmed allocation.
- **AC-11:** Changed state is streamed while the simulation runs, without waiting for disk I/O and without a snapshot timer. A crash at any moment, including in the middle of a pass, recovers the last consistent point; pending blocks are never loaded, an older point never supersedes a newer one, and the lag is reported.
- **AC-12:** On a representative settlement, file size per store, bytes streamed and bytes captured at closing, managed allocations and retained memory are reported. One host call captures no more than its budget, except when it closes a pass or saves explicitly. Closing bytes follow the blocks still dirty and not the world size, and repeated passes do not grow retained memory or leave replaced versions behind. No timing is an acceptance criterion.
- **AC-13:** A save made before content was added still loads; removing or renaming something it uses, or changing a stored layout, rejects it.
- **DOC-01:** An operative `docs/greenfield/persistence.md`, plus the affected statements in the simulation, temporal, activity, navigation and engineering documents and the exact commands.

## Execution obligation ledger

**Ledger:** [`.execution/M073.md`](../../.execution/M073.md).

## Validation

Integration tests on real stores and real SQLite files, each run with its own temporary directory.

- **Identity after load:** compare every persisted store between the saved and loaded world, matching entities through the load's old-to-new mapping and reading through the public store interface and not through the codec under test. The loaded world is created after other worlds, catalogs and reason codes, and hands out entity numbers that differ from the saved ones, so that untranslated numbers fail.
- **Additive content:** save, add a definition and an activity to the composition, load and continue; then remove or rename a used definition and expect rejection. Add the definition so that existing catalog positions shift.
- **Fresh process:** at least one integrated settlement scenario saves in one process and loads and continues in another.
- **Continue after load**, one per subsystem in AC-04 to AC-06, saved mid-flight: for example a suspended activity holding a claim, a mover part way along a route, a deferred plan activation, a scheduled and a coalesced request. Assert completion and conservation (nothing lost, duplicated or left reserved), not equality with an uninterrupted run.
- **Negative cases:** dead entity and request references stay dead and distinct; an undeclared label is rejected; destroyed initial objects stay gone; save with an unaccounted store, mid-instant or while faulted is refused; each kind of mismatch and damage is rejected.
- **Publication failures (on Windows):** inject a failure at every publication step, kill the process during a write, and hold the save open from a second handle during the rename; the previous valid save must load each time.
- **Dirty tracking and streaming:** mutate between the calls of one pass, including removals, entity destruction and changes to blocks already streamed. The closed point loads to the same state as a full capture of the closing instant.
- **Crash during a pass:** kill the process with pending blocks written but the point not advanced; the previous consistent point loads exactly.
- **Independence from disk:** block the writer, show that the simulation still advances and mutates, then release it; the next consistent point equals the state at its closing instant. This needs no timing.
- Existing allocation tests still pass, including with dirty tracking active.

**Execution and verification feasibility:**

| Item | Status |
|---|---|
| Windows 11 with .NET SDK 10.0.404, `dotnet build` and `test` from `engine/` | Documented in earlier execution ledgers; the executor is assumed to be the same setup. |
| Microsoft.Data.Sqlite for net10.0 from nuget.org | Checked on the [package page](https://www.nuget.org/packages/Microsoft.Data.Sqlite) on 2027-01-01 (11.0.1 lists a net10.0 group). Pin a stable version centrally. Restore not tried. |
| Native SQLite loads on win-x64 | Assumed. Preflight: open, write and reopen one file. |
| A test can start a second process | Assumed; the examples project is already an executable. |
| A settled instant is reachable for every current pipeline | Assumed from reading the coordinator. Confirm with the staged decision composition. |

Nothing was built or run during planning. Engine statements come from reading code at `3d5dd97`.

**Important risks:** state that is never saved and only shows up later (continue-after-load tests); a process-local number inside a plain integer (fresh-process test and the audit); a restore path that quietly skips invariants or derived structures; dirty tracking that misses a write path, especially deferred bulk writes and removals (full-capture comparison). Power loss cannot be tested here; keeping the previous valid save is the mitigation.

**Deferred to release:** power-loss behaviour, save sizes of real games, and platforms other than Windows.

## Documentation and other obligations

`docs/greenfield/persistence.md` states what is guaranteed, how a game declares its state, the file and publication rules, refusal reasons, commands, measured limits and the limits of the guarantees.

## Follow-up outside this milestone: order-dependent behaviour

Found by reading code at `3d5dd97`; not reproduced by tests, and the search may be incomplete. Worth changing for gameplay or clarity, none scheduled.

| Today | Possible change |
|---|---|
| A decision takes the first 8 known places in link order, which also breaks ties between equal plans (`DecisionGather.cs`). | Take the 8 nearest, ties by ID. |
| "Nearest facility" breaks equal distances by link order (`PerceptionWorld.cs`). | Break ties by ID. |
| "Known sacks" takes the first settlement with an answer (`FarmHomestead.cs`). | Take the latest observation. |
| Reused entity IDs depend on destruction order (and a load assigns new ones), and movement breaks ties by ID. | Reuse the lowest free slot. |
| Turning stock into items creates them in link order (`ItemKind.cs`). | Go in item definition order. |
| The example's decision-makers are a list outside the stores, in creation order (`DecisionWorld.cs`). | Read them from the store in ID order. |

The members of that last list are state a load must restore, whatever their order.
