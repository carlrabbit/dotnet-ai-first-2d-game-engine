# Activities, interactions and semantic commands — 2026-12-20

## Status and scope

Owner-agreed planning direction for both Zombie survival and Farm-Punk. Source: Game Simulation discussions on interactions, activities, processes, control granularity, metadata for reasoning/planning/testing, embedded C# DSLs and command-based primitives, followed by a targeted inspection of existing main-branch source/specifications at `92e014d20f37e62bb365a0e876f779fd092c84bf`. The owner explicitly leaves open whether to replace the existing system entirely, improve it or retain selected parts.

This is research, not a new implementation contract, milestone or decision to rewrite/refactor. No tests or performance experiments were executed during the inspection.

## Shared gameplay concepts

| Concept | Meaning | Example |
|---|---|---|
| Interaction | Immediate semantic operation on or query of the world | Open a door, pick up an item |
| Activity | Character-bound work or behavior progressing in simulation time | Search, carry, prepare food, deliver planks |
| Process | Persistent world-bound progression or unfinished work, independent of any particular worker; may require contributions or progress autonomously | Construction project, cooking on a stove, plant growth |
| Objective | Desired outcome motivating one or more activities | Find food, finish a house, cultivate a field |

Complex work is not one indivisible character activity. A construction project persists at its site, with material delivery and actual construction as independently executable activities. More than one character may contribute where the domain permits. Interruptions are ordinary gameplay: committed work, delivered materials and carried items remain in their legitimate state; release or retain reservations according to their semantics, not by rolling back every completed step. Process progress belongs to the domain (site, equipment, plant, etc.); activity continuation is separate. Cooking may continue after the preparer leaves while some other work requires sustained labor. No universal process engine or process schema is yet selected.

Player and NPC execution share gameplay semantics. Control granularity is a game/mechanic decision: manual interactions (e.g. bringing planks under threat), player-selected activities (e.g. preparing ingredients), or higher-level objectives resolved autonomously. Do not require every activity to implement every input mode or automate away meaningful gameplay. Background execution is a separate fidelity question, not another player-control mode.

Favor capability-based applicability (openable, carryable, harvestable, storage, etc.) over object-type-specific duplication. Interactions and activities can have no target, a position, a region, one target or several bound participants/resources. Concrete capability representation, physical reachability, interaction locations, equipment and item semantics remain separate design questions. Bench physical metadata can inform constraints and coordinated presentation; the game owns gameplay rules and committed state, not the asset bench or animation frames. The [scene follow-up](physical-scene-instances-2026-12-19.md) separates typed gameplay relationships from independent positioning and visual composition, with stable persistent identities and heterogeneous world storage. Commands should express actual domain interactions (equip, place, carry, etc.), not prescribe renderer parenting; concrete command and relationship contracts remain open.

Presentation follow-up: [sprite animation and synchronization](sprite-animation-and-synchronization-2026-12-20.md) establishes concurrent playback as the normal baseline, with optional explicitly compatible synchronized motions. Activity semantics and commands do not depend on either form of animation. The activity supplies context for motion selection; the bench owns authored motion compatibility, not activity semantics.

## Preferred authoring model: typed embedded C# DSL

Favor an inspectable executable activity graph constructed by ordinary typed C# rather than a separate language/parser or arbitrary imperative workflow with duplicated documentation. Authoring constructs a definition; execution interprets or otherwise executes that definition. The syntax, runtime representation and compilation strategy are open.

Commands are the foundation of executable primitives. Activity composition should integrate with the CQRS-like core rather than introduce a parallel mutation mechanism.

| Graph construct | Role |
|---|---|
| Command | Validated semantic world mutation (pick up item, reserve capacity, start work, commit resource transfer) |
| Query | Resolve relevant state or bind parameters (find an available tool, locate a reachable destination) |
| Predicate/requirement | Evaluate an inspectable semantic condition |
| Control flow | Sequence, conditional branch, wait for simulation condition/time, bounded/progressing repeat, cleanup |
| Subactivity | Compose a reusable activity (e.g. travel to a destination) |

