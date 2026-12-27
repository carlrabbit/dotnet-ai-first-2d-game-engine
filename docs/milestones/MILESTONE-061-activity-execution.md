# Milestone — Activity execution

**ID:** M061
**State:** complete
**Type:** feature

## Implementation responsibility

You own delivery of this milestone as a whole. It contains the condensed results of earlier planning: product intent, project knowledge, design rationale, findings, assumptions and expected outcomes. Use that context to think independently, investigate, experiment and adapt. Planning is informed guidance, not an infallible implementation script. Choose the technical approach that best achieves the intended outcomes within actual project constraints; explain consequential choices and discoveries for review and future planning. Continue useful work through difficulties and checkpoints; seek owner clarification only when progress genuinely needs information, authorization or a product decision you cannot reasonably establish. You do not need a live planner session.

## Goal and target capability

Character-bound gameplay work progresses through inspectable typed C# activity graphs in semantic time, using the same operations as direct gameplay. Interruptible work retains committed domain effects; independent world processes continue independently. Deliver a coherent reusable gameplay-layer subsystem with real headless examples, not a workflow engine or autonomous planner.

## Architecture and invariants

Authority: AGENTS.md; docs/greenfield/engineering.md, simulation.md, temporal-execution.md, capability-composition.md, performance.md and validation.md in that directory. M056/M058/M060 supply controlled unmanaged stores, nested atomic scopes, operation access descriptors, semantic clock, typed request queues and immutable definition catalogs. M059 is now complete but is not a dependency of activity execution. No legacy migration. Prefer Engine.Gameplay and existing Examples/test projects; a new project only for a genuine dependency boundary. Core changes require a demonstrated concrete gap, not speculative infrastructure.

### Definitions and continuation

Construct shared immutable executable graphs in ordinary typed C#. Support sequence, command, query/binding, predicate/branch, progressing repetition, timed wait, condition wait, reusable subactivity, structured fork/join and explicit cleanup. Actual typed operations and authored semantics are the source of discovery. Validate malformed graphs, missing references, incompatible bindings and recursive subactivity calls before execution. No arbitrary jumps or recursive call stack. Recommended flattening into immutable node tables and statically assigned call-site/branch slots. No mandated DSL syntax or compiler.

One root character-bound activity per actor; starting another requires terminal settlement of the first. Suspension retains the root, not a stack of suspended roots. Parameters, meaningful local values, definition/node identity, branch state, waits, lifecycle and cleanup obligations are authoritative typed records; no managed blackboard, hidden mutable execution stack or async state machine. Existing component stores support unmanaged records; dense stores have predefined address layouts. Schema rejects inline arrays, fixed buffers and explicit overlapping layouts. Prefer graph-specific typed binding records and statically structured frame slots using existing stores; exact layout is reversible implementation choice. Avoid per-transition entity creation, universal variant store, arbitrary global graph complexity limit and custom allocator. Definition identity must be resolvable to stable authored names for future persistence; actual persistence excluded.

### Progression and failures

A semantic step's effects and continuation advancement commit together under existing context.Atomic. Invoke typed operations with parent's transitive access; nested rejection poisons outer scope. Settle rejected step before a separate admitted atomic failure/cleanup transition; no savepoints. Do not wrap entire activity in one transaction. Committed earlier steps survive interruption. Query operations declare read-only/no access; reuse existing access semantics, not a new sandbox. Distinguish domain refusal from technical fault: M058 consumes faulted requests, halts advancement until acknowledgement, does not retry. Preserve last committed continuation and inspectability; explicit recovery can reestablish a wakeup after repair, not automatic retry. Protect against duplicate effects after stale work or recovery. Bound immediate graph transitions per activation; yield via same-instant scheduled work, preserving coordinator budget/wave limit, never invent elapsed time.

### Waits and notifications

