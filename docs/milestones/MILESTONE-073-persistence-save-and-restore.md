# Milestone — Save and load (architecture rework)

**ID:** M073
**State:** Done — accepted for merge.
**Type:** feature (rework of unaccepted implementation)
**Owner decisions:** 2027-01-01–02, P1–P8; readiness review R01–R08 accepted 2027-01-02. This replaces the original ready plan and supersedes its block/convergence architecture. PR #51 implementation at 4d49d0344ebf3211abc8c036564eb4bd12966e63 is a starting point, not accepted delivery; no compatibility or reuse requirement for its experimental save format. Historical ledger/results are available at that revision. The delivered [greenfield persistence contract](../greenfield/persistence.md) is now the operative authority; the plan and its corrections below preserve the delivery history.

## Implementation responsibility

You own delivery of this milestone as a whole. It contains the condensed results of planning: product intent, project knowledge, design rationale, findings, assumptions and expected outcomes. Think independently, investigate, experiment and adapt. Choose techniques that best achieve the outcomes; explain consequential deviations and evidence. Preserve actual owner-agreed semantics; seek clarification only for genuine unresolved product decisions or authorization. No live planner session required. Reuse existing code only where advantageous; replacing the entire persistence subsystem is authorized. Do not merge the PR.

## Goal and target capability

A game can declare its authoritative simulation state once, run with automatic background crash recovery, explicitly save a checked file, restore independently into a fresh composed world, and continue normal authored work. The state corresponds to a single settled simulation instant, identical modulo identity translation and documented derived resets; future behavior need not be deterministic. Recover the most recent committed point; a few seconds of crash loss is acceptable in normal operation, not a hard lag guarantee when storage is slow or broken. Explicit save may pause the game to establish its exact immutable point; publication does not require the engine pause. Ordinary simulation must never wait for disk. Save size and cadence follow actual state and changes, not geographic world extent; no artificial universe limit. Added compatible content loads, incompatible dependencies reject with actionable findings; no migrations or legacy save compatibility.

## Architecture and invariants

Owner-agreed pipeline: authoritative mutation -> per-logical-key dirty flags -> atomic in-memory capture of latest values/deletions under settled coordinator boundary -> one immutable batch -> single-flight background encoder and SQLite transaction. Logical key, transfer segment and physical database page are independent. No block-range storage, pending-generation staging, convergence rounds, copy-on-write, mutation replay, periodic mandatory snapshots or ordinary simulation hold. Retain the settled-instant definition: coordinator between host calls, no unacknowledged fault and no due work at/before Now. A point is the committed capture number plus simulation instant; multiple captures at the same instant are possible. Authoritative state remains in simulation; SQLite is not a gameplay query authority.

### Research and change-impact basis

Accepted [M073-SP1 findings](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/5ac6130ce7badfbfd3e5616dc5ce41446fe7a3d6/engine/scratchpads/m073-dirty-capture/SP1-FINDINGS.md), research-only branch at 5ac6130ce7badfbfd3e5616dc5ce41446fe7a3d6. Actual engine stores were exercised; timings on one shared Windows laptop are diagnostic. For 32-byte ordered components, 10k/100k/1M all dirty copied ~0.11/1.3/11 ms; 1M fragmented 32-byte records ~52 ms (128-byte ~79 ms). 10k random 128-byte writes per step across 1M records took ~1.8 ms/step, accumulation across 100 steps captured 634k in 15.3 ms ordered (fragmented estimate, not measured). Healthy steps can accumulate a spike. One million clean flags scanned ~45 microseconds; parallel bulk 15.8 ms untracked, 16 ms byte flags, 50 ms one shared appended-list counter. Warmed capture allocated zero in measured cases; geometric buffer growth was costly. Sequences copy whole owner payloads. Scope omitted request/relationship/allocator and writer costs; no claim of full pipeline throughput. Accepted tradeoff: A may have concentrated capture cost, lag grows when writer lags, memory may grow for exceptional dirty sets; no universal hard count/latency limit, no C fallback. Single flight needs one capture buffer set, not two. Do not repeat SP1 or promote its experimental code into production by default.

Original PR demonstrates viable schema encoding, identity translation, declaration APIs, SQLite PCL raw prepared statements, continuation fixtures and Windows process-kill/file-replacement tests. Its 200 scattered 8-byte updates among 100k copied 1.2 MB and reported ~2.5 MB WAL file growth (not actual physical writes). Block coupling is removed. Existing defects: ordinary hold can persist with stalled writer, clock-only advancement can miss a capture, malformed payload parsing escapes structured issues, fixed .new file ownership collisions. These are addressed below. Prior success claims are historical, not rework acceptance.

### P1 — Dirty tracking

- Store and EntityTable own optional byte arrays sized with logical key capacity, allocated only for declared saved state while a session is attached. Initialize all existing real records (including issued free entity/request slots and dense values); new previously unused capacity starts clean. Refuse late registration while attached. On detach release flags. No shared global per-record counter/list; vectorized flags discovery from SP1, no hierarchy required. Bounded vector tail and portable implementation appropriate to target. Distinct admitted keys may mark different bytes concurrently; structural growth and capture are exclusive through existing authority. No allocation or lock for ordinary mark, no new game-author tracking.
- Existing hooks in Journal<T>.Publish/ApplyDeferred, SequenceJournal.Publish, RelationshipJournal.Publish, RequestJournal.Publish, RequestQueue.Allocate/Retire, EntityTable.Create/Destroy. Use actual Changed where available, including deletions/replacement; conservative extra flags acceptable for a touched/reverted key, never miss committed changes. EntityTable.Create consumes highest issued generation even on rollback; UndoDestroy/UndoCreate are covered by prior marks; request allocations/retirement likewise. SequenceStore.Grow marks reserved capacity even if no value revision; mark rollback conservatively. Relationship slots may be reused, final presence and endpoints decide operation. Preserve bulk/parallel paths, mutation delivery and revision/observer contracts. Revisit all call sites (Stores.cs, Transaction.cs, Sequences.cs, Relationships.cs, Requests.cs, Entities.cs, Coordinator.cs) rather than assuming old block hooks complete.
- Clock/periodic state and mutable name lists are captured independently of store flags. Compare current clock, schedules and append-only mapping changes against the last committed point at eligible opportunities, including clock-only or schedule-only advancement. No-op unchanged state (including metadata) writes nothing. Captured metadata belongs to the same point; no reading mutable game data on writer.
- Dirty ownership linearizes inside the exclusive capture boundary. Reserve the idle mailbox; while discovering/copying and preparing the handoff, flags remain authoritative and the worker cannot see or consume the batch. After successful preparation, clear exactly the captured keys and publish the immutable batch as one host-side ownership transition; publication must not expose the batch before flags are cleared. If preparation/submit fails before publication, retain or restore the captured flags before leaving the boundary. After publication the batch owns those changes and all subsequent mutations mark flags independently. On a failed write, retain the batch's keys (including deletions) until host acknowledgment unions them into current flags under exclusive authority, then release the batch/slot; never clear newer flags. On verified commit, acknowledge only captured metadata. No lost-ownership interval or race between acknowledgment, capture and mutation.

### P2 — Atomic capture

