# Milestone — Needs and motivational state

**ID:** M065
**State:** ready
**Type:** feature

## Implementation responsibility

Own the coherent delivery, investigate actual code, adapt technical choices with evidence and report consequential deviations. Continue independent work unless genuine authorization or product clarification is required. Repository-local authority is sufficient; no live planner session required. Execute only against the accepted planning revision.

## Goal and target capability

Game-authored needs provide authoritative motivational state, semantic-time progression, satisfaction and conditional future estimates for later behavioral planning. Demonstrate hunger, exercise and social interaction as reference examples, not mandatory clone or player mechanics.

## Architecture and invariants

Follow AGENTS.md and docs/greenfield/{engineering,simulation,temporal-execution,capability-composition,activity-execution,performance,validation}.md. M056/058/060/061 supply existing authority. M062 complete; M063 geography and M064 navigation are separate streams, not prerequisites. Prefer Engine.Gameplay and existing Examples/tests/benchmarks. No core changes absent demonstrated concrete gap.

Use ordinary typed unmanaged component stores, preferably one per authored need type, sparse membership and immutable shared definitions (existing catalog where applicable). Different need types may have different progression records. Shared typed operations and common readings provide discovery without a managed per-actor collection, entity per need, universal variant store or new execution authority. Missing need is not zero deprivation. Stable authored names; reject invalid definitions/configuration and stale/foreign subjects through existing contracts.

Calculated progression is preferred where semantics permit: authoritative baseline, sufficient progression state and semantic instant, pure evaluation at a specified instant. Support linear and genuinely nonlinear authored functions without a universal curve DSL or solver. Preserve sufficient history/origin for nonlinear rebasing. Under unchanged conditions, evaluation frequency must not change semantic results; partitioned rebasing must agree within documented precision. Avoid accumulating rounding loss through repeated rebasing; validate finite values, bounds, overflow and time direction. Periodic authored progression remains possible through existing coordinator; no new numerical integration framework. No automatic periodic updates for calculated needs. Reads do not mutate or generate fictitious evidence.

Satisfaction and changes of progression conditions use existing typed operations and transitive access. Evaluate old conditions to Now before changing them, atomically establish new baseline and parameters. Compose resource consumption, multi-subject satisfaction and activity continuation under existing atomic scope; rejection rolls back all effects. Incremental earned satisfaction survives interruption; temporary activity-induced conditions must settle on interruption using existing lifecycle/cleanup. No automatic dependency tracking or generic modifier engine. Use existing access partitioning; demonstrate genuinely compatible concurrent work.

Expose admitted current readings and conditional future estimates using same pure calculations as execution, including proposed satisfaction at explicit future instant or authored sequence of effects. Do not execute hypothetical commands or mutate world. Clearly identify evaluation instant, assumptions and unavailable estimates; no claim of future feasibility. Authored motivational significance separate from deprivation; no universal cross-need ranking or objective selection.

Optional authored threshold-crossing prediction distinguishes already reached, predicted instant, no crossing under stated conditions, and unknown. Define crossing direction and precision, including exact boundary and semantic-time rounding. No automatic scheduled requests, threshold events or consumer invalidation framework; consumer owns scheduling and revalidation. Demonstrate read-only prediction, not a planner. Existing observation records actual baseline/configuration mutations only.

## Binding readiness clarifications

R01 — Reusable authoring boundary (AC-01/04/06). Provide a reusable typed registration/composition facility, not three unrelated examples sharing only a result struct. A fourth need with a different unmanaged state and authored evaluator/satisfaction function must be addable without modifying shared needs code; demonstrate with a small test-defined need. Bind cached typed functions and actual admitted operations at composition, not reflection, boxing or per-query closures. Common detached readings identify need, subject, evaluation instant, deprivation and authored motivation; no mandatory universal numeric scale or ranking. Distinguish missing membership, invalid identity and invalid input using existing refusal/query conventions. Discovery lists actual registered needs and operation references, stable names, authored units/bounds/semantics and supported estimates; reuse existing capability discovery or a small deterministic export. No new universal registry or planner ontology.