Use existing typed request queues and stored generational RequestHandle; handler validates current actor, continuation and handle. Time waits schedule at semantic due instant. Character-bound work retains remaining duration on suspension; world deadlines/conditions continue independently and are reevaluated on resume. Cancel/invalidate pending wakeups on suspension/cancellation; resume establishes valid new wakeups. Condition waits use authored domain-owned targeted notification where meaningful, otherwise explicit scheduled reevaluation of that waiter only. Evaluate condition and register interest atomically under compatible claims; domain transition and scheduling notification likewise atomic. Reevaluate on wakeup, not assume notification proves predicate. Remove registrations on exit, suspend, cancel or replacement; handle duplicate/stale notifications and already satisfied conditions. No global polling or observer-driven authoritative event bus; observers cannot reenter world execution. Domain owns association with interested continuations; reusable activity wakeup mechanism must not require domain to interpret graph internals. Use existing synthesis process as concrete notification integration.

### Concurrency and lifecycle

Existing coordinator handlers have static AccessSet, whole-queue structural claims, whole-store structural claims, and optional key-range reads/writes. Multiple queues alone do not eliminate shared store conflicts. Precompute access unions; prefer meaningful static execution groups with distinct queues and compatible storage/claims (disjoint predeclared ranges or distinct stores). Accept serialization within conflicting groups; demonstrate real overlap between compatible activity groups using actual admission. No per-character queue or dynamic access resolver. Structured fork/join branches progress independently in semantic time; no requirement for separate CPU threads within one root. Join after all succeed; failure cancels unfinished siblings and settles cleanup. Parent suspend/cancel applies to active branches. No detached branches.

Cleanup explicit and idempotent, retain outstanding obligations if cleanup cannot finish; no false terminal success. Domain owns claims, not a universal reservation manager. Gameplay actor removal settles cleanup before destruction, or refuses while obligations remain. Domain claims use generational actor identity; stale requests cannot affect reused actors. Trusted low-level destruction is not normal gameplay removal; no generic destruction hooks/cascades. Domain-owned processes (e.g. synthesis) are not cancelled implicitly when a character stops waiting.

### Reference examples and inspection

Zombie Survival: minimal domain-owned barricade construction progress, claim work position, repeated timed work, interruption, suspension/resumption, release; independent actors can contribute where illustrative domain permits. Farm-Punk: reuse M060 synthesis start/estimate/restock/completion, wait for the intended process outcome, prepare another ingredient in concurrent branch, reusable subactivity and collect output using semantic commands. Distinguish completion handled from successful production; avoid mistaking later unrelated machine cycles for intended process. Demonstrate cancellation after start leaves machine process running. Examples are illustrative policies, not production balance or inventory rules. No spatial/rendering dependency.

Static deterministic machine-readable graph description from actual definitions (stable IDs, typed bindings, operation references, edges, waits, cleanup); extend existing development export entry point or equivalent documented direct command. Runtime inspection via admitted reads of node, bindings, branches, waits, blockers/outcome and obligations. Expose semantic presentation context/impact points without playback dependency. No automatic arbitrary C# effect inference, universal planning or inspection server.

## Scope and exclusions

In scope: reusable activity authoring/execution, lifecycle, waits, concurrency, headless examples, discovery/inspection, durable regression and performance evidence. Out: autonomous planning, navigation, renderer/audio orchestration, actual persistence, fidelity transitions/statistical execution, general workflow/event bus/reservation framework, full crafting/inventory/construction systems, legacy compatibility, packaging.

## Acceptance and material obligations

- **AC-01:** Typed immutable executable activity graphs, structural validation and actual typed operation references.
- **AC-02:** Authoritative typed continuation, atomic command effects and continuation advancement, explicit rejection handling.
- **AC-03:** Scheduled time and condition waits, targeted domain notification without missed wakeups, bounded advancement.
- **AC-04:** Suspension, resumption, cancellation, failure, cleanup and safe actor removal.
- **AC-05:** Reusable subactivities, structured fork/join and genuinely compatible concurrent activity execution.
- **AC-06:** Headless construction and synthesis reference activities demonstrating persistent domain progress and independent processes.
- **AC-07:** Deterministic graph discovery and admitted runtime inspection, durable focused integration coverage and warmed allocation evidence.
- **DOC-01:** Operative activity authoring/execution contract, commands, limitations and scoped authority/index reconciliation.

## Execution obligation ledger

