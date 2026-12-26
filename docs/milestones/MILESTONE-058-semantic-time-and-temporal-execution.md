# Milestone — Semantic time and temporal execution

**ID:** M058
**State:** complete
**Type:** feature

## Implementation responsibility

You own delivery of this milestone as a whole. It contains the condensed results of earlier planning: product intent, project knowledge, design rationale, findings, assumptions and expected outcomes. Use that context to think independently, investigate, experiment and adapt. Planning is informed guidance, not an infallible implementation script. Choose the technical approach that best achieves the intended outcomes within actual project constraints; explain consequential choices and discoveries for review and future planning. Continue useful work through difficulties and checkpoints; seek owner clarification only when progress genuinely needs information, authorization or a product decision you cannot reasonably establish. You do not need a live planner session.

## Goal and target capability

Advance a headless M056 simulation through one authoritative semantic timeline, executing independent periodic systems and discrete scheduled requests with shared state, atomicity, observation and concurrency authority. Support real-time host requests, accelerated advancement and DES-only jumps without an engine-owned wall-clock loop. Owner approved the simplified architecture on 2026-12-26: do not introduce speculative concurrency infrastructure.

## Architecture and invariants

Authority: [greenfield engineering](../greenfield/engineering.md), [simulation](../greenfield/simulation.md), [performance](../greenfield/performance.md), [validation](../greenfield/validation.md). Base includes accepted M056 merge 90ac0d9. Work in Engine.Simulation and existing headless tests/benchmarks. No legacy or multimedia dependency.

- Extend existing SimulationInstant(long Ticks) with typed SimulationDuration, canonical integer microseconds, checked arithmetic and explicit unit conversions. World origin zero, monotonic nonnegative clock, no calendar. Standalone worlds retain explicit ExecutionStamp usage; coordinated worlds reject arbitrary timestamp or direct admission bypass. Coordinator owns admission of host gameplay requests at current time and prevents concurrent advancement/host submissions from racing clock transitions. Synchronous boundaries only; no AsyncLocal, tasks for operation continuations or OS timers. Preserve M056 same-thread reentry and independent external admission semantics in standalone mode.
- Independent periodic schedules have positive intervals, explicit first due time/phase and semantic dependencies. Fixed-step executes every due occurrence; elapsed-time mode supplies actual duration since last successful update, and may coalesce only under explicit author policy that respects causal boundaries. Default execute due occurrences; never infer that skipping is safe. Anchor recurring due times to phase, not completion. No universal tick or implicit catch-up dropping.
- Typed reusable request records and generational world-owned handles. Due instant, operation definition identity, typed immutable/value arguments, correlation and ordering metadata. Reject past times, stale/foreign handles and invalid access without partial effects. Indexed binary min-heap recommended for O(log n) cancellation/reschedule and O(1) peek; record authority separate from heap arrangement. No per-request closure or permanent completed-request history. No persistence implementation.
- Simplification is binding: use ordinary M056 store-level access for scheduling mutation; operations touching the same request store may serialize, unrelated operations must remain eligible for parallelism. No partitioned heaps, new access model, lock-free queue, concurrent publication protocol or generalized transaction participant framework. A specialized engine-owned Store and journal are recommended. Frame.Claimed and CheckKey enforce access; Frame.JournalFor/Pooled/Activate currently specialize Journal<T>; Frame.Commit calls Prepare then Deliver then non-failing Publish, Rollback restores state, Settle clears pooled journals. Extend only as needed. Reserve capacity before fallible mutation; undo request records and index membership without failure; generation reuse must not resurrect stale handles, including rejected creations. Prepare evidence before publication; scheduling changes and gameplay effects share commit identity and semantic stamp. No observer-triggered authoritative work or manual compensation. Pending inspection respects admission and never exposes staged changes. Exact scoped scheduling transitions and outcomes distinguish net no-op, rejection and committed changes; do not retain detailed evidence when unobserved.
- Advance to earliest due periodic or request boundary, process eligible work then repeat. Same-instant newly scheduled work becomes eligible in a subsequent wave. Explicit semantic ordering for dependent/conflicting gameplay; independent work may overlap. Define stable tie-break for requests whose order matters; do not use worker arrival as gameplay priority. Dispatch boundary is explicit: pending cancellation/reschedule succeeds, dispatched work cannot be retroactively cancelled; skipped/not-dispatched work remains pending. Reject cycles or bound same-instant work with clear diagnostics. Do not silently drop due work.
- Reuse existing ExecutionBatch for recurring work; dynamic due-work collection with reusable typed execution slots and existing AdmissionGate, Frame pool, worker dispatch and access enforcement. Existing batch nodes have readonly operation identity and cached graph ordering; Add/Sort allocate. Avoid rebuilding graphs per event or creating a second scheduler. Explicit temporal ordering boundaries rather than generalized dynamic dependency graphs. Adapt implementation if evidence warrants within these constraints.
- Request outcomes pending/dispatched/completed/rejected/faulted/cancelled, not mandatory permanent objects. Normal gameplay rejection distinct from unexpected failure. Unexpected fault stops advancement at current boundary after dispatched independent work settles; retain pending work, report fault, require explicit host handling before further advancement, no implicit retry or global rollback. Already committed immediate effects remain factual. Periodic failure must not silently advance its schedule or retry partial effects; document explicit recovery. No semantic time advancement while paused (host withholds advancement); bounded advancement reports reached instant and remaining due work, including incomplete same-instant waves, without skipping. Host wall-time scaling is outside core; demonstrate direct headless advancement.
- Preserve all M056 F01–F05 and ALC-01 guarantees, immutable access declarations, no writable alias bypass, exact observations, serial/parallel semantics and thread-local reentry protection. No broad rewrite. Source-integrated API additions allowed; explain necessary changes to existing semantic stamp consumers.

