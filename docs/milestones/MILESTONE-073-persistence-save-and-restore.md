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
- **Recovery loss:** losing a few seconds after a crash is acceptable, inconsistent recovery is not ([residency and persistence, 2026-12-24](../research/simulation-time-and-fidelity-2026-12-20.md#agreed-world-residency-streaming-and-persistence--2026-12-24)). The December design wanted the cadence from measurement; it is now a host setting, see the consistent boundary.
- Runtime definition IDs are not persistence identities; stable authored names are ([project guidance](../PROJECT-GUIDANCE.md)).

### Planner decisions (2027-01-01)

Taken under the pinned guide's planner scope; the owner can revise them.

- **One milestone** for explicit save, revision blocks and recovery checkpoints. They are one capability, and capture contracts shaped without blocks would be reworked in every subsystem. Build the explicit save first.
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
- Default to typed source-generated serialization, as the December design prefers, with ordinary values handled by their stores and explicit subsystem code where a type cannot be told apart, such as an `int` reason code. `ValueSchema<T>` already describes every stored field and may drive generation or checking.

- Observation is not saved. Subscriptions, retained records, commit ids, stream revisions and relationship incarnations restart in a loaded world, and observers subscribe again. No stored value was found to refer to them; the audit confirms it.

### Consistent boundary

- Capture is a coordinator host operation and needs a settled instant: no execution running, no unacknowledged fault, and nothing due at or before the current time. Otherwise it is refused with a reason, and the host advances first. The rule is what is still due, not the advance status: a budget-limited call that stopped between instants is settled.
- At a settled instant no wave position, dispatched request or handoff slot needs saving. Handoff and observation buffers are scratch. Background computation held by the host outside stores is not saved; the state that caused it must let it be asked again.
- Persistence is offered for coordinated worlds.
- The host supplies the recovery cadence. The suggested default is 5 seconds of real time (planner decision), which follows from the accepted loss of a few seconds and not from a timing. If the previous write is still running, the next checkpoint waits for it. A due checkpoint is captured at the next settled instant; the coordinator gets no wall clock.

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

- Changed blocks are written into a working file while the game runs. An explicit save writes what is still missing and publishes. The working file by itself is not a loadable save unless it holds one consistent instant.
- A failed or interrupted save or checkpoint leaves the previous valid one loadable.
- A SQLite transaction alone is not enough for durable publication; journal and write-ahead files are handled explicitly.
- Explicit saves and recovery checkpoints are separate, and a late background write never supersedes a newer one.

**Owner decision (2027-01-01): copy and swap.** The steps and rules below are the planner's elaboration of it.

1. **Capture.** At a settled instant, changed blocks, deletions and non-store state are copied into detached memory. The simulation pauses only for this step.
2. **Commit to the working file.** In the background, one SQLite transaction writes the blocks and a manifest naming the instant. The working file therefore always holds exactly one consistent instant, and a recovery checkpoint ends here. Preparing blocks from different instants is not needed, because regular checkpoints already keep the remaining changes small.
3. **Publish, for an explicit save only.** SQLite copies the working file to a temporary file beside the save. That copy is closed without journal files, flushed, reopened and checked, then renamed over the previous save. Until the rename, the previous save is untouched.

Rules that follow:

- "Saved" is reported after the rename, not after capture. Exit waits for it. A failure is reported and the previous save stays.
- One write runs at a time. An explicit save is never dropped in favour of a checkpoint, and no checkpoint is committed between its commit and its copy.
- Blocks count as clean only once their transaction commits. If it fails, they are dirty again.
- Loading assigns new runtime identities, so labels change and the first checkpoint after a load writes every block.
- Each session uses its own working file. One left by a crash is kept until the new session has committed its first checkpoint and the host has accepted or declined recovery.
- On Windows, do not use `ReplaceFile` without a backup name: its [documented error 1176](https://learn.microsoft.com/windows/win32/api/winbase/nf-winbase-replacefilew#return-value) leaves no file under the save's name. Prefer a same-directory `MoveFileEx` with replace and write-through, and prove it with the failure tests below.

| Alternative | Why not |
|---|---|
| Update the published save in place, in one transaction | Least disk work, but the only good copy is the file being written, and each save slot needs its own change tracking. |
| Close the working file and rename it into place | No copy, but the next checkpoint must first rebuild a complete working file. |

- On Windows the rename fails while another program holds the save open. Retry for a bounded time, then report the failure; the previous save stays and the working file still holds the instant.

Cost: an explicit save rewrites the whole file in the background and briefly needs room for a second copy.

**Expected size (estimate, not a measurement).** Summing the fields of the stored types at `3d5dd97` gives about 1.7 kB per active character without items and knowledge, 140 B per individual item, 46 B per known fact and 500 B per zombie. File overhead is not included.

| Assumed world | Raw state |
|---|---|
| 500 characters with 100 known facts each, 1,000 zombies, 15,000 items, 10,000 stock rows | about 6 MB |
| 2,000 characters with 200 known facts each, 5,000 zombies, 70,000 items, 50,000 stock rows | about 35 MB |

The populations are planning assumptions. Knowledge and items dominate, and a large per-cell field would add to this: one million cells at 4 bytes is 4 MB.

### Blocks, dirty tracking and recovery checkpoints

- Stores define persistence blocks. Dirtiness is tracked at the commit boundary for every change, including additions, removals and deletions, whether or not anything observes.
- A checkpoint captures detached copies of all changed blocks and the non-store state at one settled instant; serializing and writing then run in the background. Unchanged blocks may be reused from earlier preparation. Blocks from different instants never form a checkpoint.
- An explicit save does not depend on background preparation to be correct. It pauses semantic time only while it captures every remaining changed block; committing and publishing follow in the background.
- Dirty tracking keeps warmed unobserved writes allocation free ([performance policy](../greenfield/performance.md)).

## Scope and exclusions

**In scope:** all authoritative engine state (simulation core, spatial bodies, needs, activities, inventory and items, claims, knowledge and perception, plans, movement), game-registered state, explicit save, load with validation, revision blocks, recovery checkpoints, and the example compositions needed to prove them.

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
- **AC-10:** Block-wise dirty tracking captures only changed blocks, yields the same loadable state as a full capture, and adds no warmed allocation.
- **AC-11:** Periodic recovery checkpoints are consistent, write without pausing the simulation for disk I/O, and a stale one never supersedes a newer one.
- **AC-12:** On a representative settlement, file size per store, bytes captured and written per checkpoint, managed allocations and retained memory of capture are reported. Captured bytes follow the changed blocks and not the world size, and repeated checkpoints do not grow retained memory. No timing is an acceptance criterion.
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
- **Dirty tracking:** after varied mutations, including removals and entity destruction, an incremental checkpoint loads to the same state as a full capture of the same instant.
- **Background checkpoint:** block the writer, show that the simulation still advances and mutates, then release it; the loaded result equals the state at its capture instant. This proves the independence from disk without a timing.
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