Ledger: .execution/M061.md, seeded by planner. Ready milestone authorizes implementation on the assigned branch.

## Validation

Use direct Release build of engine/Engine.slnx; focused TUnit feedback, then affected durable headless suite once. Use actual world, coordinator and operations, not mocked scheduler. Discriminating checks: invalid graph/binding/recursion; repeated successful step and late rejection after staged effects (no partial state or duplicate effects, exact scoped evidence); stale wakeups after cancellation/restart/destruction; time wait suspension preserves remaining work, world process completes independently; condition already true, notification before/after registration, duplicate/stale notification, false on reevaluation and fallback interval; bounded same-instant progression; nested reusable subactivity and fork/join with one waiting branch, failure cancels siblings, cleanup refusal retains obligation, actor removal releases or refuses; competing claims serialize and compatible groups genuinely overlap under real admission (bounded synchronization test, not timing inference); actual synthesis outcome and cancellation after start; deterministic graph export and runtime inspection match actual state. Select compact scenarios covering multiple obligations; no Cartesian matrix or routine repeated suite. Reuse accepted unaffected evidence.

Performance: designated warmed unobserved progression, scheduling/wakeup, typed binding and continuation update paths target zero recurring managed allocations; setup/definition/export/inspection may allocate. At most two short BenchmarkDotNet MemoryDiagnoser cases (representative real step and wakeup/branch progression), plus one direct warmed process-wide workload with meaningful active/waiting population (recommend 10k actors, repeated actual steps/waits/completions/cancellations; justify scale and counts). Report allocation bytes, operation counts, retained memory and continuation/queue capacities before/after steady-state churn; exclude setup, distinguish fixed overhead from recurring allocation. No hard timings on shared machine, no sustained run or broad matrix absent specific changed risk. Preserve existing durable core guarantees; run affected core tests if core changes.

Execution and verification feasibility: source APIs and existing contracts checked; documented Windows 11 shared implementation machine, .NET SDK 10.0.404, baseline GPT-5.6 Luna, existing TUnit and BenchmarkDotNet projects. Actual host not independently probed. Routine preflight dotnet --info, restore/build and inspect current solution/project references; report genuine tool blocker, continue independent work. No persistent provisioning, CI, package publication or external mutation. Headless checks require no GPU or human subjective review.

Important risks: duplicated committed effects, missed or stale wakeups, lost cleanup, hidden managed state, overbroad access, faulted request leaving stranded continuation, mistaken process ownership, unbounded same-instant loop, retained capacity growth. Validation above targets these directly.

Deferred to release: broader platform qualification (Linux/NativeAOT) and controlled timing/GC pause qualification; no new release gate.

## Documentation and other obligations

Create docs/greenfield/activity-execution.md with authoring examples, state and lifecycle semantics, access/wait/fault contracts, inspection commands, evidence and limitations. Index in SPECS/ARCHITECTURE and reconcile milestone index without losing parallel work. Update ledger and completion note. Preserve unrelated authority. Git-native planning branch; no ZIP. Implementer pushes to assigned branch after readiness, does not merge.

## Completion note

Implemented 2026-12-27; awaiting planner review. Operative contract: [activity execution](../greenfield/activity-execution.md). Evidence and status per obligation: `.execution/M061.md`.

Consequential choices:

- Graphs are flattened into node tables with static branch and slot assignment; subactivities are inlined, so there is no call stack.
- Records are attached at `Start` and only rewritten by progression, so groups with distinct stores overlap under real admission. Structural claims are limited to the wake queue during progression.
- A notification is a ticketed request scheduled in the domain's own commit; the condition is always evaluated again. No subscription registry.
- Cancellation is one atomic transition; cleanup runs as scheduled work of the same instant, one commit per release.
- Suspension retains domain claims; the reference builder keeps the work position.
- R03 adds a domain-owned synthesis receipt. `FarmSynthesis` accepts it optionally; M060 behaviour without it is unchanged.
- `Engine.Simulation` is unchanged, so its suite was not run.

Limitations and outstanding: see the contract's limitations section. Linux/NativeAOT and timing/GC qualification stay deferred to release; planner review is outstanding.

