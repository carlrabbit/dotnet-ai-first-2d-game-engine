# Persistence

Operative contract for saving and loading in `engine/`, delivered by [M073](../milestones/MILESTONE-073-persistence-save-and-restore.md). Code: `src/Engine.Persistence`, with the declarations, dirty flags, record capture and pause in `src/Engine.Simulation` (`Saving.cs`, `Persisting.cs`, `Entities.cs`, `Coordinator.cs`). It extends the [simulation core](simulation.md) and [temporal execution](temporal-execution.md).

## What is guaranteed

- **A point is one settled instant, copied at once.** A load never shows a mixture of two instants.
- **Declared authoritative state is identical after a load**, modulo identity translation and documented resets; running work can resume. The future need not be exactly the same: routes, search workspaces, caches and statistics start empty, and a round-robin may begin with another actor.
- **Ordinary play never waits for the disk.** Ordinary capture copies changed records in memory at a settled boundary; an initial baseline copies all records. A stalled or broken disk does not prevent normal advancement and may increase recovery lag or leave recovery unavailable.
- **A named save is replaced only by a checked copy.** A failure or a kill at any step leaves the previous save or the complete new one.
- **A process crash recovers the last committed point:** the host reports lag relative to its last acknowledged point; an unacknowledged committed point may be newer. Before the first point nothing is recoverable.

Not provided: migrations between builds, saves of the earlier unaccepted format or of the old engine, world streaming, save menus or slots, compression, encryption. Only Windows x64 is qualified. Power loss is not tested; the flush before the swap and the kept previous save are the protection.

## How a game declares its state

A game implements `IPersistentGame`: its `Clock`, `Declare` and `AfterLoad`. **Composing must create no entity**; a new game populates in a separate step.

```csharp
public void Declare(SaveDeclaration save)
{
    save.Definitions("goods", Catalog);            // ids of definitions are saved by name
    save.Facts("definitions.goods", UnitMassText);  // a value the saved state was calculated from
    save.Names("colours", ColourNames);             // a number field names an entry of a list
    save.Saved(Holdings);
    save.Reference(Holdings, "Colour", "colours");
    save.Scratch(Handoff);                          // must be empty at every consistent point
    save.Map("rules", RulesHash);                   // content that must be exactly the same
    save.Check(FindInconsistencies);                // what one store alone cannot show
    Movement.Declare(save);                         // each subsystem declares its own stores
}
```

| Member | Meaning |
|---|---|
| `Saved(store, saveName?)` | Changed records are written with the next point, and restored. |
| `Scratch(store)` | Not written. A row in it at a settled instant stops the point (`store.scratch`). |
| `Names(list, names, first, none)` | Position `i` has the number `first + i`. The list is read at each capture, so it may grow; entries already written do not change. |
| `Reference<T>(field, list)`, `Reference(store, field, list)` | The field is translated by name on load. |
| `Translate<T>(…)` | Translates a whole stored type when one field is not enough. |
| `Facts(list, fact)` | A text per number. A changed text rejects a save that uses the number. |
| `Map(name, sha256)` | An exact dependency the game requires: a save without the same hash is rejected. Nothing declares one by itself. |
| `AfterLoad(store, reset)` | Rewrites each loaded value, for state that is calculated again. |
| `Check(findings)` | Runs after a load with read access; every returned text rejects it. |

`EntityId` and `RequestHandle` are always translated. A stored type that holds a value marked `ISaveTranslated` without a declared translation counts as undeclared. A type can state a fixed name with `[SaveName]`, so that it can be renamed; no saved name contains an assembly version. A game has one catalog of each definition type that it saves. Periodic systems have unique names.

`AfterLoad(context)` refills plain C# lists from the stores, in the order the stores give. The context can only read and the coordinator is held.

**The engine cannot see state that a game keeps in an ordinary C# field.** Such state is lost unless the game keeps it in a store or can rebuild it in `AfterLoad`.

## Calls