- Reuse SimulationCoordinator.Persist / World.Quiescent for capture, including checking IsSettled and empty scratch stores. An eligible call reserves the idle writer slot without waiting; boundary covers exactly the in-memory snapshot/flag transition. No database or disk work, no encoding, checksums or lookup-heavy translation under it. Status reads do not walk all capacities. Batch contains point number, captured instant, raw store records and entity state, periodic state, new name/fact mappings, immutable composition metadata. Schema references may be immutable, no live arrays or mutable name lists. All flags captured together (no budgeted partial capture), including new stores' baseline state and deletions. Preserve deterministic ownership of returned segments even on error.
- Persisting.cs: replace MeasureBlock/CopyBlock/BlockShift with logical-key discovery/copy APIs for every kind, retain internal RestoreRow or equivalent. Key is store-local, NOT eternal gameplay identity. Captured record header identifies store/key/op and length; raw bytes include owner generation where appropriate, sequence capacity/count, request pending state/order/generation, entity issued/current/live. Use dense sequential traversal or raw runs internally where beneficial without coupling durable records. Write only latest state; absent ordinary key -> delete (including add/remove within interval); issued allocator slots remain records even when dead. Record key reuse -> UPSERT replacement.
- Prefer locality and minimal discovery work. SIMD key-order flag discovery/direct lookup is the starting candidate; dense physical-slot/owner traversal with separate discovery of flagged absent/deleted keys is another candidate for fragmented high-dirty sets. Each captured key exactly once. Characterize actual sparse and dense/fragmented workloads and choose a justified traversal strategy; a second path or runtime crossover is not required unless evidence warrants it. Relationship slots may already align with keys. No sorting/compaction solely for persistence.
- Segmented reusable buffer (64 KiB starting internal segment size, not exposed as universal budget), compact record directory or stream headers, payload may span segments; no geometrically growing contiguous batch or mandatory second batch. Handle large sequences without single buffer-size cap. Prewarm typical capacity during initialization; stage/return unused segments outside the exclusive boundary when possible; retain reasonable working capacity and release exceptional capacity after documented idle/reuse policy, not retained high-water forever. Account for peak memory, growth and worker scratch separately. No promise of zero allocation during capacity expansion, no forced ordinary hold if buffers grow. Establish failure behavior for inability to allocate/capture without losing flags; report unavailable recovery rather than blocking gameplay on storage. An extreme allocation/fatal runtime failure need not be recoverable.
- Default sequence record is full owner sequence including reserved capacity; no element-level tracking or new sequence store representation. SP1 shows long sequence cost and existing undo journal copies it too. Authored data representation remains game-/store-specific, no arbitrary group of unrelated owners.

### P3 — Single-flight writer and scheduling

- Refactor Session.cs/Writer.cs/Batch.cs to exactly one outstanding CaptureBatch, including failure awaiting host acknowledgment; mailbox owned by session and worker through short synchronization only, never hold gate during I/O or waiting for it on ordinary Pump. Worker alone owns connection/prepared statements; no live world access. Publish immutable batch only after P1 ownership transition, worker encodes and writes, then reports committed/failed with point identity; failed batch keys remain owned until the host unions them back. Release buffers only after no host needs them. Host consumes outcome before new batch; no queue, no pending generations, no pass or closing hold.
- Host Pump at normal updates; default minimum real-time interval 1 s from last successful commit (starting assumption, configurable), skip if busy/faulted/unsettled/no changes; not a mandatory timer capture. Initial baseline and explicit save bypass cadence. Failed attempts use retry/backoff (existing 1 s doubling to 30 s starting values), recapture latest after re-mark, not endless retries of stale snapshots; permanent encoding/identity issues visible until resolved, no tight retry loop. Recovery point/lag only advances after verified commit, errors clear on subsequent success. If commit result ambiguous, inspect persisted capture number on same owned database after rollback/reopen; if committed acknowledge it, if previous point re-mark, otherwise report unresolved and do not write until ownership/point is known. Reset neither new flags nor mapping acknowledgments on failed write. No simulation waits for disk even if writer hangs without error.
- Publish/capture number monotonic per session. A save request while a batch is outstanding pins the selected or next settled point via explicit pause (P5), drains/acknowledges predecessor then captures requested state. Release the engine pause at successful immutable handoff (or reserved exact committed-point reuse); keep the single-flight slot reserved through named-file publication and terminal outcome acknowledgment. Later mutations remain dirty; no later recovery capture/commit may overtake publication. Writer does not acquire coordinator lock. Host remains able to pump and render.

### P4 — SQLite logical records and encoding

Existing Engine.Persistence exclusively references Microsoft.Data.Sqlite 10.0.16; retain raw prepared statements if needed for allocations. Schema recommendation: meta(key,value), store(id,name,kind,layout), name(list,number,name,fact), record(store_id,record_key,crc,payload, PRIMARY KEY(store_id,record_key)) WITHOUT ROWID, section(name,crc,data) for schedules and other coordinator sections. No point column on records or pending versions; stable store names/IDs are scoped to file. For large variable sequences ordinary rowid-backed table with composite unique key is a justified physical choice if useful; no game-specific SQL. Use UPSERT on present records and DELETE on absent ordinary keys. Keep issued generations in allocator records; key never represents a runtime world identifier. Store layout no BlockShift/range; explicitly change format version; reject unaccepted previous format, no migration.

| Kind | Logical key | Record data |
|---|---|---|
| Component | Entity index | Owner generation and value |
| Dense | Address | Value; baseline includes addressed cells |
| Sequence | Owner index | Owner generation, capacity class, count, elements |
| Relationship | Pair slot | Endpoints and value |
| Request | Request slot | Issued generation, pending/free state, due/order and arguments for pending; preserve scheduler ordering at settled instant |
| Entity table | Entity slot | Alive, current and highest issued generation |

One SQLite BEGIN IMMEDIATE/COMMIT per completed capture, all record mutations, name mappings, clock/periodic section and meta point/now/written within it. Previous point remains atomic on interruption; initial creation without a first point is not recoverable. WAL + synchronous NORMAL for recovery as before (process-crash scope, power-loss not qualified), one writer, SQLite checkpointing on background worker. Tune native cache/checkpoint settings using actual evidence; no artificial per-row transaction. Explicit publication stronger flush/verification P5. Capture interval trades I/O volume against dirty accumulation; no claim of writer throughput from SP1.

Reuse Format.cs RowEncoder/ValueSchema<T> metadata: encoder writes fields in schema order without runtime padding, little endian; relationship source/target/value use independent schemas. EntityId -> index/generation (reject foreign world during write with store/key/field), RequestHandle -> slot/generation/file queue ID; names map runtime numeric definition/context/group/etc on load. Preserve Nested independently of Fields/IsLeaf, field names, ordinals, observer filters, MutationExport and type/layout compatibility; no source generator or reflection per record. Cached schemas per store/type, prepared statements and reusable encode/decode scratch; avoid per-record allocations and unbounded retained writer scratch. Validate length/count arithmetic and exact payload bounds, kind, key ranges, generation, references, duplicate logical identities, enum/layout, schedule metadata and checksum. CRC is corruption detection, not logical validation. Malformed valid-CRC input must return structured file.damaged/state.invalid rather than unchecked exceptions or allocating from untrusted counts/indices. Stable format and schema version in meta.