## Binding readiness clarifications — 2026-12-27

These refine the draft; where wording conflicts, these clarifications govern. No additional acceptance IDs.

### R01 — Continuation layout
Recommended concrete seed: per static execution group a sparse component store for root header, typed binding component stores and one or more ordinary unmanaged frame records in separate component stores registered once for the graph's statically assigned slots. Reuse slots across sequential/repeated calls, distinct slots for simultaneous branches. Ordinary named fields are schema-compatible; no inline arrays/fixed buffers. Add/remove at root lifecycle boundaries, reset/reuse existing slots on progression; no entity per node. A dense layout is an alternative only with explicit bounded capacity, actor generation validation and reclamation, since DenseStore is fixed-size and not entity membership. Do not build generic slot allocator or dynamic typed-value storage. Shared immutable delegates may bind typed operations at construction; no per-activation closure, reflection or boxing. Validate slot/call-site mapping and reset of reused bindings. No requirement to generate code or support arbitrary recursive graphs.

### R02 — Atomic scope ownership
The multi-step progression driver owns its outer transaction boundaries and must enter outside an active atomic scope (refuse misuse before effects). Each successful command and corresponding continuation/obligation/wait changes share one atomic scope; nested Staged and NoChange are not failures, and only the outer result is published. On rejection settle the outer scope first, then record failure and begin cleanup in a separate scope under the same admitted operation. Do not attempt to catch a poisoned scope and commit alternative effects. Public start/suspend/cancel/removal commands may compose atomic single transitions, but multi-step progression/cleanup must not promise independent commits while nested. Actor removal may require cleanup first and a separate destruction command; refuse destruction with outstanding obligations. No automatic rollback of earlier steps.

### R03 — Domain notification and process identity
Use a minimal authored association for the reference domain (e.g. one interested actor per machine if explicitly claimed by the example, or typed waiter records); no universal subscription registry. Store the intended process identity, e.g. the synthesis Pending RequestHandle captured on successful start, and an authoritative matching terminal outcome or equivalent domain-owned receipt that survives until the interested activity observes it. M060 Last/Completed alone cannot identify a particular failed or subsequent cycle. A narrow additive example-domain change is authorized; preserve existing M060 direct operations and cancellation semantics. Every terminal outcome relevant to the waiter, including cancellation/output-blocked, must permit progress/failure rather than indefinite waiting. Notification schedules or coalesces a valid wakeup in the same commit as the relevant domain transition, with waiter identity and current continuation validation; use existing typed queue and handle, not callback into executor. A stale/duplicate notification cannot advance a different wait or restarted root. Avoid circular project dependency: bind domain notification operations during reference-world construction, declare access union once. If machine claim excludes competing waiters, document and test refusal; do not imply universal one-waiter limitation. Condition registration, recheck and exit cleanup must be coordinated; fallback reevaluation remains supported.

### R04 — Recovery and cleanup
A consumed faulted request can leave the continuation pointing at a retired handle. Recovery is an explicit admitted operation after coordinator acknowledgement: inspect continuation and queue, reject live duplicate wakeup, schedule replacement only for a valid recoverable continuation; never replay a committed step. Test a fault after an earlier committed step, acknowledge, recover and verify exactly-once effects. No generic retry framework. Cleanup is explicit progress with persisted obligations; successful cleanup clears its obligation atomically, rejected cleanup retains it and exposes blocker; retry via explicit lifecycle operation. Cancel siblings and unregister waits without losing obligations. Do not mark terminal or destroy actor until required cleanup settled. Suspension releases or retains domain claims according to authored policy (reference construction retains claim or explicitly releases/reacquires with validation; document choice); never silently retain a claim on terminal cancellation. No automatic lifecycle hooks.

### R05 — Access grouping
Demonstrate two real compatible activity groups with distinct queues and distinct mutable stores or predeclared disjoint write ranges; static handler union includes all actual graph operations and wakeup/notification access. Whole-store structure claims conflict even with disjoint ranges, so use separate stores or existing preattached records for progression. Do not claim overlap merely from distinct actor IDs or queues. A shared synthesis notification queue may serialize its own group; acceptable. A bounded rendezvous integration check using actual coordinator dispatch and independent group operations suffices; no throughput threshold, dynamic access resolution or per-actor queues. Keep group registration a small authored configuration, not a partitioning framework.

