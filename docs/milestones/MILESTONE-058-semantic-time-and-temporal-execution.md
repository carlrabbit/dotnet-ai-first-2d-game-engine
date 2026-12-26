# Milestone — Semantic time and temporal execution

**ID:** M058
**State:** draft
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

## Completion note

Pending implementation.