## Pre-readiness review — clarified technical contract (2026-12-26)

These clarifications supersede ambiguous wording above; no new material obligation or subsystem.

- R01: periodic elapsed mode receives duration since its last successful occurrence (first baseline explicitly configured). Execute every due occurrence by default. An explicitly authored longer elapsed interval is sufficient for M058; no automatic coalescing, generalized causal-boundary discovery or skip policy framework is required. Any author-selected interval must respect domain semantics. Fixed-step and elapsed-time modes can share the same periodic scheduling mechanism.
- R02: configure coordinated versus standalone authority before gameplay starts; no runtime switching required. Audit public Setup, Execute and Run plus internal admission and administrative paths. Coordinated host operations use current stamp through the coordinator; setup only at initialization or controlled current-time boundary. Serialize host advancement/submission at coordinator boundary; internal worker admission must not reacquire that host lock. Reject direct reentry before waiting, preserve permitted observer unsubscribe. No async descendant detection. Inspect committed clock and pending state at safe boundaries; no arbitrary timestamp injection.
- R03/R04: simple ordered groups/waves, explicit author ordering between periodic systems and request kinds where needed; stable insertion sequence for otherwise unordered conflicting requests (reschedule tie behavior documented). Independent operations may share a group; conflicting operations must not race for semantic priority. Freeze selected group and mark its requests dispatched before submitting it; pending requests outside group remain cancellable/reschedulable. Newly due same-instant work enters a later wave. Do not select work across an explicit predecessor boundary. If a selected node never starts because of failure, restore its pending status and original ordering; do not report completion. No arbitrary per-request dynamic dependency DAG required. Test cancellation of a pending later-group request versus dispatched same-group request and fault with unstarted work.
- R05: fault result identifies instant, failed occurrence/request and remaining work; dispatched independent operations settle. Explicit host acknowledgement permits continuation without automatic replay of failed work. Failed periodic occurrence is explicitly disposed/skipped by acknowledgement before advancing to its next phase-anchored due time; elapsed baseline remains last successful occurrence. Normal gameplay rejection consumes the occurrence without faulting coordinator; distinguish rejection from success and unexpected exception through a typed outcome convention, not exception-message parsing. No retry/recovery workflow infrastructure. Verify a committed immediate effect is not repeated on resume.
- R06: narrow specialized Journal integration; existing Prepare/Deliver/Publish/Rollback ordering remains authoritative. Recommended undo seed: record prior request state on first touch, keep heap consistent under structural claim, reserve all needed capacity before mutation, restore prior membership/due/order without allocation or fallible callbacks. Aborted new handles never become valid again. Use stable typed request definition/payload storage, not boxed per-event objects. Existing MutationRecord field descriptors and filters may need narrow extension to represent scheduling fields and generation identity; preserve detached exact before/after evidence and same commit identity, no separate observer bus. Dispatch bookkeeping must not require every executing request to hold request-store structural access throughout its body; select/settle at coordinator boundaries, only actual schedule mutation claims the store. Validate overlap of independent due operations that do not modify schedule.
- R07: explicit positive work/group budget, checked at safe completed group boundaries; group size bounded by remaining budget or documented group-granularity overshoot. Preserve wave membership/order across bounded calls; no time advancement past outstanding due work. Same-instant runaway limit must persist across bounded calls at the same instant, report rather than discard work. No wall-clock interruption, cancellation token or asynchronous continuation. Host pause means no advancement request, not a second clock.

