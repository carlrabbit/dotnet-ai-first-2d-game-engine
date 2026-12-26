# Core state authority, mutations and observability — 2026-12-20

## Status and scope

Owner-agreed research direction for the shared entity-based, CQRS-like technical core of Zombie survival and Farm-Punk. This reaffirms the original agentic engine thesis rather than replacing it with a conventional ECS architecture. Research only: no selection of an ECS, event library, generator architecture, storage implementation or milestone; existing operative contracts remain unchanged.

The later [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md) follow-up makes discoverable semantic capabilities the gameplay authoring abstraction and keeps ECS as a possible storage/processing implementation. All mutation authority, exact observation and heterogeneous storage conclusions below remain applicable.

## State authority and executable semantics

Keep one logical authoritative game world with stable persistent identities, not necessarily one uniform ECS storage implementation. Entity components, terrain, vegetation, inventories and other specialized/dense simulation stores may use suitable representations. Derived spatial indexes, cached read models and sprite/animation state are not competing gameplay authorities. Systems own the semantics of their domain; the runtime owns controlled publication of authoritative state.

Distinguish:

- Queries and evaluation: read-only access to committed state or the appropriate phase snapshot.
- Semantic commands: express gameplay requests (equip, place, transfer, initiate movement, start work). Validate against current authority; reject illegal requests explicitly.
- System execution: ordinary inspectable C# algorithms operating on relevant state. Continuous movement, needs, growth and similar recurring updates need not manufacture a high-level gameplay command for each individual value change.
- Low-level mutations: typed proposals or controlled writes that become authoritative through an observable commit boundary. Multi-part changes that are semantically atomic must not publish partial success.

Prefer explicit system ownership, dependencies, phase/order, and inspectable mutation paths. Neither arbitrary writable component references nor a second private state authority should bypass the common evidence contract. This qualifies the earlier suggestion of direct system-owned writes: ownership alone is not sufficient. The exact enforcement mechanism, buffering, snapshot strategy and efficient storage access remain design questions. CQRS-like means clear separation of requests, authoritative changes and reads, not enterprise messaging, event sourcing or separate databases.

Initial authored state, test arrangement and restoration are distinct from gameplay execution: support validated state construction without requiring a fictional sequence of gameplay commands. Tests should execute the actual system or semantic command under test, not construct the desired final outcome through setup.

## Observability is a core agentic capability

The engine must allow an agent to check even the smallest authoritative state mutation during gameplay authoring, independently of whether that mutation is interesting as a domain event. A perfectly rigid system that mechanically excludes a class of errors is useful, but cannot generally exclude errors in arbitrary authored gameplay algorithms. Structural guarantees and fine-grained executable evidence complement each other.

Every committed authoritative transition should be observable, attributable and testable through shared engine facilities without custom logging in each gameplay system. This includes field-level changes (for instance one position or progress update), component/entity lifecycle and changes in specialized non-ECS stores. The observer should be able to recover stable subject/field identity, before/after values or an equivalent precise delta, originating system/request, simulation time/phase and transaction/correlation/ordering evidence where applicable. A rejected request or no-op should be distinguishable from a committed change; rejected atomic operations must not report successful changes.

This is not a requirement to serialize all values or retain a global mutation history in every running game. Separate:

- **Observability:** the ability to expose exact changes at the authority boundary.
- **Subscription:** select subjects, fields/components, systems, command correlations or time windows to observe.
- **Retention:** test-local captures, bounded diagnostic buffers, explicit artifact export or no persistent capture, according to purpose.
- **Aggregation:** counts, rates, timings and other performance/health metrics rather than the individual facts.

An explicitly requested exact subscription must not silently sample or lose relevant transitions. Observing a run must not change its authoritative semantics. Costs should be proportional to enabled evidence and actual workload; the release and headless/test paths must agree semantically. Determine how to keep the unobserved hot path cheap through representative measurement, not by weakening the ability to inspect state.

## Events and subscription infrastructure

Distinguish domain facts (item equipped), simulation outcomes (movement blocked), authoritative change notification (position changed from A to B) and execution evidence (request rejected or phase completed). These have different semantics; they need not be four separate infrastructures. Domain facts describe what happened after accepted execution, not prospective intent. Change notifications do not replace higher-level gameplay meaning. Metrics/aggregation cannot replace exact observations for correctness checks.

Evaluate existing high-performance .NET subscription/event or metrics-oriented systems before implementing a bespoke dispatcher. Select on typed payloads, deterministic ordering, precise filters, batching, allocation and dispatch costs, subscription lifecycle, concurrency/phase boundaries and ability to avoid reentrant writes through observers. Measure movement/horde and dense/background simulation workloads both with and without scoped observation. Neither a particular package nor a universal global bus is selected. Transport/dispatch is replaceable; authoritative mutation semantics and test evidence are engine responsibilities.

## Authoring and testing systems

Systems should remain ordinary C# with discoverable contracts and explicit gameplay rules. Source generators are a candidate for repetitive, mechanically derivable plumbing (stable IDs, registration, typed dispatch, mutation descriptors, schema/inspection bindings). They may eliminate classes of hand-written inconsistencies but cannot prove arbitrary gameplay logic correct. Keep domain algorithms and semantics visible to agents; evaluate generator complexity, diagnostics and build costs before selecting the scope. No new system-authoring DSL is required by this direction; the separate [activity graph direction](activities-and-semantic-commands-2026-12-20.md) composes semantic operations rather than replacing those algorithms.

