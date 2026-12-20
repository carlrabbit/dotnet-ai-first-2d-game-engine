# Gameplay projectability, hypothetical state and needs — 2026-12-20

## Status and scope

Owner-agreed architectural research direction: because this is an AI-first simulation-focused engine, enforce design principles for reasoning-relevant gameplay capabilities, including their expected effects and ability to project hypothetical state for autonomous decision-making, planning and tests. Source: Game Simulation discussion of combining needs and planning, following [capability-oriented composition](capability-oriented-gameplay-composition-2026-12-20.md), [activities and commands](activities-and-semantic-commands-2026-12-20.md), [autonomous decision-making](autonomous-decision-making-2026-12-20.md), and [core mutation and observability](core-state-mutation-and-observability-2026-12-20.md). Research only: no implementation API, test, milestone or operative contract change.

## Agreed: separate predicted gameplay effects from need evaluation

Two distinct projections:

1. A semantic operation (command or activity) predicts/estimates changes to relevant structured world state (attributes/components, relationships and specialized stores as applicable).
2. Game-authored need evaluation functions evaluate current and hypothetical state to determine satisfaction/desirability. Needs need not know which specific items, recipes, commands or activities satisfy them. One operation can affect multiple needs; a need may depend on several properties, capabilities or relationships. No mandatory mapping of need to component or universal need formula.

Illustration: eating an apple could reduce its quantity from 3 to 2, hunger from 70 to 45, and increase energy from 30 to 35. A game-defined nutrition evaluation such as 1 - hunger / 100 yields 30% versus 55% satisfaction without a separate apple-specific AI effect. The values/formula and direct hunger effect are illustrative, not adopted nutrition mechanics. Actual physiological or gameplay effects might be delayed, conditional or mediated by other processes.

Distinguish needs (evaluated state/motivation), goals (desired outcomes), intentions (committed pursuit), plans (chosen sequence/decomposition) and activities/commands (execution). Prefer simple selection for routine feasible choices; planning can resolve missing prerequisites and compare multi-step paths. Need evaluation may consider projected costs, duration and uncertainty. Immediate and strategic evaluations are independent: current hunger vs reliable future food supply, expected consumption, production and purchasing power are illustrative. No selected need taxonomy, urgency formula, utility algorithm, planner, goal-generation or time-horizon policy.

## Agreed: projectability as a capability design principle

At the semantic operation boundary, reasoning-relevant capabilities should provide:

| Principle | Required design property |
|---|---|
| State discoverability | Relevant state, semantics and operation parameters/dependencies are inspectable. |
| Feasibility | Executable preconditions and structured blockers/rejection reasons. |
| Predictability | Explicit prospective effects or a declared limitation/unknown; not silently incomplete predictions. |
| Isolation | No authoritative mutations, factual events, external side effects or committed reservations from hypothetical execution. |
| Composability | Predicted outcomes usable as input to subsequent projections, including feasibility checks. |
| Temporal semantics | Distinguish immediate, delayed and ongoing effects; estimates respect simulation time. |
| Uncertainty | Distinguish guaranteed/exact, estimated, conditional, uncertain and unknown results where relevant. |
| Testability | Evidence comparing predictions and actual execution under declared assumptions/bounds. |

Enforce these design expectations through authoring/validation support, not only prose. This is not a mandatory standalone projection implementation for every low-level system update, movement tick, presentation effect or command irrelevant to reasoning. Capability authors explicitly account for limitations rather than pretend every outcome can be predicted. Game-specific evaluation policies consume semantic effects; avoid duplicating AI-specific annotations for every item/recipe. Do not prescribe a rigid universal effect language or require statically inferring arbitrary C# semantics.

## Agreed: hypothetical-state projection is a shared core facility

Commands request authoritative changes; queries inspect/evaluate state; factual events and exact mutation observations describe actual changes; hypothetical-state projections describe possible future state for reasoning. Here “projection” means prospective hypothetical state, not CQRS read projections of committed facts or game-specific fidelity-transition projection/materialization (both remain distinct).

A sequence of predictions should be evaluable against isolated hypothetical state. E.g. project baking from flour 2/bread 0/hunger 80 to flour 0/bread 4/hunger 80, then project eating to bread 3/hunger 35; evaluate nutrition satisfaction after the sequence. Illustrative only: actual durations, production batches, equipment, resource/ownership constraints and concurrent actors may affect results. No authoritative state change, event publication, real reservation or external effect occurs until execution revalidates and commits through normal state authority.

Potential consumers include NPC planning, strategic evaluations, agent-assisted gameplay authoring, activity validation, tests and what-if analysis; player previews are possible, not a feature obligation. Share prediction infrastructure where it pays off, without forcing a universal full-world copy or separate simulation engine. Candidate implementations include lightweight overlays, specialized planning representations and other isolated state mechanisms; representation, snapshot/version boundaries, time advancement, concurrency and performance remain open.

## Candidate authoring and validation mechanisms

Support a mix where justified:

- Structured declarative effects for simple explicit mutations.
- Executable projection of suitable shared gameplay rules against isolated hypothetical state, with observable predicted mutations and no authoritative side effects.
- Custom estimates for complex, delayed or uncertain outcomes; acknowledge assumptions, possible conditional effects and unknowns.

Prefer reuse of genuine shared semantics over duplicated metadata, but do not force DRY of materially different prediction/execution or fidelity-specific rules. Source generation is a candidate for registration, typed state access, mechanical metadata/plumbing and validation, not automatic inference of domain semantics. No concrete API, effect type system, source generator or execution mechanism is selected.

For predictable operations, a representative headless integration check can project an operation from an initial state, execute against equivalent initial authoritative state, and compare relevant predicted and actual committed mutations under the same conditions. For estimated/uncertain operations, compare against declared conditions, bounds or statistical expectations rather than require exact equality. Include isolation, composition and temporal semantics where applicable. Exact mutation observability is a useful basis; predicted records must not masquerade as committed facts. No new blanket validation gate or universal exactness requirement is established by this research.

## Remaining questions

Concrete capability authoring/validation contracts, state/effect/dependency representation, isolated projection implementation, time/uncertainty/composition semantics, need evaluation and goal/plan generation, planner selection and performance, fidelity-specific predictions, existing implementation reuse and integration-test strategy remain open. The selected engine/game boundary persists: shared infrastructure and reusable capabilities, game-authored semantics and valuations. No requirement for a new universal planner, fully project every mutation, copy the world or share all fidelity algorithms.

Last assessed: 2026-12-20. Revalidate at capability/core, activity/planning, need model and testing design. No code, tests, milestones or operative authority changed.
