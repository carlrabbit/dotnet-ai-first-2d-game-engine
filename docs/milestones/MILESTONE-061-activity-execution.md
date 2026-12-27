# Milestone — Activity execution

**ID:** M061
**State:** draft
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

Ledger: .execution/M061.md, seeded by planner. Draft does not authorize implementation.

## Validation

Use direct Release build of engine/Engine.slnx; focused TUnit feedback, then affected durable headless suite once. Use actual world, coordinator and operations, not mocked scheduler. Discriminating checks: invalid graph/binding/recursion; repeated successful step and late rejection after staged effects (no partial state or duplicate effects, exact scoped evidence); stale wakeups after cancellation/restart/destruction; time wait suspension preserves remaining work, world process completes independently; condition already true, notification before/after registration, duplicate/stale notification, false on reevaluation and fallback interval; bounded same-instant progression; nested reusable subactivity and fork/join with one waiting branch, failure cancels siblings, cleanup refusal retains obligation, actor removal releases or refuses; competing claims serialize and compatible groups genuinely overlap under real admission (bounded synchronization test, not timing inference); actual synthesis outcome and cancellation after start; deterministic graph export and runtime inspection match actual state. Select compact scenarios covering multiple obligations; no Cartesian matrix or routine repeated suite. Reuse accepted unaffected evidence.

Performance: designated warmed unobserved progression, scheduling/wakeup, typed binding and continuation update paths target zero recurring managed allocations; setup/definition/export/inspection may allocate. At most two short BenchmarkDotNet MemoryDiagnoser cases (representative real step and wakeup/branch progression), plus one direct warmed process-wide workload with meaningful active/waiting population (recommend 10k actors, repeated actual steps/waits/completions/cancellations; justify scale and counts). Report allocation bytes, operation counts, retained memory and continuation/queue capacities before/after steady-state churn; exclude setup, distinguish fixed overhead from recurring allocation. No hard timings on shared machine, no sustained run or broad matrix absent specific changed risk. Preserve existing durable core guarantees; run affected core tests if core changes.

Execution and verification feasibility: source APIs and existing contracts checked; documented Windows 11 shared implementation machine, .NET SDK 10.0.404, baseline GPT-5.6 Luna, existing TUnit and BenchmarkDotNet projects. Actual host not independently probed. Routine preflight dotnet --info, restore/build and inspect current solution/project references; report genuine tool blocker, continue independent work. No persistent provisioning, CI, package publication or external mutation. Headless checks require no GPU or human subjective review.

Important risks: duplicated committed effects, missed or stale wakeups, lost cleanup, hidden managed state, overbroad access, faulted request leaving stranded continuation, mistaken process ownership, unbounded same-instant loop, retained capacity growth. Validation above targets these directly.

Deferred to release: broader platform qualification (Linux/NativeAOT) and controlled timing/GC pause qualification; no new release gate.

## Documentation and other obligations

Create docs/greenfield/activity-execution.md with authoring examples, state and lifecycle semantics, access/wait/fault contracts, inspection commands, evidence and limitations. Index in SPECS/ARCHITECTURE and reconcile milestone index without losing parallel work. Update ledger and completion note. Preserve unrelated authority. Git-native planning branch; no ZIP. Implementer pushes to assigned branch after readiness, does not merge.

## Completion note

Pending implementation and planner review.