```csharp
MyGame game;
SavedFile? recovery = SavedFile.FindRecovery(options.RecoveryDirectory).FirstOrDefault();
if (recovery is { Problem: null } && AskPlayer(recovery.Instant, recovery.Written))
{
    var loaded = SavedGame.Load(recovery.Path, () => MyGame.Compose(recovery.Settings));
    game = loaded.Game ?? throw new InvalidOperationException(loaded.Issues[0].Message);
}
else
{
    recovery?.Delete();                    // declined
    recovery = null;
    game = MyGame.Compose(settings);
    game.Populate();                       // only a new game creates its start world
}

var session = PersistenceSession.Attach(game, options, replaces: recovery);
SaveTicket? saving = null;

while (running)                            // once per frame
{
    game.Clock.AdvanceBy(step);            // AdvanceStatus.Held only while a save waits to copy
    if (savePressed && saving is null) saving = session.Save(savePath);
    var status = session.Pump();
    if (saving is { State: not SaveState.Pending }) { Show(saving); saving = null; }
}

session.Finish(session.Save(savePath), TimeSpan.FromSeconds(30));
session.End();
session.Dispose();
```

To load while a game runs, load first, and only when `Game` is not null end the old session and attach a new one. `HostTests` runs this flow on `DecisionWorld` with the public members only.

| Call | Meaning |
|---|---|
| `Attach(game, options, replaces?)` | Validates the declarations, creates the recovery file and starts tracking changes. Refuses with every issue and leaves the world unchanged. Works before or after the first advance. |
| `Pump()` | Takes the writer's outcome and, when a capture is due, copies and hands over. Never waits for the writer. Returns the status. |
| `Save(path)` | Returns a ticket for a named save of this instant, or of the next settled one. |
| `Finish(ticket, timeout)` | Pumps until the ticket is done. False when the time is up, or at once while the instant is not settled; the save stays pending. |
| `End()` | The orderly end: removes the recovery file. |
| `Dispose()` | Alone it keeps the recovery file, so an exception through a `using` block does not delete it. |

`End` and `Dispose` can be called twice. They end the pause, release the world, wait for the write in progress and fail an unfinished save with `save.cancelled`. A save already renamed is `Saved`. A file operation that the system never returns from cannot be interrupted.

**Options.** `RecoveryDirectory` and `Build` are required. `Build` is shown to people and never compared. `Settings` is the game's own text with whatever decides which stores exist, such as a number of lanes; read it with `SavedFile.Inspect` before composing. `CaptureInterval` is the least real time from a committed point to the next capture (default 1 s).

**Threads.** The session's members are host calls that take the coordinator's lock; they cannot be called from inside an operation. There are no events. A `SaveTicket` can be read from any thread. `SavedGame.Load`, `Inspect`, `FindRecovery` and `Delete` touch no running world. While a session is attached no store can be registered (`store.attached`), and a world has at most one session.

### Changes and capture

While a session is attached every saved store and the entity table keep one byte flag for each logical key: a component row, a dense cell, a whole sequence, a relationship, a request slot, an entity slot. Flags are set where writes are published, by sequence `Reserve`, by a rollback that restores a sequence and by a rolled back entity creation, which still uses up its generation. Writing a key again adds nothing. Without a session the cost is one null check.

A capture happens when the writer is free, `CaptureInterval` has passed since the last commit (the first point and an explicit save do not wait), the instant is settled and something differs: a flag, the clock, a periodic schedule or a new name. Under one boundary it copies every flagged record and the metadata into 64 KiB segments, then clears the flags, then lets the writer see it. There is no partial capture. A state that has not changed is not written.

The writer owns the capture and never reads the world. It encodes each record and writes all of them with the metadata in **one transaction**. Until it reports, no second capture is made; changes keep accumulating in the flags. A failed write hands the captured keys back to the flags, beside what changed meanwhile, and waits 1 s, doubling to 30 s. A failed capture keeps its flags (`capture.failed`). When `COMMIT` itself fails, the file is asked which point it holds before anything else is written. One attempt reads it, reopening the file once if the read fails. While the point cannot be read, `Issue` is `file.unresolved`, the writer is `Retrying` and attempts are 1 s apart, doubling to 30 s. The capture and its keys stay with the writer: nothing is written or captured, and the game goes on. Once the file can be read, the prior point means the keys go back to the flags and the selected point means the capture is acknowledged. A save that is waiting keeps its pause. `End` and `Dispose` do not wait for the next attempt, fail an unfinished save and keep or delete the recovery file as always; the file then holds one of the two points.