Illustrative graph: resolve a plank, reserve it, travel to its location, pick it up, travel to the construction site, place it, release the reservation if still held. Travel may itself be composed or delegated to a navigation executor. No API names or node types are mandated. Avoid arbitrary jumps, unrestricted parallelism or a general scripting language until representative gameplay demonstrates a need.

Commands commit semantic changes on invocation; a command may initiate a longer process, but should not remain an asynchronous method waiting for simulation time. A subsequent graph condition can await process completion, with persistent continuation, scheduling and interruption handled explicitly. Direct player actions, activities, autonomous decisions and tests can invoke the same semantic commands and queries.

## Semantic metadata for reasoning, planning and testing

The graph is valuable because metadata can be derived from composition rather than independently maintained for every consumer. The individual primitives must expose semantics explicitly; arbitrary C# method bodies do not automatically reveal reliable preconditions or effects. Keep custom primitive implementation in ordinary C# with reusable semantic contracts.

Distinguish static definitions (stable identity, typed parameters/capabilities, possible outcomes, execution characteristics), side-effect-free state-dependent evaluation (feasibility, blockers, estimates and conditional effects), and authoritative execution (revalidate current state, commit commands, emit factual domain events). Derived planning descriptions are prospective, not authoritative factual outcomes. Share executable predicates/validation where practical to avoid inconsistent requirements. Do not assume one description captures every low-level mutation.

A planner needs both currently feasible actions and potential ways to establish missing conditions. Graph analysis must account for control flow and intermediate effects: an activity that first retrieves ingredients does not require the actor to carry them initially. Distinguish external and intermediate prerequisites, possible/conditional and guaranteed successful outcomes, and unknown or runtime-dependent facts. Time/resource costs and effects may require context-dependent estimates; no claim that arbitrary graphs are statically analyzable or every outcome predictable.

Candidate derived information includes prerequisites/capabilities, bindings and dependencies, possible/guaranteed outcomes, resource and time estimates, meaningful progress and interruption points, reservation and presentation needs. Use machine-readable metadata and structured blockers/results for development agents, autonomous decision-making, workbench inspection and testing. Expressiveness, effect vocabulary, catalog/export and discovery mechanisms, planner algorithm (including whether GOAP is appropriate) and degree of formal analysis remain open.

The [gameplay projectability and needs follow-up](gameplay-projectability-and-needs-2026-12-20.md) settles that reasoning-relevant semantic operations should explicitly support prospective effects/limitations, composable isolated domain-restricted projections and estimates and meaningful validation. Needs independently evaluate current/projected state. Structured effects, isolated executable projections and custom estimates remain candidates; no need to duplicate all effects as AI annotations or project every low-level update.

## Shared gameplay vocabulary follow-up

The owner agreed to optional reusable gameplay capabilities as part of the AI-first engine project, distinct from the technical core. These are a natural source of inspectable semantic commands/queries and activity primitives (e.g. item transfer), including executable prerequisites, effects, invariants, inspection and independently meaningful tests, not merely reusable component records. Game authors select capabilities and define granularity/rules. See [items and the AI-first gameplay vocabulary](items-and-gameplay-vocabulary-2026-12-20.md). No fixed capability set, item schema or implementation strategy is selected.

The subsequent [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md) agreement makes these reusable capabilities first-class discoverable semantic building blocks, whether or not they are implemented using ECS. Activities compose their semantic operations rather than their internal component layouts; capability presence is distinct from state-dependent action feasibility. No universal capability schema, registration API or activity execution change is selected.

### Practical interaction and planning references (2026-12-20)

Use conventional engineering vocabulary; do not adopt Operational Logics or Gameplay Design Patterns as an engine ontology. Relevant implementation precedents:

- [Unreal Smart Objects](https://dev.epicgames.com/documentation/en-us/unreal-engine/smart-objects-in-unreal-engine---overview): discoverable activity offerings, spatial queries, interaction slots, requirements and claim/occupation/release, separate from the interactor's execution logic. Consider affordances (actor/context-dependent potential interactions), interaction slots and reservations on ordinary entities; no dedicated SmartObject entity type is required. Material staging or storage is not automatically an interaction slot.
- [GOAP engineering experience in F.E.A.R.](https://ocs.aaai.org/Library/AIIDE/2005/aiide05-018.php) and [ReGoap (C#)](https://github.com/luxkun/ReGoap): goals, preconditions, predicted effects, cost, action search and replanning; cached/limited planning state and amortized evaluation matter for large populations.
- [HTN planning in Decima](https://www.guerrilla-games.com/read/htn-planning-in-decima) and [Fluid HTN (C#)](https://github.com/ptrefall/fluid-hierarchical-task-network): authored hierarchical task decomposition and alternatives, conditions, primitive operations, partial plans and replanning; the fluent C# domain builder is a useful precedent for the proposed typed embedded activity DSL.

Retain the distinction between capability/affordance, authoritative command, structured activity execution, preconditions, expected effects, goals, plan and planner. Predicted effects must not mutate authoritative world state; execution still goes through commands. Activity graphs need not implement planning themselves. These references inform implementation research and future metadata requirements; they do not choose GOAP or HTN, require planning now, establish a fixed planner representation, or resolve replacement versus improvement of the existing activity system. No library was executed or selected as a dependency.

## Autonomous decision-making follow-up

[Autonomous decision-making and opportunity discovery](autonomous-decision-making-2026-12-20.md) distinguishes independent strategic/immediate decision horizons from activity execution. Reuse capability and activity metadata for contextual opportunity discovery, with game-specific reusable evaluation policies rather than separate AI authoring for each recipe/object. Actor knowledge/access, desirability and planning remain distinct from feasibility; not every command is an autonomous action. Needs/goal/plan integration remains open.

## Execution fidelity, persistence and validation

The owner-agreed [simulation fidelity follow-up](simulation-time-and-fidelity-2026-12-20.md) distinguishes independent full-fidelity execution/timers and abstract DES, with possible future statistical fidelity. Share equivalent commands and invariants without forcing identical process or activity completion logic across fidelities. Game-specific projections preserve meaningful committed progress and identity at transitions. Exact graph continuation and whether/how a graph is reused at another fidelity remain implementation questions; no universal activity graph executor across all fidelities is required.

One gameplay model should have shared semantic operations across detailed and reduced execution where feasible. Example: detailed navigation versus estimated abstract travel, both followed by legal resource transfer and application of work progress. Whether a common graph can drive both modes, how individual primitives adapt, switching reconciliation, event/fixed-step scheduling and exact/bounded equivalence need representative evidence. Do not require reduced execution for every operation or choose the old executor topology automatically.

Investigate serializable graph continuation (stable definition/operation identity, parameters, progress, reservations), safe interruption, cleanup, save/reload and region/fidelity changes. Avoid persisting arbitrary async stacks. Authoritative committed world state remains independent of presentation.

Graph inspection should enable discoverability, structural checks, execution tracing and candidate path/fixture generation. It cannot replace independent integration assertions: incorrect metadata and incorrect implementation may agree. Useful scenarios include valid and blocked harvesting, interruption of construction, concurrent contributions/reservations, stale commands/no partial outcomes, save/reload continuation and equivalent player/NPC consequences. For shared detailed/abstract semantics, exercise actual commands and resulting world state, not source-string matches or identical low-level transaction API names.

Semantic commands and activity evidence complement, rather than replace, exact observation of committed low-level mutations. In particular, per-tick system changes need not be high-level activity commands; they remain subject to the same authority and inspectability requirements. See [Core state authority, mutations and observability](core-state-mutation-and-observability-2026-12-20.md) for the shared engine direction on subscriptions, system authoring and mutation-level headless assertions.

## Existing system: observed evidence and limitations

Previous research is substantial; see [simulation and settlement evolution](simulation-and-settlement-evolution.md). M014 established interaction intents and eligibility, M031 activities/reservations/semantic state, M032 worker selection/logistics, M033 abstract execution, M039 foundation correction, M040 shared semantics, M041–M042 fidelity reconciliation/equivalence.

Representative inspection at main revision `92e014d20f37e62bb365a0e876f779fd092c84bf`:

| Source (pinned revision) | Direct observation |
|---|---|
| [Simulation foundation specification](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/docs/specs/simulation-world-and-semantic-foundation-contract.md) and [implementation](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/src/Agentic2D.Simulation/SimulationFoundation.cs) | Existing activity identity, stages, status, progress, revisions, reservations, transition registration, command results, transaction and persistence substrate; specification requires validated atomic semantic mutation and factual post-commit events. |
| [Interaction contract](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/docs/specs/interaction-runtime-contract.md) | Explicit interaction intents, deterministically resolved target, eligibility and structured rejection; initial interaction command emits a started fact, not general downstream domain behavior. |
| [M032 detailed implementation](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/src/Agentic2D.Simulation/M032AutonomousDetailedRegion.cs#L280-L334) | Handwritten harvest/haul/need workflows with fixed fixture actor/target IDs, quantities and stages; `RegisterPolicies` includes permissive predicates (the harvest policy accepts any transition). No inspectable semantic activity graph in these workflows. |
| [ADR-0052](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/docs/decisions/ADR-0052-shared-simulation-semantics-are-executor-neutral.md) and [shared work semantics contract](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/docs/specs/shared-work-logistics-and-needs-semantics-contract.md) | Explicit requirement for executor-neutral work selection, logistics, needs and semantic commands; independent continuations for detailed and abstract executors. |
| [M040 abstract implementation](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/src/Agentic2D.Simulation/M040SharedSimulation.cs#L178-L251) | Shared worker selection exists; abstract executor has fixed fixture IDs and trigger-kind switch. Abstract harvest/deposit construct atomic typed component mutations directly; detailed workflow separately calls SetWood/SetComponent and RecordFact. The same lower-level transaction substrate does not establish common gameplay primitive implementations. |
| [M040 separation validation](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/92e014d20f37e62bb365a0e876f779fd092c84bf/src/Agentic2D.Engineering/M040SharedSemanticsSuite.cs#L157-L168) | Part of the separation check uses source-string presence of ApplyAtomicTypedComponentFact and other method names. This is insufficient on its own to demonstrate identical domain operation semantics. Other executed scenario checks exist in the suite; their current results were not verified. |

Assessment (inference from inspected source): the prior design and much of its infrastructure are substantial, but the inspected activity composition/playback is scenario-specific, with gaps between executor-neutrality intent and implementation. Do not infer the entirety of later milestones or test status from a targeted inspection; no formal regression finding or milestone reopening is issued here.

## Explicitly open: replace, improve or selectively reuse

Do not infer a preference from the fact that useful infrastructure exists, nor from identifying shortcomings in the original vertical slices. Compare a new system, refactoring/generalizing the existing system, and selective reuse of independently sound primitives. Preserve useful design knowledge and independent scenario evidence regardless of code strategy. Evaluate actual mutation authority, activity/reservation/persistence contracts, executor coupling, metadata and graph support, test quality, migration costs and fit with the redesigned ECS/scene/item/character systems. Decide only when planning the core and activity implementation; no requirement to preserve existing API/save compatibility or to discard it is established here.

Last assessed: 2026-12-20. Revalidate before selecting the core/activity architecture, semantic primitive contracts, fidelity mechanism or implementation strategy. Authority impact: research only; existing specs, ADRs, milestones and validation obligations remain in effect until deliberately revised.
