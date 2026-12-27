# Milestone — Needs and motivational state

**ID:** M065
**State:** draft
**Type:** feature

## Implementation responsibility

Own the coherent delivery, investigate actual code, adapt technical choices with evidence and report consequential deviations. Continue independent work unless genuine authorization or product clarification is required. Repository-local authority is sufficient; no live planner session required. Draft does not authorize implementation.

## Goal and target capability

Game-authored needs provide authoritative motivational state, semantic-time progression, satisfaction and conditional future estimates for later behavioral planning. Demonstrate hunger, exercise and social interaction as reference examples, not mandatory clone or player mechanics.

## Architecture and invariants

Follow AGENTS.md and docs/greenfield/{engineering,simulation,temporal-execution,capability-composition,activity-execution,performance,validation}.md. M056/058/060/061 supply existing authority. M062 complete; M063 geography and M064 navigation are separate streams, not prerequisites. Prefer Engine.Gameplay and existing Examples/tests/benchmarks. No core changes absent demonstrated concrete gap.

Use ordinary typed unmanaged component stores, preferably one per authored need type, sparse membership and immutable shared definitions (existing catalog where applicable). Different need types may have different progression records. Shared typed operations and common readings provide discovery without a managed per-actor collection, entity per need, universal variant store or new execution authority. Missing need is not zero deprivation. Stable authored names; reject invalid definitions/configuration and stale/foreign subjects through existing contracts.

Calculated progression is preferred where semantics permit: authoritative baseline, sufficient progression state and semantic instant, pure evaluation at a specified instant. Support linear and genuinely nonlinear authored functions without a universal curve DSL or solver. Preserve sufficient history/origin for nonlinear rebasing. Under unchanged conditions, evaluation frequency must not change semantic results; partitioned rebasing must agree within documented precision. Avoid accumulating rounding loss through repeated rebasing; validate finite values, bounds, overflow and time direction. Periodic authored progression remains possible through existing coordinator; no new numerical integration framework. No automatic periodic updates for calculated needs. Reads do not mutate or generate fictitious evidence.

Satisfaction and changes of progression conditions use existing typed operations and transitive access. Evaluate old conditions to Now before changing them, atomically establish new baseline and parameters. Compose resource consumption, multi-subject satisfaction and activity continuation under existing atomic scope; rejection rolls back all effects. Incremental earned satisfaction survives interruption; temporary activity-induced conditions must settle on interruption using existing lifecycle/cleanup. No automatic dependency tracking or generic modifier engine. Use existing access partitioning; demonstrate genuinely compatible concurrent work.

Expose admitted current readings and conditional future estimates using same pure calculations as execution, including proposed satisfaction at explicit future instant or authored sequence of effects. Do not execute hypothetical commands or mutate world. Clearly identify evaluation instant, assumptions and unavailable estimates; no claim of future feasibility. Authored motivational significance separate from deprivation; no universal cross-need ranking or objective selection.

Optional authored threshold-crossing prediction distinguishes already reached, predicted instant, no crossing under stated conditions, and unknown. Define crossing direction and precision, including exact boundary and semantic-time rounding. No automatic scheduled requests, threshold events or consumer invalidation framework; consumer owns scheduling and revalidation. Demonstrate read-only prediction, not a planner. Existing observation records actual baseline/configuration mutations only.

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

Pending implementation and planner review.