### Saving

- `Save` fixes its instant at once when the instant is settled, otherwise at the next settled `Pump`. From then until that instant is copied **the coordinator is held**: `AdvanceTo` returns `Held`, and `Setup`, writing `Execute`, `Run`, `Schedule`, `Cancel`, `Reschedule` and `Acknowledge` fail with `time.held`; reading works. With a free writer the copy is made inside `Save`. Behind a write in progress the pause lasts until that write ends.
- If nothing changed since the last commit, that point is published again without a new capture.
- After the copy the game goes on (`ticket.Captured`). No later capture is written until publication ends, so the file shows exactly the chosen instant; later changes reach the next point.
- `VACUUM INTO` writes a temporary file beside the destination, which is flushed, checked (integrity, format, point, row counts, every checksum) and renamed over it. A held destination is retried for 5 s.
- One save at a time (`save.busy`). A world with an unacknowledged fault is not saved (`save.faulted`). The directory must exist.
- Every failure before the copy ends the pause. A failure afterwards affects only the ticket.

### Recovery and file ownership

The working file is `{guid}.recovery` with SQLite's `-wal` file beside it, and `{guid}.recovery.lease`, which the session holds open without sharing for its whole life. `FindRecovery` leaves out files that are held, lists the others newest first and deletes nothing; a file it cannot read is listed with its `Problem`, and one without a committed point only with `includeIncomplete`. `Delete` refuses a held file (`file.locked`) and one that holds another session or point than was inspected (`file.changed`). To accept a recovery, load it and attach with `replaces`: the new session holds the old file and deletes it when its own first point is committed. Until then, whatever fails, it stays. Only a recovery file is replaced: it must be named `{session}.recovery` after the session it holds, in any directory, reached by a path without links. A named save, a copy under another name, a file with a second hard link or one without a readable point is refused with `file.replace` before anything is held or changed. A save cannot be published under a name containing `.recovery`; a file that someone renames to the exact recovery name by hand is taken for a recovery file.

A destination is refused with `file.path` when it could name a file twice or reach a working file: network, UNC and extended paths, alternate data streams, device names, trailing dots or spaces, short (`~1`) names, names containing `.recovery` or ending in `.lock`, `-wal`, `-shm` or `-journal`, anything inside the recovery directory, a directory, a reparse point on the file or above it, and an existing file with more than one hard link. While publishing, `{destination}.lock` is held, so that two sessions or processes do not write one destination together (`file.locked`). This guards against mistakes on local Windows drives, not against another program that changes links while a save runs.

### Status and codes

`PersistenceStatus` is cheap to read: `Point` (number of the last committed point, 0 before the first) and `Recoverable`, `Instant`, `Lag` (from `Attach` while there is no point), `SinceCommit`, `Writer` (`Idle`, `Writing`, `Publishing`, `Retrying`), `Paused`, `CapturedRecords`, `CapturedBytes` and `CaptureTime` of the last capture, `BufferBytes` and `Issue`.

| Code | Reported by | Meaning |
|---|---|---|
| `store.undeclared`, `declaration.invalid` | `Attach`, `Load` | Something is not declared, or wrongly |
| `session.attached` | `Attach` | The world already has a session |
| `store.scratch`, `id.foreign` | `Issue`, ticket | A scratch store holds a row at a settled instant; a stored id belongs to another world. Nothing is written until it is gone. |
| `capture.failed`, `file.write`, `file.unresolved` | `Issue`, ticket, `Attach` | Copying or writing failed |
| `save.busy`, `save.faulted`, `save.cancelled`, `save.check`, `save.swap` | Ticket | See above |
| `file.path`, `file.locked`, `file.changed`, `file.incomplete` | Ticket, `Attach`, `Delete`, `Problem` | See above |
| `file.replace` | `Attach` | The file given as `replaces` is not a recovery file |
| `file.missing`, `file.format`, `file.damaged` | `Load`, `Problem` | The file itself |
| `world.populated` | `Load` | `compose` created entities |
| `content.store`, `content.layout`, `content.name`, `content.fact`, `content.graph`, `content.map` | `Load` | A row of the table below |
| `state.invalid` | `Load` | An invariant, a value check or a declared check failed |