R02 — Temporal mathematics (AC-02/04). Pure evaluation is from sufficient authoritative state at an instant at or after its baseline; queries before current semantic time are not historical reconstruction. Current query uses context.Now; future query rejects past target. For linear reference prefer double baseline/rate with finite validated inputs, explicit units and clamping, or fixed point with retained fractional remainder. Nonlinear reference must preserve time origin or equivalent sufficient state through rebase; e.g. accelerating deprivation with elapsed isolation and integral of rate over interval, or saturating exponential with authored parameters. Test nonzero baseline, long duration, fractional increments, saturation then satisfaction, unchanged-condition split rebase, and changed-condition piecewise oracle; do not compare two calls to the same implementation as sole oracle. Document tolerance and avoid overflow in elapsed arithmetic and intermediate values. No universal nonlinear solver. Invalid authored results must not become committed state; trusted low-level writes retain existing core semantics.

R03 — Activity integration (AC-03/05). Use a small reference activity with Holding for temporary progression conditions and release with captured arguments, plus timed committed satisfaction increments. Explicitly choose reference suspension policy: temporary rate applies only while active work is actually intended; to avoid inventing suspension hooks, reference may retain condition during suspension only if it represents an ongoing commitment rather than exertion, or use bounded work segments with atomic earned effects and no persistent exertion modifier. For cancellation/failure demonstrate release rebases at actual semantic instant and restores previous condition without erasing earned effects. Restrict reference to one owner of temporary condition per actor/need; reject conflicting changes or explicitly compose them, do not restore stale rate over an unrelated change. Release idempotent and compatible with existing retry/cleanup. No activity runtime changes merely to add hooks. Test cancellation after a committed increment and failure/refusal after acquisition; no double satisfaction. Social interaction commits both participants together; second refusal rolls back first. Hunger food consumption uses existing quantity operations.

R04 — Estimation contract (AC-04). Required reusable estimate of one proposed satisfaction at a specified future instant using the same pure transition as execution; arbitrary sequence simulation is not mandatory. Report conditional result assuming unchanged progression conditions until effect and authored satisfaction inputs; no future availability guarantee. Compare against actual command at that instant in a separately arranged equivalent world, including saturation and insufficient resource distinction. Threshold query optional per definition but facility and reference demonstration required. Define first instant at/above (or explicitly authored direction), round to first representable microsecond meeting predicate within documented precision; test preceding instant where meaningful. Already reached evaluated at Now; no crossing only when justified under assumptions, unknown for unsupported/unreliable prediction. No consumer scheduling or implicit event generation.

R05 — Concurrency and evidence (AC-05/06). Demonstrate real compatible operations under existing admission, e.g. two independent need stores with no shared write claims, or preattached disjoint ranges. Do not claim different actors imply independence when whole-store claims conflict. Shared activity group union may serialize and is acceptable. Dormant workload advances coordinator with no need-driven work, independently verifies readings at target, checks actual mutation evidence in a separate observed test (not allocation window). Active workload uses real admitted queries and composed mutations, at least 1,000 repeated representative batches/advancements after warmup, with actual operation counts and stable population/capacities; report process-wide bytes and retained heap under comparable GC conditions. If incidental allocation obscures target, one longer comparison window may establish non-scaling behavior; preserve raw failures. Two short BDN cases maximum, MemoryDiagnoser, evaluation and composed mutation; no timing gate. Existing benchmark project is appropriate. Run Release build and affected gameplay suite once after focused checks; core suite only if changed. No independent host probe or prototype required.

R06 — Authority and scope. No player physiology or mandatory clone mechanics. Reference values illustrative. Preserve existing activity, capability, temporal and core contracts; no new dependencies on M063/M064. Document actual public authoring route and conditional semantics. No new packages, host provisioning or human gate. Windows route documented from prior milestones; routine preflight is sufficient. Git-native handoff on assigned branch; reconcile parallel index/authority changes before closure.

