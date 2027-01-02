# Persistence

> **M073 rework pending (2027-01-02):** this document describes the original, unaccepted implementation at `4d49d034`. The [ready M073 rework](../milestones/MILESTONE-073-persistence-save-and-restore.md) supersedes conflicting mechanisms (block tracking/storage, convergence, ordinary holds, Stream budget, mandatory map hashes). Its P1–P8 contract with accepted R01–R08 readiness corrections is authoritative for assigned rework; reconcile this document to actual delivery under DOC-01. No completion or merge implied.

Operative contract for saving and loading in `engine/`, delivered by [M073](../milestones/MILESTONE-073-persistence-save-and-restore.md). Code: `src/Engine.Persistence`, with the declarations, change flags and hold in `src/Engine.Simulation` (`Saving.cs`, `Persisting.cs`, `Coordinator.cs`). It extends the [simulation core](simulation.md) and [temporal execution](temporal-execution.md).

## What is guaranteed

- **A consistent point is one settled instant.** A load never shows a mixture of two instants.
- **State is identical after a load** and all running work finishes. The future need not be exactly the same: routes, search workspaces, caches and statistics start empty, and a round-robin may begin with another actor.
- **The simulation never waits for the disk while it streams.** A slow or broken disk only grows the lag.
- **A save is replaced only by a checked copy.** A failure or a kill at any step leaves the previous save.
- **A crash loses at most the lag:** the simulated time since the last consistent point, which `StreamStatus` reports.

Not provided: migrations between builds, formats of the old engine, world streaming, save menus or slots, compression, encryption. Only Windows x64 is qualified. Power loss is not tested; the flush before the swap and the kept previous save are the protection.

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
    save.Map("walls", WallHash);                    // static geometry built in code
    save.Check(FindInconsistencies);                // what one store alone cannot show
    Movement.Declare(save);                         // each subsystem declares its own stores
}
```

| Member | Meaning |
|---|---|
| `Saved(store, saveName?)` | Written with every point and restored. |
| `Scratch(store)` | Not written. A row in it at a settled instant stops the point (`store.scratch`). |
| `Names(list, names, first, none)` | Position `i` has the number `first + i`. The list is read when a pass closes, so it may grow. |
| `Reference<T>(field, list)`, `Reference(store, field, list)` | The field is translated by name on load. |
| `Translate<T>(…)` | Translates a whole stored type when one field is not enough. |
| `Facts(list, fact)` | A text per number. A changed text rejects a save that uses the number. |
| `Map(name, sha256)` | A changed hash rejects every save. |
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
    game.Clock.AdvanceBy(step);            // AdvanceStatus.Held while a large save is copied
    if (savePressed && saving is null) saving = session.Save(savePath);
    var status = session.Stream(budget: 256 * 1024);
    if (saving is { State: not SaveState.Pending }) { Show(saving); saving = null; }
}

session.Finish(session.Save(savePath), TimeSpan.FromSeconds(30));
session.End();
session.Dispose();
```

To load while a game runs, load first, and only when `Game` is not null end the old session and attach a new one. `HostTests` runs this example on `DecisionWorld`.

**Options.** `RecoveryDirectory` and `Build` are required. `Build` is shown to people and never compared. `Settings` is the game's own text with whatever decides which stores exist, such as a number of lanes; read it with `SavedFile.Inspect` before composing. `Buffers` is the number of 64 KB copy buffers (default 64, at least 4). `PassPause` is the host time between a point and the next pass (default 1 s).

**Lifetime.** `Attach` works before or after the first advance. It refuses with every issue and leaves the world unchanged. A world has at most one session; while it has one, no store can be registered (`store.attached`). `End` deletes the recovery file; `Dispose` alone keeps it, so an exception that runs through a `using` block does not delete it. Both wait for the transaction in progress, end a hold, fail a pending save with `save.cancelled` and can be called twice.

**Threads.** `Attach`, `Stream`, `Save`, `Finish`, `End` and `Dispose` are host calls that take the coordinator's lock; they cannot be called from inside an operation. There are no events. A `SaveTicket` can be read from any thread. `SavedGame.Load`, `Inspect`, `FindRecovery` and `Delete` touch no running world.

### Streaming and the hold

`Stream(budget)` copies changed blocks into free buffers, up to the budget, and one background thread writes them beside the last point. A positive budget copies at least one block; 0 only carries on a closing copy or a pending save. A pass closes at a settled instant when what is still changed fits into the free buffers, or when another round no longer makes it smaller. The closing copy takes the blocks that are changed at that instant, limited by buffers and not by the budget. If they do not fit, **the coordinator is held**: `AdvanceTo` returns `Held`, and `Setup`, writing `Execute`, `Run`, `Schedule`, `Cancel`, `Reschedule` and `Acknowledge` fail with `time.held`; reading works. The hold ends with the last copy. A new pass starts only when something has changed and `PassPause` has passed, so a world that does not change writes nothing, and its lag grows.

### Saving