### P5 — Session lifecycle, explicit save and recovery

- New game compose then populate; loaded game restore and validate; attach creates fresh working recovery database with unique session identity. Initial baseline uses same complete capture pipeline, normally on loading screen (can be larger than any normal capture). No reuse of old copied DB as incremental baseline: identity/key mappings after load may differ. Host ordinarily pumps until first commit on the loading screen, but baseline readiness is a status, not permission to simulate. If baseline fails or storage is unavailable, the host may proceed with normal gameplay, report no recoverable point and retry. A failed Attach leaves the world unchanged; host may run without persistence and retry Attach at a later settled point. An attached session with a failed first capture/write retains dirtiness and retries normally. If accepting recovery, retain old file until new baseline durably committed, then dispose/delete only owned superseded recovery.
- Session one per world; declarations checked atomically before tracking installed, attach failure leaves world unchanged. Attach after an initial advance also supported at next settled point; no late store registration. Automatic recovery never chooses player save. Discovery inspect only eligible abandoned committed points, newest first; distinguish missing, damaged, locked, no-point and incompatible format. Incomplete files not offered, cleanup only with verified ownership (do not delete on mere inspection). Decline is explicit deletion with ownership. Keep existing named save unchanged while loading/attaching.
- Explicit Save returns ticket. At request if settled, pin that point immediately using explicit write/advance pause; otherwise next settled instant (host advances normally until then). Fault before/at pin refuses ticket. While pinned, reads/rendering allowed, all authority-changing host calls refused, AdvanceStatus.Held only for this deliberate pause. Wait for in-flight recovery write without holding coordinator lock; if it fails, fail ticket/release pause (or reattempt selected point only if proven same state; recommended fail). Once idle, capture dirty state or reuse last committed point only if entire persistent state matches selected point, bypass cadence. Release engine pause immediately after successful P1 handoff into the reserved single-flight slot, or after reserving publication of an identical verified committed point; no later capture while save publication/terminal acknowledgment is outstanding. Subsequent authorized writes and advancement are allowed and mark new dirtiness, even while commit/copy/check/swap is pending. The game author may choose to remain paused until ticket completion. Commit then create checked copy of the exact selected point, before any newer capture; release engine pause on every pre-handoff terminal path. One save at a time, second returns busy. No ordinary disk-dependent hold. Finish pumps and waits outside locks; timeout leaves ticket pending and caller informed; unresolved unsettled instant returns false without deadlocking. Host keeps pumping while paused. Save failures do not replace valid prior named save.
- Writer creates uniquely owned same-directory temp (not fixed destination.new) via VACUUM INTO or equivalent SQLite consistent materialization, flushes native file, checks SQLite integrity, format, point, expected row/section counts and checksums, then Windows atomic replacement with write-through semantics. Validated destination excludes active recovery files and their reserved namespace/sidecars; support normal local Windows paths with normalized destination identity and actual exclusive ownership; serialize or reject same-destination publication across sessions/processes, not File.Exists check-then-act. Reject unsupported/ambiguous path forms (including reparse-point or hardlink aliases where identity is unsafe) rather than introduce generalized filesystem identity infrastructure. Document scope and concrete rejection checks; never claim protection for untested path types. Unique temp names and cleanup only own artifacts. Keep prior named file if failed before swap; after swap interruption old or new complete file valid, never partial. Do not delete/overwrite another session's files. Existing MoveFileExW wrapper is candidate, preserve no-WAL standalone copy and native held-target behavior. No claim of power-loss proof. Do not use real player saves for testing.
- Recovery discovery, acceptance and deletion must honor a session lifetime exclusive lease/lock (including discovery/delete race, not just connection lock). Acquire lease before inspect/delete and revalidate identity/point; running database not offered; loaded abandoned snapshot remains available until replacement baseline. Release only after worker closes. End intentionally discards owned recovery; Dispose keeps committed recovery. Both idempotent, stop admissions, complete/abort outstanding work with defined cancellation, release explicit pause and flags, wait outside coordinator lock for writer exit; no artificial guarantee of interrupting hung OS I/O. Pending tickets terminate consistently, once successful publication cannot be reported canceled. Never auto-save named destination on exit.

### P6 — Restore, declarations and compatibility

Use existing SaveDeclaration/IPersistentGame/Saving.cs, Composition.cs, Format.cs, internal restore seams, and subsystem declaration methods on their merits. Game composes no populated state, uses ordinary public typed C# declaration methods, declares every store as Saved or Scratch (scratch must be empty at settled point), rejects undeclared/duplicate/invalid references; engine manages persistence automatically. No serialization or SQL burden for authors. Engine rebuilds derived spatial/navigation/index data; ordinary C# fields are not inspected, author rebuilds lists in read-only AfterLoad. Preserve [SaveName] stable names, no assembly version, unique periodic names; catalogs/definition names and typed translated markers; retain facts and invariant checks. The store inventory below records concrete consumers.

Translation uses saved key+generation and queue identity, never old world number (may coincide across processes). First allocate all live identities/slots, map historical dead identities distinctly via retired new IDs; values referring beyond issued generation or unknown slot/queue reject. Recreate sequence reserved capacity, pending requests with due/order and new handles, continue insertion order after max live sequence. No gameplay removal hooks/command replay/observer effects. Historical relationship insert permits dead endpoints. Every nested EntityId/RequestHandle translated; fields then nested types inner to outer (retain Nested metadata). Stable names for DefinitionId<T>, SpatialBody definition/state, ActorInteraction roles, Mover policy/locomotion/goal area/connection/context, NavigationBody context bits, all activity groups/activities including deferrable registry, PlanHeader and MovementOwner, interned reason/blocker text, game-defined named fields. ClaimToken.Domain remains stable name-derived; opaque game bits unchanged. Preserve existing declared translation precedence and ISaveTranslated failure on missing translator, including custom game-defined types. Names/first/none mapping must retain semantic identity; only used dependencies must match. Existing lists: definitions.{catalog}, physical.definitions/states.{definition}/roles, terrain.contexts/connections, navigation.areas, movement.policies/locomotions, activity.groups/{group}/graph.{group}.{activity}/deferrable/texts. No requirement to rename APIs. One catalog per saved definition type per existing contract. Unit mass facts matter to stored aggregates.

Load.cs/SavedFile.cs: read metadata and scan rows directly from one read-only SQLite read transaction; no retained encoded whole-world mirror or materializing SavedStore.Blocks. First pass format/layout/checksum and structural checks (may combine validation with subsequent passes), compose empty replacement, establish entity and request identity maps from allocator records before decoding any references, restore clock and periodic state, decode/restore rows through internal restore seams in one atomic Setup, run ordinary invariant/index publication without gameplay observers, then subsystem cross-store checks and read-only AfterLoad on private world. Use scoped journal discard to release load-sized undo arrays. Validate before allocation/indexing, including component owner generation and alive state, sequence count/capacity/exact bytes, duplicate pairs, invalid/unknown names/IDs, out-of-bounds dense cells, periodic names/times/counts, issued/current state. Failures return collected actionable issues where independent checks are possible, not promise enumeration after a malformed parse. Expected content/file failures do not leak parser exceptions; author callback bugs remain distinguishable. Release cursor/read transaction and all temporary buffers on all paths; no writes to source or old world. New world only published after success. No need for specialized direct array builder; temporary undo and identity-map memory measured, not retained. If file lacks committed point, reject.