Use headless execution and controlled fixtures to verify both final outcomes and individual transitions. For movement, arrange a position, velocity and obstacle; execute the actual movement system over fixed deterministic steps. Observe precisely the relevant transform writes and outcomes. Assert independently expected displacement/speed, blocked or clipped outcomes, invariants at every committed step, permitted ordering and absence of unexpected mutations. Cover rejected operations and absence of partial changes, and use equivalent inputs where appropriate to check reproducibility. The same principle applies to inventory transfers, progress, vegetation and other simulation state. Test supported behavior, not just that a trace exists or a fixture's preassigned result was returned.

Retain ordinary state assertions, unit/integration/contract tests and scenario evidence as appropriate. Exact mutation assertions are an additional engine capability for authoring and debugging, not a requirement that every test compare a full trace or every release build record one. Typed C# scenario builders are a possible authoring improvement alongside the earlier structured scenario interface; no new runner format is selected.

## Original engine evidence

Targeted review of the original direction and selected existing implementation at main baseline `92e014d20f37e62bb365a0e876f779fd092c84bf` shows continuity with the proposed direction:

| Evidence | Relevant finding |
|---|---|
| [Project thesis](../specs/project-thesis.md), [runtime principles](../specs/runtime-principles.md) | Headless-first agentic validation, semantic operations, deterministic runtime and source-generated plumbing; typed, efficient runtime mechanisms rather than enterprise CQRS overhead. |
| [Deterministic behavior contract](../specs/deterministic-behavior-runtime-contract.md), [behavior modules](../specs/behavior-modules.md) | Snapshot evaluation, proposed intent, deterministic resolution and command application, then events/assertions; authored C# behavior modules do not directly mutate authority. |
| [Entity/component contract](../specs/entity-component-runtime-contract.md), [snapshot and mutation authority](../specs/runtime-snapshot-and-mutation-authority-contract.md) | Runtime-owned instances, domain-owned semantics, detached snapshots, stable descriptors and staged validated atomic heterogeneous batches. No final ECS storage decision. |
| [Continuous spatial contract](../specs/continuous-kinematic-spatial-module-contract.md), [correctness contract](../specs/continuous-kinematic-spatial-correctness-contract.md) | Movement resolution, collision constraints and factual transform changes after successful commit. |
| [Behavior registry](../../src/Agentic2D.Behaviors/BehaviorRegistry.cs), [continuous spatial implementation](../../src/Agentic2D.Spatial.Continuous/ContinuousSpatial.cs), [spatial mutation committer](../../src/Agentic2D.Engine/SpatialMutationCommitter.cs) | Behavior emits typed movement intent; spatial resolver reads a snapshot and can produce an accepted mutation; committer routes the proposal through world batch commit. |
| [Gameplay presentation events](../specs/gameplay-presentation-event-contract.md), [scenario runner](../specs/scenario-runner-contract.md), [runtime inspection](../specs/runtime-inspection-contract.md) | Factual post-commit events, structured scenario steps, assertions, artifacts and inspectable intent/spatial/command evidence. |
| [Continuous scenario executor](../../src/Agentic2D.ScenarioRunner/ContinuousScenarioExecutor.cs), [M046 engineering probes](../../src/Agentic2D.Engineering/M046ContinuousSpatialSuite.cs) | Targeted existing resolution/commit path and movement evidence; probes cover accepted, blocked, clipped, slide, rejection and constraint outcomes. A scoped caveat: the executor's `finalTickEqualsRequested` assertion is assigned true rather than independently calculated; the suite's `StrictAssertionSource` is a textual check. Presence of an assertion or trace alone does not establish correctness. |

Existing code and contracts provide meaningful foundations, not proof of complete mutation coverage, generic subscriptions, test reliability or performance. This was source/document inspection only; no build, test, benchmark or full audit was performed. See also [historical agentic design rationale](agentic-engine-design-evolution.md).

## Hypothetical-state projection follow-up

[Gameplay projectability and needs](gameplay-projectability-and-needs-2026-12-20.md) records domain-restricted projections and game-authored knowledge capabilities for reasoning; a generalized hypothetical-world facility is deferred, distinct from actual events/mutation observations and derived read views. Predictions must not mutate authoritative state or publish factual events; exact mutation observability supports checking predictable operations against execution under equivalent conditions. Estimated/uncertain effects have declared limitations rather than universal equality. Isolation, state overlays/storage, prospective evidence, authoring enforcement and validation mechanisms remain open.

## Open implementation decisions

- ECS/storage selection and safe, efficient mutation/commit enforcement across heterogeneous domains.
- Precise change representation, observation granularity, ordering, subscription implementation/library and performance budget; evaluate with real workloads.
- System registration/scheduling, generation scope and headless authoring/test interfaces.
- Reuse, evolve or replace existing runtime primitives based on evidence; no blanket rewrite or preservation decision.
- Multi-fidelity execution, streaming and persistence remain related but separate design surfaces.

Last assessed: 2026-12-20. Revalidate at core architecture/library selection and when real gameplay workloads are available. Promote agreed requirements into operative authority only through deliberate subsequent planning.