- `Save` copies within the call when the instant is settled and the rest fits. Otherwise keep calling `Stream`, or call `Finish`.
- The save shows the instant at which it was asked for, or the next settled one. `Finish` returns false at once while the instant is not settled, and false when its time is up; the save stays pending.
- `VACUUM INTO` writes `path.new`, which is flushed, checked (integrity, point, checksums) and renamed over `path`. A held target is retried for 5 s.
- One save at a time (`save.busy`). A world with an unacknowledged fault is not saved (`save.faulted`). The directory must exist.
- While the writer is retrying after a failed write, a save fails at once with `file.write`.

### Write errors

The writer keeps the buffers, waits 1 s and doubles the wait up to 30 s. `StreamStatus.Error` is set until the next success. A hold ends, a waiting save fails, and the previous point stays valid. A stored `EntityId` of another world cannot be written: the pass is thrown away (`id.foreign`) and everything is copied again. Nothing that was copied before the session noticed this is written, and a save asked for afterwards is not failed by it.

### Recovery

The working file is `{guid}.recovery` with SQLite's `-wal` file beside it. A running session keeps it locked, so `FindRecovery` does not offer it; it deletes files without a consistent point and lists newest first. A file it cannot read is listed with its `Problem`. To accept one, load it and attach with `replaces`: the old file is deleted when the new session has its own first point. To decline, `Delete` it.

### Status and codes

`Point` is the instant of the last point (null before the first). `Lag` is `Now` minus that instant, or minus the instant of `Attach`. `Copied` is for this call and `Remaining` an estimate. `Buffers` on the session grows only when a single block is larger than all buffers, which only a long sequence can cause.

| Code | Reported by | Meaning |
|---|---|---|
| `store.undeclared`, `declaration.invalid` | `Attach`, `Load` | Something is not declared, or wrongly |
| `session.attached` | `Attach` | The world already has a session |
| `store.scratch`, `id.foreign`, `file.write` | `Error`, ticket | See above |
| `save.busy`, `save.faulted`, `save.cancelled`, `save.check`, `save.swap` | Ticket | See above |
| `file.missing`, `file.locked`, `file.format`, `file.damaged` | `Load`, `Problem` | The file itself |
| `world.populated` | `Load` | `compose` created entities |
| `content.store`, `content.layout`, `content.name`, `content.fact`, `content.graph`, `content.map` | `Load` | A row of the table below |
| `state.invalid` | `Load` | An invariant or a declared check failed |

`Load` returns all issues together and throws only what `compose`, `Declare` or `AfterLoad` throws. A failed load changes neither the running world nor any file.

## Compatibility

A save depends only on what it uses, checked by name.

| Change in the game | Old save |
|---|---|
| Added definition, store, system, activity or enum member | Loads. New stores start empty, also for existing entities. A new periodic system first runs at its next regular instant. |
| Removed or renamed thing that the save does not use | Loads |
| Removed or renamed thing that the save uses, including the last activity an actor ran | Rejected |
| Removed or renumbered enum member in a stored field, or changed fields of a stored type | Rejected if the save has rows of that type |
| Changed graph of an activity | Rejected if an actor is in the middle of it, including an ending run. An ended run loads: its root is kept, its branch and slot records start with defaults. |
| Changed unit mass of an item or resource | Rejected if the save uses it and the game has a mass policy |
| Changed interval of a periodic system | Loads. The saved next instant stays. |
| Changed map | Rejected |
| Any other changed value or rule under the same name | Loads and continues under the new rule, unless it breaks an invariant |

Graphs are compared by node paths, node kinds, the number of branches and the names of the slot stores.

## What is not saved

Observation history, route state of movers (`Route`, `Leg`, `Waypoint`, the local maneuver apart from `DeferredSince` and `Data`), search workspaces and caches, handoff slots, statistics, observation buffers of the examples.

A branch of a running activity that waits for a time must name its wakeup. That the request still exists is not required: after an acknowledged fault it is gone, and the world is saved as it is so that the game can recover it.

## File

SQLite, one schema for saves and recovery files.

| Table | Content |
|---|---|
| `meta` | `format`, `build`, `settings`, `map:{name}`, and of the last point `point`, `now`, `written` |
| `store` | Number, save name, kind and layout text: block shift, row size, fields with types and enum members |
| `name` | The names and facts of every list |
| `block` | `(store, block, point)`, CRC32C and rows. A block is a range of keys, at most 16 KB except for sequences. |
| `section` | The periodic schedules |

The working file is opened with exclusive locking, write-ahead logging and `synchronous=NORMAL`. Blocks newer than `meta.point` are pending and ignored by a load. An entity is written as index and generation, a request handle as slot, generation and the number of its queue in the file.

## Memory

- Buffers are allocated at `Attach`. No call copies more than the free buffers hold.
- After warm-up, writes, streaming, closing and the writer thread allocate no managed memory. Exceptions: new entries in name lists, explicit saves, loads and errors.
- A load builds the whole state in one atomic setup and drops its undo record afterwards.

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
```

```powershell
dotnet test --project tests/Engine.Persistence.Tests -c Release
```

The crash tests start copies of the test program and kill them. `Microsoft.Data.Sqlite` 10.0.16 is pinned in `Directory.Packages.props`.