Verification additions: check all public stamp bypass paths, coordinator host submission vs advancement with controlled rendezvous, callback reentry before lock wait, equal-time conflicting requests with reversed worker arrival, cancellation boundaries, resume after fault with unstarted work, repeated small-budget same-instant runaway. Test periodic first elapsed baseline and phase after rejected/faulted occurrence. These are discriminating durable checks, not a mandatory test-per-ID matrix.

## Scope and exclusions

In scope: semantic clock, periodic and scheduled execution, atomic request lifecycle, inspection, explicit advancement and headless tests/benchmarks.
Excluded: statistical fidelity (including placeholders), automatic fidelity transitions, activity graphs, capability framework, persistence, spatial simulation, gameplay AI, calendar/seasons, renderer, host loop, new worker pool, async execution infrastructure, legacy migration and benchmark project migration.

## Acceptance and material obligations

- **AC-01:** Typed microsecond semantic time and enforced single coordinator clock authority, preserving standalone execution.
- **AC-02:** Independent phase-anchored fixed-step and explicitly authored elapsed-time periodic execution.
- **AC-03:** Typed pending requests, stable generational handles, efficient scheduling, cancellation, rescheduling and inspection.
- **AC-04:** Atomic scheduling changes with gameplay state, existing access enforcement and exact scoped observation.
- **AC-05:** Unified causal periodic/DES advancement, deterministic required ordering, same-instant waves and genuine independent parallel execution using M056.
- **AC-06:** Explicit bounded advancement, pause semantics, request outcomes and fault handling without implicit retries or lost pending work.
- **AC-07:** Durable gameplay-shaped integration and adversarial regression coverage preserving M056 contracts.
- **AC-08:** Zero recurring managed allocation in declared warmed unobserved temporal workloads, scaling and bounded retention evidence.
- **DOC-01:** Operative temporal contract, examples, commands, limitations and scoped index reconciliation.

## Execution obligation ledger

**Ledger:** .execution/M058.md. Preserve seeded IDs and truthful dispositions.

## Validation