Compatibility (no general migration):
| Change | Behavior |
|---|---|
| Added definition, store, system, activity, enum member | Load; additive store empty/default, new periodic joins next regular instant |
| Removed/renamed unused content | Load |
| Removed/renamed used content (including last activity) | Reject with name |
| Removed/renumbered enum member or incompatible stored fields | Reject if saved rows use affected type |
| Active/ending/suspended activity graph changed | Reject; compare node paths/kinds, branch count, slot-store names |
| Completed activity graph changed | Preserve root run/outcome/status/reason and meaningful identity, discard obsolete branch/slot state and initialize defaults, invalid failed-node diagnostic reset |
| Used unit mass/fact changed, mass policy added/removed affecting aggregate | Reject; otherwise allow author-rule changes that preserve invariants |
| Periodic interval changed | Preserve saved next instant, new interval thereafter |
| Static obstacle/road/POI/navmesh/terrain content changed | Normally load; derived routing rebuilt; no automatic relocation |
| Referenced spatial context/area/connection absent, incompatible coordinate meaning | Reject used dependency |
| Explicit exact-content fingerprint changed | Reject when explicitly declared required |
| Other rule changes | Load unless authoritative invariant invalid |

Map-specific implementation: remove mandatory geometry/manifest SHA comparison from NavigationService/TerrainContent declarations and example walls. Keep Map(name,hash) as explicit exact dependency only. Stable named context/connection/area lists translate across composition reorder. Use existing stable authored context identity and fixed planar metric coordinate convention; distinguish distinct overlapping contexts. Do not invent configurable origin/scale or a new general coordinate abstraction. Only declare/validate additional coordinate facts for actual authored dependencies that can vary and change stored position meaning; reject incompatible used contexts, not unrelated changes. Validate meaningful positions against applicable domain constraints, not universal traversability; trapped actor may be valid. A changed mesh must not reuse routes; no automatic relocation or migration. Test actual reordered compatible terrain contexts, not just editing saved names; inspect referenced goals/connection and context memberships. Preserve exact dependency API for authored cases requiring unchanged content; addition of unrelated context or geometry must not reject. Update terrain-content/navigation contracts accordingly.

Movement: reset Route/Leg/Waypoint and local Maneuver (retain DeferredSince/Data), MovementProgress.Basis; preserve authoritative location, goals, movement owner, paused/waiting status. Reconstruct routes with current content; no optimal gameplay requirement. Activity after acknowledged fault: consumed wakeup can legitimately leave retired handle; preserve recoverability via existing Recover, do not auto-repair or reject solely for missing queue record. Validate live pending matching handles for healthy waits, valid retired issued identity for recoverable waits, reject never-issued references. Do not claim detection of every reason a legitimate issued handle became lost absent provenance. Test normal continuation, acknowledged fault/recover and corrupted never-issued ID independently.

### P7 — Host API and diagnostics

Engine.Persistence public responsibilities: Attach(game, options, replaces?), Pump() -> status, Save(path) -> ticket, Finish(ticket, timeout), End(), Dispose(); SavedFile.Inspect/FindRecovery/Delete and SavedGame.Load(path, compose). Naming flexible, no Stream(budget)/Buffers or ordinary closing phase. Options RecoveryDirectory, Build (display only), Settings (compose from Inspect), configurable CaptureInterval (real time default 1s); internal segment/traversal settings not public tuning surface absent need. Host calls outside operations, serialized by host boundary; worker no host lock while performing disk I/O. Thread-safe save ticket with Pending/Saved/Failed, fixed instant once pinned, independently observable capture-ready/engine-pause status versus publication completion, error, one save at a time. Pump non-blocking with respect to writer, may incur synchronous memory copy. Status reads cheap cached outcomes: last committed point/instant, simulation lag (from attach if no point, distinguish not recoverable), wall elapsed since commit (none before first), writer state, initial baseline readiness, explicit pause, last capture record/byte/duration, retained buffer capacity, current issue. No status-wide store scan or expensive estimates per frame. Use stable issue codes (existing where meaningful): store.undeclared/declaration.invalid/session.attached/store.scratch/id.foreign/file.write/save.busy/save.faulted/save.cancelled/save.check/save.swap/file.missing/file.locked/file.format/file.damaged/world.populated/content.store, content.layout, content.name, content.fact, content.graph, content.map, state.invalid; add specific ownership/capture/coordinate errors as warranted, include record/store/name details. No exception loss or silent failed recovery.

Host integration: inspect selected recovery or explicit file, compose from Settings, load fresh and validate before replacing current world; populate only new game; attach and pump baseline normally on loading screen, but allow host to proceed and retry if recovery unavailable. Normal update advances clock then Pump; on explicit save request Save, continue host rendering/Pump but no advancing while pinned before handoff. After successful handoff or reserved point reuse, normal advance/Pump may resume while ticket remains pending; host can choose to remain paused for UI/game reasons. Finish convenience may drive pumping/waiting without a second capture mechanism. Every pre-handoff terminal path releases pause; post-handoff errors affect ticket/recovery status, never re-pause simulation. End after intentional shutdown/discard only; Dispose keeps recovery. Demonstrate using public API on existing DecisionWorld and complementary existing fixtures.

## Every store and what happens to it

Inventory retained from the original M073 plan at `3d5dd97`; reconcile any additions on the delivery branch. `Engine.Viewer` composes worlds with only `bodies` for its demos; they are not saved and do not change. `EntityId` and `RequestHandle` are always translated and are marked **ID**. All other numbers are written unchanged unless the last column says otherwise.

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
| `movement.movers` | `Mover` | Saved | `Owner.Group` in the list given to movement (none -1), `Policy`, `Locomotion`, `Goal`, `Connection` (none -1), ID of the target. Route state is reset, see P6. |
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


### P8 — Validation design and engineering constraints

Follow greenfield engineering.md, validation.md, performance.md, shared-artifacts.md. Windows x64 active; .NET 10/TUnit/BenchmarkDotNet/direct engine commands. No new package dependency unless justified and coordinated; existing pinned SQLite and BenchmarkDotNet available; no CI/provisioning changes. SP1 only research, not production input or recurring suite. Use isolated temporary directory and disposable test databases; do not mutate player data or external/shared persistent targets. No required human review or graphics qualification. Retain relevant durable integration tests, replace obsolete block/hold tests when behavior intentionally removed, explain any coverage change. Use existing continuation fixtures; not one test per ledger row.

## Scope and exclusions

In scope: replace unaccepted M073 implementation and persistence-specific core hooks, retain/repair declarations, encoding, identity translation, lifecycle, compatibility and tests as justified; deliver docs and ledger; both game directions in realistic existing fixtures, no hardcoded scenario-only persistence. Additive content with unchanged shared mechanism. No unrelated navigation, activity, terrain, simulation redesign, new game mechanics, game menu UI, generalized projection, world residency/streaming, migration/old unaccepted save format, event sourcing, copy-on-write, compression/encryption, public packaging or universal limits.

## Acceptance and material obligations