## Scope and exclusions

In scope: reusable typed needs composition, calculated progression, satisfaction/rebasing, conditional estimates and motivation, optional crossing prediction, reference integration and discovery. Excluded: physiological simulation, mandatory clone needs, fitness/exhaustion mechanics, autonomous objectives/planner, perception/navigation, generic modifiers, automatic threshold scheduling, fidelity transitions, persistence, legacy migration, renderer and bench work.

## Acceptance and material obligations

- **AC-01:** Immutable authored definitions, typed sparse state, validation and reusable need operations with common readings; missing/stale/foreign cases distinguished.
- **AC-02:** Linear and nonlinear calculated progression, correct semantic-time evaluation and rebasing, bounded/finite values and documented precision; unchanged conditions independent of evaluation frequency.
- **AC-03:** Atomic satisfaction and progression-condition changes, composed resource and multi-character effects, activity interruption retains earned effects and settles temporary conditions.
- **AC-04:** Read-only current/future estimates and authored motivation; optional crossing prediction with four distinct outcomes, explicit assumptions and shared execution mathematics.
- **AC-05:** Headless hunger, exercise and social examples demonstrating alternative satisfaction mechanisms, incremental activity effects and genuinely compatible concurrent execution; no dependency on navigation/perception.
- **AC-06:** Deterministic discovery linked to actual operations and admitted inspection; durable integration tests and warmed population allocation/retained-capacity evidence.
- **DOC-01:** Operative needs authoring contract, commands, limitations and scoped authority/index reconciliation.

## Execution obligation ledger

Ledger: .execution/M065.md; preserve all seven IDs.

## Validation

Focused integration tests through real admitted operations/coordinator: independently calculated linear/nonlinear values at boundaries, repeated reads without writes, split versus unsplit progression/rebase, rate change at nonzero instant, saturation and invalid numeric/time inputs; missing/stale actor; failed food consumption or second participant rolls back first effect; activity cancellation retains earned satisfaction and restores temporary progression conditions; estimate matches actual execution under unchanged assumptions, no mutation or queue growth; crossing exact boundary, unreachable and unknown; distinct stores/partitions demonstrate actual concurrent admission with bounded rendezvous. Test discovery references and deterministic export. Use existing durable gameplay suite once after focused feedback; simulation suite only if core changes, no multimedia.

Warmed unobserved direct workload: 10,000 characters with three or more calculated needs, advance semantic time with no need-driven scheduled requests or periodic mutations; verify values by independent oracle and zero need-driven work. Separately exercise repeated evaluation, satisfaction and rebasing with stable population, counts, retained heap/store/queue capacity and process-wide allocations across representative windows. At most two short BenchmarkDotNet cases for evaluation and composed mutation. Target zero recurring managed allocation after warmup; distinguish fixed incidental allocations from scaling allocation, report raw results and failures, no silent threshold relaxation. Shared host timing diagnostic only. Setup/export excluded. No sustained timing matrix.

Execution feasibility: configured Windows executor, existing .NET 10 solution and direct dotnet commands; documented route from prior milestones, not independently probed here. Preflight build, use existing TUnit and BenchmarkDotNet projects. No provisioning or new packages required by plan. Report actual environment and failures. Linux/NativeAOT and controlled timing/GC pause qualification deferred to release.

## Documentation

Add docs/greenfield/needs.md and scoped links in operative architecture/specs/engineering/index. Document authoring, exact semantics, examples, discovery, validation commands and limitations. Reconcile concurrent milestone edits before merge; do not modify unrelated stream contracts.

## Completion note

Implemented 2026-12-27; awaiting planner review. Operative contract: [needs](../greenfield/needs.md). Details, decisions and validation: `.execution/M065.md`.