`Load` checks every checksum, length, count, key and identity before using it, returns the issues it can establish together, and throws only what `compose`, `Declare` or `AfterLoad` throws. Damage that makes further reading unsafe ends the report early. A failed load changes neither the running world nor any file. It reads the file in one transaction, record by record, without holding an encoded copy of the world.

A checksum shows that a record is as written, not that a running world could hold it, so a load also refuses:

- a request due at or before the saved instant (`state.invalid`), as a point is a settled instant, and two pending requests of one queue with one insertion number (`file.damaged`);
- an enum value its type does not define (`state.invalid`). Zero is always accepted, a `[Flags]` type takes any combination of its members, a type without members is a plain number, and a field declared as naming a list entry is checked by that list. A game that keeps other values in an enum marks it `[Flags]` or stores a number.

## Compatibility

A save depends only on what it uses, checked by name.

| Change in the game | Old save |
|---|---|
| Added definition, store, system, activity, context, connection or enum member | Loads. New stores start empty, also for existing entities. A new periodic system first runs at its next regular instant. |
| Removed or renamed thing that the save does not use | Loads |
| Removed or renamed thing that the save uses, including a terrain context or connection and the last activity an actor ran | Rejected |
| Reordered definitions, groups, areas, contexts or connections | Loads; numbers are translated by name |
| Changed terrain, obstacle or navigation geometry | Loads. Routes are found again; positions are not moved, and an actor that is now enclosed stays so. |
| Removed or renumbered enum member, or changed fields of a stored type | Rejected if the save has rows of that type |
| Changed graph of an activity | Rejected if an actor is in the middle of it, including an ending run. An ended run loads: its root is kept, its branch and slot records start with defaults. |
| Changed unit mass of an item or resource | Rejected if the save uses it and the game has a mass policy |
| Changed interval of a periodic system | Loads. The saved next instant stays. |
| Changed content declared with `Map` | Rejected |
| Any other changed value or rule under the same name | Loads and continues under the new rule, unless it breaks an invariant |

Graphs are compared by node paths, node kinds, the number of branches and the names of the slot stores. Positions are in the one planar metric convention of the engine and a context is identified by its authored name; there is no configurable origin or scale to compare.

## What is not saved

Observation history, route state of movers (`Route`, `Leg`, `Waypoint`, the local maneuver apart from `DeferredSince` and `Data`), search workspaces and caches, handoff slots, statistics, observation buffers of the examples.

A branch of a running activity that waits for a time must name its wakeup. That the request still exists is not required: after an acknowledged fault it is gone, and the world is saved as it is so that the game can recover it.

## File

SQLite, one schema for saves and recovery files; `meta.format` is 2.

| Table | Content |
|---|---|
| `meta` | `format`, `session`, `build`, `settings`, `map:{name}`, and of the last point `point`, `now`, `written` |
| `store` | Number, save name, kind and layout text: fields with types and enum members |
| `name` | The names and facts of every list |
| `record` | `(store_id, record_key, crc, payload)`: one row for each existing logical record. CRC32C covers store, key and payload. |
| `section` | The periodic schedules |

A record is a field by field encoding without padding. A component row begins with the owner's generation, a sequence with generation, capacity class and count, a request slot with generation and whether it is pending. An entity id is written as index and generation, a request handle as the number of its queue in the file, slot and generation. A removed record is deleted; no history is kept. The working file is opened with exclusive locking, write-ahead logging and `synchronous=NORMAL`.

## Memory and cost