Use real public C# integration boundaries, TUnit and existing simulation suite. Durable checks:
- Clock: fixed-step 100 ms and slower 1 s systems over 3 s, exact due stamps and counts, chunked versus single advancement equivalent for fixed-step; no drift, checked overflow, negative/past rejection, standalone stamps retained and coordinated bypass refused. Elapsed-time fixture integrates explicit elapsed duration and cannot cross a causally relevant boundary without its declared policy.
- Farm production: 10 ingredients, start consumes 3 and sets busy plus completion at +5 s; successful atomic commit yields 7 and one request; reject after scheduling or later store invariant failure yields 10, idle, no request or successful evidence. Test cancel/reschedule rollback, read-your-writes, stale/foreign handle, create/cancel net no-op, reuse and observation identity. At 4.999999 s no completion, at 5 s exactly one. Cancellation/reschedule prevents old due execution. Concurrent inspection cannot see staged records. Undeclared access poisons atomic scope even when caught.
- Zombie population: independent partitions and periodic needs/movement dependency, simultaneous requests with explicit ordering, rendezvous proves actual overlap without sleeps, conflicting scheduling mutations serialize while unrelated work overlaps. Serial/parallel compare semantic invariants not incidental trace order. Newly scheduled same-instant work runs later wave; bounded advancement resumes without duplicates; runaway same-time work reports diagnostic.
- Remote clone production: DES-only large jump visits due instants not empty ticks; mixed periodic work cannot be skipped; churn against independent sorted reference model for schedule/cancel/reschedule and stale handles. Fault after committed immediate effect preserves fact, stops clock, leaves undispatched requests pending, no implicit retry; normal rejection distinct. Test explicit recovery and pause/no advance.
- Run affected existing M056 durable suite, including allocation and boundary tests. Retain meaningful regressions, not temporary diagnostic experiments. No native multimedia qualification unless affected.
- BenchmarkDotNet Release MemoryDiagnoser, existing Engine.Simulation.Benchmarks (headless isolation), periodic-only, schedule/execute, cancel/reschedule, mixed periodic/DES and concurrent due-work execution. Representative pending counts 1k/10k/100k; warm capacities, separate fixture setup, verify results. Zero recurring managed allocations on warmed unobserved periodic advancement, scheduling churn and reusable due execution within established capacity; count workers via process-wide isolated workload measurement. Report any necessary exception for planner approval, not unilateral acceptance. Measure live/reserved memory, slot/index counts and repeated bounded-population churn to distinguish high-water capacity from leaks; no unbounded history. Sustained mixed workload (e.g. 60 s after warmup) reports bytes per advancement/request, total allocations, retained heap/capacity and diagnostic timings/GC. Shared-machine timing not acceptance threshold. No cold-start requirement.

**Execution and verification feasibility:** configured baseline GPT-5.6 Luna, Windows development locus, .NET 10, direct dotnet commands, existing TUnit and BenchmarkDotNet projects; M056 combined build and 206 tests previously passed on implementation host. No new package, external service, native device or persistent host change required. Inspect existing project commands and use focused Release build/test/benchmark; full greenfield solution build where available, focused simulation projects if unrelated native tooling blocks. Report exact commands and unavailable prerequisites, do not claim unrun checks. Current planner has source access but no independent SDK execution. 

**Important risks:** queue/index divergence on rollback, handle resurrection, clock bypass/races, lost or duplicate due work, same-time livelock, accidental global serialization, allocations from dynamic node construction, observer evidence divergence, fault retries. Use discriminating checks above; investigate targeted defects rather than build generic infrastructure.

**Deferred to release:** Linux, NativeAOT and controlled timing/GC qualification; no additional native or human review gate.

## Documentation and other obligations

Add operative temporal execution contract under docs/greenfield and link from simulation/engineering and architecture/spec indexes as appropriate. Record time units, API examples, access and atomicity, ordering, cancellation/fault/advance semantics, performance evidence and limitations. Update milestone index and ledger; preserve concurrent M057 work during consolidation. No ZIP or package transport.

## Planner readiness decision

2026-12-26: R01–R07 resolved in the reviewed contract. Nine acceptance IDs match the seeded pending ledger. Source integration and existing Windows headless verification route reviewed; no new dependencies or unresolved product-intent decisions. Implementation experiments remain authorized within the simplified architecture. Ready for disconnected execution; no implementation or verification results claimed.

## Completion note

Delivered for planner review 2026-12-26 on branch `claude/M058-semantic-time-and-temporal-execution` from approved revision `65f9a95`. Code revision `461f90e`. Operative contract: [temporal execution](../greenfield/temporal-execution.md). **AC-08 is incomplete:** see the first finding.