The effective IDs in the ledger match this table. Original implementation evidence is historical; all effective outcomes must be reconciled against the reworked implementation. Changed former obligations have explicit superseding IDs in the ledger (R1 rework and R2 readiness corrections).
| ID | Outcome |
|---|---|
| PRE-01 | On the active Windows executor the pinned SQLite library loads, a writing child process can be killed and working-file exclusive ownership plus native save replacement can be exercised; recheck prerequisites before rework. |
| AC-01A | Every store in the list above is declared as listed. Attaching a world with an undeclared store is refused and names every such store. |
| AC-01B | Composing creates no entity, in all examples. Populating is a separate step. Loading into a composed world with entities is refused. |
| AC-01C | Saved names are stable: catalogs are named, periodic systems have unique names, a type can state a fixed save name, and no name contains an assembly version. |
| AC-02A | Component stores, dense stores and entity table are identical after load modulo identity translation and documented resets. |
| AC-02B | Sequences are identical after load, including reserved capacity. |
| AC-02C | Relationships are identical after load in both directions, including historical pairs with dead endpoints. |
| AC-02D | Request queues are identical after load and deliver in the same order. |
| AC-02E | The clock and the periodic schedules are identical after load. |
| AC-02F | IDs point to the new identities. Dead references stay dead and distinct. An ID beyond the issued generations rejects the file. |
| AC-02G | Every number with a name list is translated by name, shown with applicable lists in a different order including actual compatible terrain contexts. |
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
| AC-05A | Ordinary simulation never waits for disk; a blocked/stalled writer without an error leaves advancement and authorized writes available, with only increasing recovery lag and coalesced dirtiness. |
| AC-06A | A crash at any moment loads the last consistent point and never a mixture. |
| AC-06C | Crashed session is discovered, accepted, declined, kept and replaced as P5 specifies; a running session is not offered. |
| AC-06D | After a write error in any phase the simulation goes on, the previous point loads, and a later attempt gives a correct point. |
| AC-07A | An explicit save replaces the previous one only after the check. |
| AC-07C.1 | Explicit save selects the current or next settled instant; writes/advance refused only during pin before successful handoff or reserved exact-point reuse, reads remain allowed; later changes may proceed during publication, cannot overtake the named point, and remain dirty for later recovery. Pre-handoff terminal paths release pause. |
| AC-07D | Ticket, second save, Finish, End and Dispose behave as P5/P7 specify. |
| AC-08A | Added content of every kind in P6 keeps old compatible saves loading. |
| AC-08B | A removed or renamed thing rejects the save only if the save uses it. |
| AC-08C.1 | Incompatible stored field layouts or removed/renumbered enum members reject when saved rows use affected types; compatible additive enum members load. |
| AC-08D | A changed activity graph is rejected for a run in progress and loads for an ended one. |
| AC-08F | A changed unit mass is rejected if the save uses it. |
| AC-08G | Damaged, truncated and foreign files are rejected. |
| AC-08H | Rejected load reports actionable independent differences together with P7 issue codes, without requiring continuation into structurally unsafe malformed input. |
| AC-09 | A failed load leaves the running world and the files untouched. |
| AC-10A | Warmed writes allocate nothing, with and without persistence attached. |
| AC-10F | A load leaves no second copy of the state in memory. |
| AC-10H | The field names that observers see and the format of `MutationExport` are unchanged. |
| AC-11 | Host example of P7 works from new game through explicit save, load and crash recovery using public APIs only. |
| DOC-01 | `docs/greenfield/persistence.md` describes the guarantees, how a game declares state, the calls, the file, the limits and the commands. |
| DOC-02 | Affected subsystem contracts named in the documentation section are reconciled to delivered behavior. |
| AC-05B.1 | Each successful atomic capture equals a full independent copy at its selected settled instant across all stores/metadata, including changes while a former capture is in flight; no mixed state. |
| AC-05C.1 | No writes when all persistent state is unchanged; eligible captures respect real-time cadence except baseline/explicit save; clock-only and schedule/name-only changes are persisted. |
| AC-06B.1 | Cheap status reports last committed point, simulated/real lag, readiness, writer/explicit pause, capture stats, capacity and errors per P7; no status-wide scan. |
| AC-07B.1 | Failure/kill before publication preserves previous named save; at/after atomic replacement either the old or the complete new point is loadable, never a partial file. |
| AC-08E.1 | Geometry changes and compatible context reorder/additions load with derived route reset; referenced context/coordinate meaning incompatibility rejects. |
| AC-08E.2 | Explicit exact-content dependencies still reject changed fingerprints; no mandatory blanket geometry fingerprint. |
| AC-10B.1 | Warmed recurring capture/encoding/writer workload has no recurring managed allocations at established capacity (new names, growth, errors, initial/load/explicit save excluded). |
| AC-10C.1 | Capture is atomic, once per eligible opportunity; no budgeted partial copy or convergence, and independent segments may contain multiple records. |
| AC-10D.1 | One immutable capture outstanding, segmented reusable capacity supports long sequences and exceptional batches without a fixed universal limit or geometric full-copy growth; excessive capacity released by documented policy. |
| AC-10E.1 | Captured payload follows distinct changed logical records (plus metadata), not key-range size or total population; characterize discovery and locality costs separately. |
| AC-10G.1 | Repeated sustained captures stabilize retained managed capacity and durable logical row count (no historic versions); report native resources and actual write measurement separately. |
| AC-12A | Coalesced per-key byte flags cover parallel, bulk, rollback, allocator generations, sequence reserve and structural growth without changing mutation semantics. |
| AC-12B | Dirty ownership transfers atomically from flags to batch before worker visibility; failed capture/submit preserves flags, failed batch retains keys until host unions them with later flags, ambiguous transaction reconciles exact point; no stale metadata acknowledgment. |
| AC-12C | Logical records use opaque generic SQLite storage, one atomic transaction per capture including deletions, mappings and coordinator state; no custom pending generations or block-range coupling. |
| AC-12D | First full baseline on new/loaded world uses same capture/writer; remapped identity baseline, prior recovery retained until new point commits. Baseline failure/failed Attach does not gate gameplay; report unavailable recovery and allow retry. |
| AC-12E | Publication/recovery file ownership prevents concurrent session/target collisions, active recovery alias writes, unsafe deletion and temp-name collisions within supported local Windows paths; unsafe/ambiguous path forms refused per P5. |
| AC-12F | Restore scans logical records under one consistent read transaction without materializing full encoded world; temporary undo and identity mappings released. |
| AC-12G | Healthy activities continue; acknowledged fault with retired wakeup stays recoverable; never-issued reference rejected without silently repairing or replaying. |
| AC-12H | Checksum-valid malformed payloads (length/count/key/identity/metadata) return structured failure and leave running game/files untouched. |
| AC-12I | Report representative full pipeline allocation, capture locality/accumulation, writer throughput, retained/peak memory and lag including blocked storage; timings diagnostic; measured bytes distinguished from WAL file length. |
| AC-12J.1 | Implementation evidence characterizes actual capture locality on sparse and dense/fragmented workloads and justifies traversal choice; no mandatory dual traversal or runtime crossover. |
| DOC-03 | Research conclusions and supersession traceable; obsolete block/hold tests and docs reconciled with replacement guarantees, no old implementation acceptance claim. |

## Execution obligation ledger

[.execution/M073.md](../../.execution/M073.md) — planner-seeded, effective IDs above; historical superseded rows retained. No current completion claim.