### R06 — Verification and documentation economy
Keep the draft's at-most-two short BDN cases and one direct warmed workload; measure actual activity progression including scheduler and cleanup churn, not just graph lookup. Report counts and retained capacities; setup/export excluded. Reuse prior unaffected evidence; run affected gameplay/activity suite once after focused feedback and affected simulation suite only if simulation changes. No multimedia suite, sustained run, full matrix or repeated tests without specific risk. Discovery may extend the existing capability export or use a separate deterministic JSON document from the same documented direct entrypoint; no schema unification project. Runtime inspection must reflect actual admitted state, not shadow logs. Semantic presentation context is descriptive only. Correctness checks combine related obligations in compact durable scenarios. Existing Windows/.NET execution route documented, not independently probed; routine restore/build preflight suffices. No new provisioning or release/human gate.

Planner readiness: reviewed current source contracts, pinned guide v1.3.0 profile and target baseline. No material unresolved product decision or environmental blocker identified. Recommendations are adaptable within binding outcomes. Source-based assessment, no prototype execution. Ready for disconnected implementation after this revision is accepted.


## Binding implementation correction — 2026-12-27

Reviewed implementation eb6fe5dd2541e1f60295b383c785bd81b52b4e80. Preserve accepted architecture and eight obligations. Planner acceptance pending.

- F01 (AC-03/04): distinguish healthy registered notification-only waits from stranded progression. Recover must refuse healthy waits, preserve recovery after a consumed faulted notification, and avoid duplicate live work or replay of committed steps. Use existing authority and minimal state/protocol changes; no generic retry framework. Test healthy refusal and faulted notification recovery, including exactly-once effects.
- F02 (AC-03/04): bound cleanup releases per activation using the existing transition budget; yield through same-instant scheduled cleanup with authoritative handle, retaining remaining obligations and reverse acquisition order. Include failure-triggered cleanup in the activation budget; preserve rejection, retry, fault recovery and terminal semantics. Test more obligations than the budget, intermediate Ending state, eventual settlement and no duplicated release.
- F03 (AC-01/05): expose a cached genuinely read-only Groups view, not the mutable backing List; retain allocation-free internal enumeration. Check external mutation cannot change sealed registration.
- F04 (AC-04): explicitly clear cleanup blocker on successful terminal settlement; assert terminal inspection has no outstanding blocker. This is defensive normalization, not an established reachable defect.

Validation: focused regression checks then affected durable gameplay suite once and Release build. Repeat only affected warmed allocation paths (direct integrated activity workload if cleanup/progression changes affect it); reuse prior BDN evidence where applicable, no routine BDN repetition, sustained runs or unrelated suites. Record actual results and update operative docs/ledger, including removal of the healthy-recovery limitation. No simulation-core redesign. Final review will also inspect reference-domain and test source not fully reviewed in first pass.

### Correction disposition

Implemented 2026-12-27; awaiting planner review. Details and validation: `.execution/M061.md`.

- F01: a notification wake is named on a no-fallback branch before evaluation; `Recover` refuses a condition wait naming none. No new record or retry mechanism.
- F02: cleanup releases take what the activation's transition budget leaves and yield under the root's cleanup handle.
- F03: `Groups` is a cached `ReadOnlyCollection`; hot paths still enumerate the list.
- F04: terminal settlement clears the blocker.


## Planner closure — 2026-12-27

Accepted implementation 22a58f52ba920bd444080ff52f6deb511e8b1cb2. All eight obligations accepted; F01–F04 resolved. Reported Release build clean and gameplay 57/57. Prior BDN zero-allocation evidence retained; direct workload intermittent 0–1256 B, including threshold failures, accepted as non-scaling evidence (3000 advancements 1240 B); source unidentified, no claim all harness runs passed. Faulted notification with pending fallback resumes through fallback. Source/test review, no independent Windows execution. Core unchanged; Linux/NativeAOT and controlled timing qualification deferred. No further implementation required.