**Validation** (Windows 11, .NET SDK 10.0.404, from `engine/`):

| Check | Result |
|---|---|
| `dotnet build -c Release Engine.slnx` | 0 warnings, 0 errors |
| `dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release` | 144/144, none skipped (92 before this milestone) |
| Same suite repeated 15 times without rebuild | no failure |
| `... -- temporal --seconds 60` | serial 0 B; parallel 288 B in total; no collections; heap and slot counts unchanged |
| BenchmarkDotNet `--filter '*Temporal*'` | **stopped at the owner's direction after 13 of 25 cases; not recorded** |

Not run: multimedia tests (no multimedia file changed), the M056 benchmarks and its sustained workload, Linux, NativeAOT, controlled timing or GC qualification.

**Findings and limitations for review**

1. **Scaling evidence is missing.** The required `MemoryDiagnoser` matrix at 1k/10k/100k pending did not complete and is not claimed. The 13 cases finished before the stop (cancel/reschedule, concurrent, mixed) showed no recurring allocation, at most 32 B in total in one case; periodic-only and schedule/execute did not finish. This partial log is not acceptance evidence. Allocation is otherwise shown by tests at 64 pending and the sustained run at 10,000.
2. Recurring periodic work does not run through `ExecutionBatch`. A batch runs all its nodes, while the due set changes per instant and periodic and requested work of one group must be able to overlap. Both use reusable dispatch slots over the same admission gate, frame pool and thread pool. `ExecutionBatch` changed only to share the admitted work interface.
3. Deterministic order among conflicting items rests on the admission gate's first-come rule and in-order submission. No dependency graph was added.
4. The work budget is checked between groups, which are never split (the documented overshoot option of R07).
5. Every selected item starts, so R04's restoration of unstarted selected work has no case; work of later groups stays pending.
6. Predecessors must exist when a source is registered, which excludes cycles by construction.
7. Memory keeps high water marks: the largest group sizes selection buffers, and at most `max(16, 4 * processors)` items are admitted or queued at once, so a free item can wait behind earlier conflicting ones.
8. Changes to M056 types: `MutationKind` gained six values and `MutationRecord` a `Request` property, so an unrestricted filter now also selects request records; `AccessSet` accepts `Structure` on a request queue; the M056 test listing public `ref struct`s includes the two request views.

## Planner correction — 2026-12-26 (review of 143c1a0)

Required before acceptance. Preserve existing nine obligations; this amendment supersedes the original exhaustive benchmark execution requirement and clarifies failure semantics.

- F01 (AC-03/04): remove public unprotected RequestQueue.TryPeek access (internal or explicit internal interface implementation). All public authoritative inspection must use existing admitted context/coordinator. Verify no public raw heap read bypass; staged changes remain invisible externally.
- F02 (AC-01): a world with committed pre-coordination setup at a nonzero stamp must not subsequently acquire a zero-origin coordinator. Preserve standalone arbitrary stamps and unstamped initial construction; enforce the choice under existing exclusive admission. Do not silently rewrite history. Test positive and negative nonzero setup stamps, zero setup, and existing coordinated bypass protections.
- F03 (AC-05/06): unexpected failure must not cause later conflicting work to execute. Prefer a simple deterministic conflict-free dispatch grouping using existing AccessSet conflict checks and stable submission order, rather than cancellation of admitted workers or a new dependency scheduler. Preserve semantic ordering across conflicts and explicit predecessor levels, same-wave eligibility and cancellation boundaries; independent already dispatched work may settle. Unstarted requests remain pending with original due/order/identity, periodic occurrences remain due; no replay of failed work after acknowledgement. If changing group selection, ensure later conflicting items cannot overtake earlier pending conflicts and same-instant newly scheduled work remains next-wave. Verify serial and parallel with a failing request committing an immediate effect, a later conflicting request and independent work; fault stops later conflicting work, acknowledgement resumes exactly once. Update documentation to reflect actual dispatch boundaries. No new recovery framework.
- AC-08 revised: retain benchmark implementations; mandatory execution is at most five representative BDN MemoryDiagnoser cases (one per workload shape, select a single representative parameter combination each; use short measurement configuration suitable for allocations). Direct warmed process-wide allocation and retained storage/capacity checks at 1k/10k/100k pending requests, including bounded churn and representative mixed execution, are sufficient scaling evidence. Report exact population, operations, bytes and capacity; no timing acceptance thresholds. Reuse completed 60-second evidence if affected paths unchanged; otherwise repeat only affected representative sustained workload. No full 25-case matrix. Focused regression tests then one full simulation Release suite; repeat only specific concurrency-sensitive tests when justified by an identified risk. No blanket 15 repetitions, no unrelated multimedia tests. Record actual commands/results and any missing evidence. Preserve zero recurring allocation requirement; do not weaken correctness tests to reduce runtime.