## Validation

### Milestone checks

- **Focused build and store/pipeline correctness:** use actual declared saved/scratch stores in disposable worlds, compare a detached full-state oracle at every successful capture against independently loaded point (normalize translated identities, exclude documented resets). Exercise component, dense, sequence capacity-only changes, relationship remove/reuse, requests schedule/reschedule/cancel/retire, entity create/destroy/rollback with escaped issued handles, parallel bulk distinct partitions, initially empty/growing stores, clock-only and schedule/name-only changes, rejected scopes, repeated identical keys, and no-op Pump cadence. Contrast dirty bytes with original 200 scattered values of 100k store; capture only records, not neighboring range. Test byte flags and failed capture before clearing, failed handoff, and a barrier between flag transition and worker visibility (worker cannot consume/release early); failed worker transaction while newer changes occur on same/different keys including deletion/replacement and mutable name lists, failed keys retained until exclusive union; independent oracle after retry, no dirty flags lost. Inject stalled writer without error and advance multiple settled steps; no ordinary held status, no blocking on writer gate, only one capture owned; observe recovery lag. Deterministic barriers rather than sleeps where possible.
- **Native process death/ownership:** child process and real SQLite using pinned runtime, kill before transaction, after multiple row writes but before commit, after commit before acknowledgment, while named save copy/check pending and around swap. Reopen from fresh process: previous or new expected point, never a mixed record/metadata set. Simulate transaction failure including ambiguous commit outcome, disk fault, held-open destination and failure at verification; retry with new changes. Two independent processes/sessions attempt same destination and recovery discover/delete while active or while ownership transferring; unique temporary path and supported-path aliases cannot overwrite active recovery; unsafe/ambiguous path forms refused; declined/accepted recovery and failure establishing replacement baseline preserve old until new point. Do not equate SQLite integrity_check alone with world correctness. Test explicit save while previous writer blocked: exactly selected settled state, writing refused while pinned, reads work, failure releases pause. Stall writer after handoff and advance/mutate normally; named file is the selected point, no newer recovery capture overtakes publication, later changes recover in a subsequent point. Also exercise identical-point reuse and failure after handoff. Baseline/Attach failure with unavailable storage: gameplay continues, status distinguishes no point, retry creates correct baseline; prior abandoned recovery preserved until new commit. No pause for ordinary stream. Unsettled/fault, busy/timeout/cancel and orderly shutdown behavior through API.
- **Restoration/compatibility:** real cross-process load with runtime world numbers coinciding; reordered definitions, activity groups, actual terrain contexts/connections and generated schema names; live and historical distinct IDs; never-issued ID and wrong queue; reserved sequence capacity; changed compatible geometry and route reset, explicit fingerprint rejection, missing referenced contexts and any actual changed coordinate dependencies, changed active versus ended graph, used/unused definitions, additive enum acceptance and incompatible enum/layout rejection, mass facts, new periodic. Use tampered logical payloads with recalculated checksum (negative/oversized count, invalid key/generation, short/trailing data, malformed schedule and duplicate identity), truncated/foreign/corrupt files; structured issues and no modification to current world or input. Verify streamed reading does not hold encoded full copy; temporary journal not retained, use equivalent loaded/composed state for memory comparison.
- **Continuation/integration:** reuse Engine.Persistence.Tests existing round-trip and continuation fixtures, current Farm-Punk settlement and Zombie/perception/decision scenarios as test fixtures, no invented game rules. Save during need hold, inventory transfer state, reservations and expiration, scheduled requests, running/suspended/ending activity obligations/notice, deferred activation/coalesced work, plans and movement including local detour/connection/paused. Compare authoritative state and meaningful subsequent effects to independent uninterrupted world where semantics promise equality (not exact future ordering). Test acknowledged fault then Recover after load versus healthy wait and never-issued reference. Exercise game-authored new store/definition and references with unchanged persistence machinery and read-only AfterLoad list rebuilding. Host tests use public API only. No required rendered game footage.
- **Performance:** focused BenchmarkDotNet Release MemoryDiagnoser or direct warmed process-wide measurements including worker, no precomputed fake tracker attachment. Allocation acceptance contract (AC-10A, AC-10B.1): actual attached and detached ordinary mutation paths allocate zero recurring managed bytes at warmed established capacity, including representative parallel/bulk, sequence/relationship and request churn. Recurring ordinary capture, encoding and writer likewise allocate zero managed bytes at established capacity (including background thread); new names, capacity growth and errors excluded. Measure initial baseline, load and explicit save separately, without a zero-allocation requirement. Report native SQLite resources separately; explicit limitations for unavailable counters/proxies, no broader claim. Run a small discriminating matrix: 10k/100k total population or equivalent representative real workload, same dirty count across sizes, sparse scattered versus dense, fragmented physical slots, accumulation across steps, long sequence and replacement/deletion, repeated captured keys, sustained writer and deliberately delayed writer. Characterize the chosen traversal on representative sparse and fragmented high-dirty cases, compare alternatives when useful to justify the choice; no mandatory crossover implementation or full SP1 rerun. Report dirty flags/records examined, key count, raw and encoded bytes, capture duration, retained/peak segment+writer memory (including after outlier/idle), allocation/GC counters where available, load peak/retained, record count, commit throughput/lag, actual WAL/filesystem writes if instrumentable (otherwise explicitly label proxy, file growth is not bytes written). Measured timings diagnostic on shared machine, no invented fixed wall-time or entity-population acceptance. Distinguish all worker allocations and native capacity from managed, use repeated adequate warmed samples (not minimum cherry-pick). Capture memory growth is permitted, steady-state stable for equivalent workload and excess capacity returned. Implementation-only large synthetic/locality/throughput measurements not default regression gates; durable focused correctness and repeatable allocation regression checks retained as justified.
- **Completion:** from engine/: dotnet build -c Release Engine.slnx; dotnet test --project tests/Engine.Persistence.Tests -c Release; affected Engine.Simulation.Tests, Engine.Gameplay.Tests, Engine.Planning.Tests, Engine.Navigation.Tests, and other greenfield durable suites by change impact. Broad core hooks likely justify running all eight existing projects once if affected; explicitly report exact commands/counts and exclusions. Repeat targeted concurrency-sensitive tests only as justified. Use existing benchmark project/command (document exact selected fixture/filters); no new universal runner. Regenerate no asset artifacts. Report completion and known limits, update ledger and operative contracts. No historical green count substitutes for changed inputs.

### Execution and verification feasibility

Configured baseline AI executor GPT-5.6 Luna per profile; execution may use alternate AI on shared Windows x64 development machine as owner chooses. Documented net10.0 SDK, direct native Windows commands, TUnit and pinned Microsoft.Data.Sqlite 10.0.16 with bundled e_sqlite3, existing child process tests. Prior PR #51 PRE-01 checked native load, process termination/reopen, exclusive lock, VACUUM INTO and MoveFileExW; reported solution and 80 persistence tests; SP1 measured on same class of Windows host. Historical checked by implementers, not rerun by planner. Routine preflight PRE-01 recheck current checkout/SDK/dependency/native file behavior before rework; if missing use existing authorized Windows machine/SDK and compatible pinned bundle already available per repo, otherwise report blocker, no host provisioning or substitute Linux/structural-only evidence. Native tests only disposable local files; execution and verification feasible from existing repo checkout. Linux/NativeAOT and power-loss qualification deferred; no packaging goal. Shared timing not hard threshold. No human-review gate.