- A capture buffer holds 16 segments (1 MiB) from `Attach` on. It grows by segments to whatever one capture needs, without copying or a fixed limit; one long sequence is one record. It keeps the largest size of the last 8 captures and returns to 1 MiB after 30 s without a capture.
- At established capacity, writes, capture, encoding and the writer thread allocate no managed memory, with a session as without. Exceptions: new names, growth, errors, the first point, explicit saves and loads. `MemoryTests` measures this in a process of its own: 100 warming and 200 kept samples of 10 operations each, for writes without and with a session and for write, capture and commit. On 2027-01-02 the measuring thread and the writer thread (1,999 captures) allocated 0 bytes in every run. The process as a whole had 0 to 5 samples of 200 with other allocations, of at most 2 KB each, also without a session; an idle control as long as the captures had 3 to 4 such samples of at most 768 bytes. These are also observed in controls and are not attributed further. The measurement cannot exclude an allocation on another thread that recurs less than about once in a hundred operations.
- SQLite uses native memory beside this (a page cache of about 2 MB per connection; more while copying a save).
- A load builds the whole state in one atomic setup and drops its undo record afterwards. While it runs it takes several times the memory it leaves behind.

Measured before C1 on 2027-01-02 on a shared Windows x64 machine (.NET 10.0.15, 8 logical processors), component of 32 bytes, medians of 40 warmed captures. **Times are diagnostic, not limits.**

| World and changed records | Host copy | Until committed | Bytes the process wrote per point |
|---|---|---|---|
| 10k, 200 adjacent | < 0.03 ms | 0.5 to 0.7 ms | 37 KB |
| 10k, 200 scattered | < 0.04 ms | about 2 ms | 0.69 MB |
| 100k, 200 scattered | 0.02 ms | about 2.5 ms | 1.0 MB |
| 100k, all | 1.1 to 2.1 ms | about 260 ms | 11.9 MB |

- The copy follows the changed records, not the world: 200 records are 8,800 bytes at 10k and at 100k, and writing them 1, 10 or 100 times changes nothing.
- The disk cost of scattered changes follows SQLite pages, not record bytes: each changed record can dirty its own page, which is written to the log and later to the file.
- A sustained 10,000 changed records of 100k per point ran at 13 points per second (about 130,000 records per second), 0.4 ms of each on the host.
- One sequence of 1,000,000 longs: 3.8 ms to copy 8 MB.
- With the writer stalled for 200 steps the host was not paused, the step with `Pump` stayed at 0.09 ms, managed memory did not grow, and catching up wrote each changed key once (1,000 records).

| World | First copy | First point | Explicit save | Load | Retained after load | Largest heap while loading | File |
|---|---|---|---|---|---|---|---|
| 10k | 0.2 ms | 41 ms | 53 ms | 122 ms | 1.2 MB | 6 MB | 0.8 MB |
| 100k | 5 ms | 0.5 s | 0.24 s | 0.3 s | 8 MB | 50 MB | 7.7 MB |
| 1M | 57 ms | 4.7 s | 2.4 s | 2.8 s | 67 MB | 296 MB | 78 MB |

**Traversal.** A capture walks the flags in key order, skipping clean keys 32 at a time. Compared with walking the dense slots of a component (which cannot see removals): for 200 changed of 1M it is 0.06 against 1.8 ms; for all changed with rows still in key order the two are equal (12 against 11 ms); for a fragmented store with everything changed key order is slower, 67 against 14 ms at 1M and 2.1 against 1.1 ms at 100k, because it reads the values out of order. Key order is used alone: the ordinary case is a small changed share, and it handles removals and every store kind the same way. A host that changes most of a fragmented store of about a million rows in every interval would feel this.

The measurement command below runs these workloads. The timing matrix, including load, was not rerun after C1 added value checks.

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
```

```powershell
dotnet test --project tests/Engine.Persistence.Tests -c Release
```

```powershell
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- persistence
```

The crash, publisher and allocation tests start copies of the test program. `Microsoft.Data.Sqlite` 10.0.16 is pinned in `Directory.Packages.props`.