Planner review required after correction; do not merge.

## Correction record — 2026-12-26

F01–F03 resolved; the findings above that they supersede are 1 (scaling evidence), 3 (ordering) and the last clause of 7 (waiting behind conflicts).

- **F01.** `RequestQueue<TArgs>.TryPeek` is no longer public; the queue declares no public member. `Require` on a queue still runs under exclusive admission over committed requests.
- **F02.** A world records a setup that committed away from instant zero, inside that setup's exclusive admission, and then refuses `Coordinate` with `time.started`. A setup with no net effect or a rejected one records nothing.
- **F03.** A level is now dispatched in conflict free groups chosen with `AccessSet.ConflictsWith` in the stable source and request order; a blocked item still claims its access against later ones. No cancellation of admitted work, scheduler or recovery mechanism was added. Consequences: a handler that conflicts with itself takes one request per group, a running handler can now also cancel or reschedule a request of its own level that waits behind a conflict, and a group's slowest item delays the next group.

**Validation** (from `engine/`):

| Check | Result |
|---|---|
| `dotnet build -c Release Engine.slnx` | 0 warnings, 0 errors |
| `dotnet test ... -c Release -- --treenode-filter "/*/*/Temporal*/*"` after the fixes | 58/58 |
| Complete simulation Release suite, once | 150/150, none skipped |
| `-- temporal-scaling` at 1,000 / 10,000 / 100,000 pending | at most 1,512 B per 5,000 advancements; slots and capacity unchanged |
| `-- representative --filter '*Temporal*' --job short` | five cases, 0 B per op |
| `-- temporal --seconds 60`, repeated because dispatch changed | serial 0 B, parallel 288 B; no collections |

Measurements are in the [temporal contract](../greenfield/temporal-execution.md#measurements). Not run, as the correction allows or as before: the full benchmark matrix, repeated suite runs, multimedia tests, M056 benchmarks, Linux, NativeAOT, controlled timing qualification. AC-08 is met against the revised requirement. Planner review pending; not merged.

## Final planner acceptance — 2026-12-26

Corrected revision 873bacc accepted; all nine obligations complete. F01–F03 resolved. Revised validation satisfied: 150/150 simulation tests, five short BDN cases 0 B/op, stable storage scaling and sustained 0/288 B total. No allocation exception. No further implementation iteration required. Planner reviewed evidence without independent execution.

## Branch reconciliation — 2026-12-26

Merged `planning/2026-12-10-game-led-engine-pivot` at `7a354ef` (includes M057 and A01) into this branch at accepted revision `a598521`. Only `docs/MILESTONES.md` was changed on both sides; its conflict was resolved by keeping M057 and M058, both Complete. Compared with their own side, the 322 files changed only by the target and the 33 changed only by this branch are identical in the merge, including the greenfield engineering, performance and validation guidance.

`dotnet restore Engine.slnx` and `dotnet build -c Release --no-restore --no-incremental Engine.slnx` (from `engine/`, SDK 10.0.404, Windows 11): all 8 projects built, 0 warnings, 0 errors. As directed, no tests, benchmarks or sustained measurements were run on the combined tree.