### Important risks and implementation order

Preserve gameplay authority and independent author composition. Highest risks: clearing dirty before successful handoff, missing allocator or clock work, writer touching live metadata or holding gate over I/O, failure acknowledgment racing with newer marks, duplicate/foreign IDs aliasing across worlds, malformed bounded parsing, replacing active database/incorrect point, accidental blanket map hash, lost legitimate activity recoverability, unbounded capacity after outliers. The checks above discriminate these rather than merely show a round-trip works.

Suggested order: (1) real preflight and identify reusable code/test seams; (2) flags, raw record capture, failure ownership with oracle; (3) schema/encoder, worker and transaction; (4) initial baseline and explicit session lifecycle/file ownership, tests; (5) streamed restore/compatibility and integration; (6) diagnostics/performance/validation and documentation. Can reorganize, maintain truthful ledger; no artificial stage approvals. No requirement to preserve intermediate old test behavior for intentionally removed mechanisms.

## Documentation and other obligations

Reconcile docs/greenfield/persistence.md (primary operative contract), simulation.md, temporal-execution.md, capability-composition.md, activity-execution.md, navigation.md, terrain-content.md, relationships.md, coordination.md, needs.md, inventory.md, decision-making.md, engineering.md and any affected index/contract (inspect actual references). Remove fixed-range blocks, ordinary disk hold, blanket geometry hashing, old Stream budget/Buffer options and false completion claims. Preserve other milestones' behavior, real authored declaration guidance, compatible identity/continuation rules and original scope exclusions. Document commands, error codes, host API example, file ownership, exact compatibility policy, measured resource trade-offs, deferred platform qualifications. Research index and historical findings remain non-authoritative; update milestone index and completion note only on actual delivery.

## Focused correction C1 — planner review of c84c5d8 (2027-01-02)

**Disposition: corrections required.** The delivered architecture, measured key-order traversal choice, logical SQLite record format, recovery model and P1–P8/R01–R08 contracts stand. Prior completion note and valid checks remain historical evidence for unchanged behavior; do not redo SP1, introduce speculative traversal or storage optimization, or replace the accepted architecture. The findings below repair existing requirements, not a scope amendment.

### F01 — Recovery supersession must never delete a named save (high)

**Defect:** `PersistenceSession.Take` accepts any `SavedFile` with matching session and point; `Writer.Supersede` later deletes it. A named save returned by Inspect can therefore be passed as `replaces` and be deleted after the new baseline commits, contrary to P5. AC-06C/AC-12E.

**Repair:** Before acquiring ownership or changing the world, verify that the replacement input identifies an eligible, committed abandoned recovery in the supported recovery namespace, not a named save or ambiguous/unsupported path; revalidate its session/point under the existing exclusive lease before supersession. Refuse with a structured issue and leave the world and both files untouched on rejection. Use existing recovery identity/ownership rules, no generalized filesystem identity service or new save-format requirement. Do not require old and new recovery directories to coincide.

**Verification:** With a disposable named save produced by the real API, load it and call Attach with that inspected named file as replaces; refusal, unchanged named bytes and loadable original state, no tracking left attached, normal gameplay and valid subsequent attach. Also retain the existing abandoned-recovery replacement and live-session refusal tests.

### F02 — Ambiguous commit must not bypass backoff or shutdown (medium–high)

**Defect:** `Writer.Resolve` immediately continues after a successful Reopen even when reading the point keeps failing. This bypasses unresolved state publication, backoff and the stopping check; the worker can repeatedly reopen and prevent orderly shutdown even when all individual operations return. AC-06D/AC-06B.1/AC-07D/AC-12B.

**Repair:** Make commit resolution a bounded attempt per retry cycle, including reopening as necessary, followed by one common unresolved path when the committed point is still unknown. Expose `file.unresolved`, wait with capped backoff without holding the gate over I/O and honor stop promptly between returning I/O operations. Keep the outstanding batch and captured keys owned and no further database writes or capture publication while the outcome is unresolved. When readable, reconcile only the verified prior or selected point, acknowledge metadata exactly once if committed, otherwise union captured keys back with later changes before releasing the slot. Neither ordinary advancement nor writes are blocked by resolution. Existing intentional explicit-save pin and timeout semantics remain. No guarantee to interrupt a genuinely hung OS call.

**Verification:** Deterministic fault injection at the commit-outcome read/reopen seam, not only a throw after COMMIT. Exercise read repeatedly failing despite reopen succeeding: observable issue, bounded retry frequency, no overtaking capture, continued ordinary advancement and newer writes. Restore readability, establish whether selected or prior point actually committed and verify subsequent recovery with independent state oracle, including overlapping dirty keys and metadata; test both outcomes where feasible using the existing transaction injection seams. Separate persistent-unreadability case: End/Dispose exits when operations return, does not claim a save success, and releases pause/ownership according to P5. Retain the existing readable-ambiguity test.

### F03 — Validate logical invariants of restored records (medium–high)

**Defect:** `Load.cs` (ReadRequestSlots/Record/Translation.Fields) validates lengths and generations but bypasses normal scheduling checks and copies enum values without checking semantics. A checksum-valid malformed file can restore due work at/before the purported settled instant; duplicate insertion numbers within a queue are not checked. AC-12H/P4/P6.

**Repair:** Validate request due instants against the settled-point guarantee for scheduled queues (use actual coordinator/work-source semantics rather than inventing rules for inert data); reject duplicate insertion identities within a queue, retain legitimate distinct ordering. Ensure a successfully loaded world represents a settled point. Validate persisted enum values where the stored type has a defined legal representation, preserving legitimate flags combinations, sentinels and explicitly supported authored representations; distinguish schema compatibility from value validity. Do not require blanket Enum.IsDefined for every value, introduce game rules or discard/repair malformed state. Report actionable structured file.damaged/state.invalid issues, preserve original files and running worlds. Follow existing author/type contracts, no new migration or general validation framework.

**Verification:** Add focused real SQLite tamper regressions with recomputed CRC for impossible due time, duplicate insertion numbers and an invalid value in a representative closed enum, along with valid flags/sentinels where applicable. Assert structured refusal, unchanged source, and valid fresh-world continuation including request order. Existing malformed/round-trip/compatibility/continuation checks remain.

### F04 — Complete allocation and ownership evidence (medium)

**Defect:** `MemoryTests.Least` stops on the first zero allocation sample or selects the minimum, contrary to P8's explicit no-minimum-only evidence. AC-10A/AC-10B.1/AC-12I are not established by that helper. AC-12E was marked done with an in-process held-file stand-in rather than the required competing independent publishers.

**Repair and verification:**
- Replace minimum/early-exit allocation acceptance with fixed, adequately warmed repeated samples of actual detached and attached mutation and capture/encoding/writer workload. Report sample count, operation count, totals/distribution and recurring bytes; include worker thread. If shared runtime/executor noise is material, characterize it with a controlled baseline or controlled isolated disposable harness, distinguish incidental thread/runtime costs from actual persistence allocations, and state limits. No cherry-picking or masking recurring allocations; investigate and fix persistence-attributable recurring allocations at established capacity. No new wall-time threshold, no requirement to rerun unrelated full timing matrix.
- Use the existing native child-process mechanism: two independent actual sessions publish to the same disposable destination. Hold the first after acquiring its destination ownership (deterministic barrier), attempt the second and verify serialized or structured refusal, unchanged checked file until legitimate publication, correct final selected point, no cross-session temp cleanup or lock-file interference. Verify follow-up successful publication after release. Preserve local Windows supported-path boundary and existing alias tests; no SUBST/link-race or power-loss qualification added.

### Focused completion

Reconcile reopened ledger obligations against C1 with actual evidence; no new IDs. Run Release build and the complete persistence suite on Windows, affected durable suites by actual change impact (especially Simulation if core scheduling/restore hooks change); repeat prior broad verification only where invalidated, record exact commands/results and revised allocation measurements. Sync operative persistence documentation (correct limitations and claims, named replacement refusal) and other contracts only where changed; retain historical rework results distinguished from correction. No new research or additional planning gate. Return the existing PR for planner review; do not merge.

## Completion note

### Historical rework delivery (before C1)

Rework delivered 2027-01-02 on PR #51, from planning baseline `1f25987d`, and returned for planner review. Nothing is merged. The implementation at `4d49d034` and its results are not used as evidence; its persistence code was replaced.

**Checks, Windows x64, .NET SDK 10.0.404, from `engine/`.**

- Preflight at the baseline before any change: `dotnet build -c Release Engine.slnx` without warnings or errors; `Engine.Persistence.Tests` 80/80, which includes the native SQLite load, a killed writing child, the exclusive lock, `VACUUM INTO` and `MoveFileExW`.
- After the rework: `dotnet build -c Release Engine.slnx` 0 warnings, 0 errors. `dotnet test --project tests/<name> -c Release` for each of the eight projects: Persistence 116/116, Simulation 358/358, Gameplay 197/197, Navigation 251/251, Planning 89/89, Search 26/26, Multimedia 141/141, Viewer 52/52.
- Measurements: `dotnet run -c Release --project benchmarks/Engine.Benchmarks -- persistence`, one run; results in the [persistence contract](../greenfield/persistence.md#memory-and-cost). Direct process-wide measurement was used instead of BenchmarkDotNet, because one operation spans the host and the writer thread.

**Decisions and deviations.**

- Traversal is by key only. It is 30 times cheaper than a slot walk for 200 changed of 1M, and about 4.7 times slower (67 against 14 ms) when every row of a fragmented 1M store is dirty. No crossover was added.
- 16 buffer segments (1 MiB) are allocated at `Attach`; the release policy is in the contract.
- The save format is version 2. Files of the unaccepted implementation are refused (`file.format`).
- A save that waits behind a write which then fails is failed with that error.
- `NavigationService` and the perception example no longer declare geometry hashes. No coordinate fact beyond context names is declared: no authored value that would change the meaning of a stored position exists.
- Destinations are refused more broadly than strictly needed (for example any `~1` name and any name containing `.recovery`).

**Limits and unverified cases.**

- Disk cost of scattered changes follows SQLite pages: 200 scattered changed records of 100k wrote about 1 MB.
- A load takes several times the memory it leaves behind while it runs (296 MB against 67 MB for 1M rows).
- The branch in which a failed `COMMIT` cannot be read back (`file.unresolved`) is not exercised by a test; the readable outcome is.
- Two publishers of one destination are shown with a held lock file in one process, not with two running games. Aliases made by `SUBST` drives or by changing links during a save are not covered.
- A checksum-valid file may state a large sequence capacity within the format's classes; running out of memory is reported as an issue.
- Linux, NativeAOT and power loss are not qualified.

**Planner disposition 2027-01-02 (C1):** review of `c84c5d878532a27751a0a2f6271eea87d549397f` found F01–F04 above. Previous completion claims are not acceptance; affected obligations reopened for targeted correction. No corrective production work or tests by planner.

### C1 correction delivered 2027-01-02

From the authorized baseline `9580c166`, returned for planner review. Nothing is merged. Changes are confined to `Engine.Persistence`, its tests and documentation; the architecture, file format and traversal are unchanged.

- **F01.** `replaces` must be named `{session}.recovery` after the session it holds, without links, and hold a readable point; session and point are checked again under its lease. Anything else is refused with `file.replace` before a file is held or the world changes.
- **F02.** One read, with at most one reopen, per retry; then `file.unresolved`, a wait doubling from 1 s to 30 s that stopping ends, and the next attempt.
- **F03.** A load refuses requests due at or before the saved instant, repeated insertion numbers within a queue, and enum values the type does not define (rules in the [contract](../greenfield/persistence.md#status-and-codes)).
- **F04.** Minimum-of-rounds allocation check replaced by fixed samples in an isolated process; two-process publisher test added.

**Checks, Windows x64, .NET SDK 10.0.404, from `engine/`.**

- `dotnet build -c Release Engine.slnx`: 0 warnings, 0 errors.
- `dotnet test --project tests/Engine.Persistence.Tests -c Release`: 137/137, three consecutive runs.
- The new tests against the `9580c166` sources (with probe points added for F02): F01 4 of 5 fail (the fifth is the legitimate replacement), F03 8 of 9 fail (the ninth holds legal values), F02 the backoff case fails and the run does not finish.
- Allocation: measuring and writer threads 0 bytes; the process had 0 to 5 nonzero samples of 200 (at most 2 KB each), also without a session, and the idle control 3 to 4 (at most 768 bytes). These are not attributed further; an allocation on another thread recurring less than about once in a hundred operations would not be distinguished.
- Other suites and the measurement run were not repeated: no source they cover changed. Load times in the contract were measured before the added value checks.

**Limitations that change.** The two statements above that the unreadable commit outcome and two running publishers are not exercised no longer apply; the injection is at the read and reopen seam, not a real storage failure. A file that someone renames by hand to the exact recovery name of its session is taken for a recovery file. `SUBST` aliases, link changes during a save, Linux, NativeAOT and power loss remain unqualified.


### Final planner acceptance — 2027-01-02

C1 delivery at `5eed4a7845980e2e9e08ef6272303be5669f093e` accepted after source, ledger and evidence review. F01–F04 are resolved: recovery-only replacement, bounded/stoppable unresolved-commit handling, restore invariant validation, and fixed-sample allocation plus independent-process publication evidence. All 64 effective obligations are done; 13 superseded obligations remain historical. The original implementation at `4d49d034` is not accepted. The owner authorized documentation synchronization and merge of PR #51; the implementation-only handoff instruction not to merge applied to the executor, not this closeout.

The executor reported a clean Windows x64 Release build, 137/137 persistence tests on each of three C1 runs, and the previous 1,230/1,230 across eight suites at rework delivery (not a new full-suite result at C1). The seven unaffected suites and the timing run were not repeated. The planner reviewed the evidence and sources, not an independent Windows execution. The C1 qualifications above remain, including limited filesystem alias scope, fault injection rather than physical storage outage, pre-C1 load timing, rare unclassified process allocations, and unqualified Linux/NativeAOT/power-loss behavior. No further implementation correction or research is required for M073. This is milestone acceptance, not release qualification.
