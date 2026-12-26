# Capability-oriented gameplay composition — 2026-12-20

## Status and provenance

Owner-agreed planning direction for Zombie survival and Farm-Punk. The owner questioned whether ECS remains an appropriate overarching term given the emphasis on reusable agent-facing gameplay systems and CQRS-like state handling, and agreed to capability-oriented composition instead. This follows the [item vocabulary](items-and-gameplay-vocabulary-2026-12-20.md), [activity and semantic command](activities-and-semantic-commands-2026-12-20.md), [core mutation and observability](core-state-mutation-and-observability-2026-12-20.md) and [physical scene](physical-scene-instances-2026-12-19.md) research, read at PR #29 head `a1a6e9cba7c887f3c450fcc8e097b122c1ad4fd4`.

This refines the earlier ECS-like core direction; it does not reject ECS as a possible runtime implementation or change existing operative contracts. No architecture/library selection, prototype, benchmark, implementation or milestone is authorized.

## Agreed: compose gameplay, not just data

Retain the entity-based authoritative world with persistent identities, typed attributes/components, relationships and heterogeneous storage. Do not treat ECS as the overarching engine architecture or primary gameplay authoring abstraction. ECS-style storage, queries and processing remain candidates where useful; do not make those choices prerequisites for authoring gameplay or force specialized stores into ECS.

The important unit of reusable gameplay composition is a **capability** with executable semantics. A capability is more than a data component or marker: it makes appropriate operations, state, constraints, outcomes and evidence available to game authors. It may rely on several components, relationships, other capabilities, specialized stores, scheduled systems and semantic commands/queries. Several capabilities may use the same underlying state. There is no required 1:1 mapping between capability and component, system, or entity.

For example, a game-defined nail collection could select divisible quantity and transfer capabilities. The shared library provides meaningful split/merge/transfer semantics, constraints and quantity conservation where promised; the game defines applicability, granularity, units and compatibility. An agent authoring construction should be able to consume the relevant operations without reconstructing the quantity library's internal component layout. No mandatory property schema, inventory representation or individual nail entity follows.

## Terminology and layers

| Concept | Meaning |
|---|---|
| Entity | Persistent simulation identity where individual identity is meaningful |
| Attribute / component | Structured state associated with an entity; no prescribed storage layout |
| Capability | Reusable, executable gameplay semantics that can be configured/composed where applicable |
| Command | Validated semantic request to change authoritative state |
| Query | Read-only retrieval or evaluation |
| System | Implementation of gameplay or simulation logic, including recurring and other execution modes |
| Activity | Character-bound composition of semantic operations progressing over simulation time |

Preserve the three-level boundary:

- **Game-specific gameplay:** selects/configures/composes reusable capabilities, commands and activities; adds game-specific rules, definitions and implementations where useful.
- **Shared gameplay libraries:** optional, opinionated and reusable semantic capabilities (quantity, transfers, inventory, equipment, movement, etc.) developed against actual game requirements, not a universal capability ontology.
- **Technical core:** entity identity, state access/storage, controlled commits, commands/queries, events/subscriptions, scheduling, activity execution, persistence, observability and headless testing. Support both entity/component and specialized storage within one logical world.

Game-specific logic need not be forced into the shared libraries. Capability authoring remains open to ordinary C# algorithms and state definitions; gameplay authoring operates primarily through their discoverable semantic interfaces. Neither layer is restricted to declarative authoring, and neither implies an obligatory new DSL.

## Agreed: first-class discoverability for development agents

Prefer capabilities as first-class discoverable authoring concepts rather than implicit collections of unrelated component types and systems. Agents should be able to find a capability, determine applicability/configuration, inspect its state and dependencies, discover its commands/queries, constraints, possible outcomes, guarantees and useful tests, and understand which compositions are supported. Distinguish declared applicability from state-dependent feasibility; a capability does not mean every invocation succeeds.

This may be achieved with lightweight structured registration and authoring metadata backed by executable semantics. Source generation is a candidate for mechanically derivable metadata and plumbing, not automatic inference of domain semantics. Do not infer a complex capability framework, mandatory universal interface, fixed registration format, dependency graph algorithm or prescribed component schema from first-class discoverability. Determine the concrete representation from real authoring cases.

The [autonomous decision-making follow-up](autonomous-decision-making-2026-12-20.md) also favors reusing discoverable semantic capabilities and activity metadata for runtime opportunity discovery, where suitable, rather than duplicate AI-specific descriptions for every content item. Distinguish actor knowledge/access, feasibility and game-specific desirability. No universal planner or metadata schema follows.

## Agreed: projectability for reasoning-relevant operations

The [gameplay projectability and needs follow-up](gameplay-projectability-and-needs-2026-12-20.md) establishes enforceable capability design expectations: discoverable state, executable feasibility, explicit prospective effects/limitations, isolated, composable domain-restricted estimates and projections, temporal/uncertainty semantics and prediction-vs-execution evidence. Needs evaluate current/projected state independently of command/content identity. No obligation to project every low-level mutation or use a universal effect schema; authoring, validation, representation and API remain open.

## State authority and execution remain intact

The public gameplay interface emphasizes semantic commands/queries rather than arbitrary component writes. Use the same operations for manual interaction, automated activity and headless tests where the gameplay semantics coincide. Recurring systems still use ordinary algorithms and controlled observable low-level mutations without a high-level gameplay command for every update. All committed changes, including in specialized stores, remain attributable and exactly inspectable through the common authority/evidence contract.

Capabilities do not establish another mutable world authority. The separation of semantics from storage should make selective reuse or replacement of storage mechanisms possible without rewriting gameplay that depends only on stable semantic interfaces; this is a design objective, not a proven implementation property. The [simulation fidelity research](simulation-time-and-fidelity-2026-12-20.md) remains compatible: preserve semantic identity and meaningful projections, without mandatory shared algorithms or cross-fidelity equivalence.

## Consequences and open implementation decisions

Use **capability-oriented gameplay composition over an entity-based world model** as the current planning description. Retain ECS as terminology for possible implementation techniques or historical/external evidence; no new architecture acronym is needed.

Evaluate the appropriate entity/component storage, system execution and mutation enforcement, capability definition/registration/configuration and discovery contracts, dependencies and composition validation, metadata and source-generation scope, API/library boundaries and tests. Determine concrete capabilities from game requirements; keep existing-runtime reuse, evolution or replacement open. No exclusive component-write policy, runtime capability attachment model or concrete API has been selected.

Last assessed: 2026-12-20. Revalidate when planning core architecture, shared gameplay libraries or initial representative authoring workflows. Research only; promote implementation requirements deliberately into operative authority during later planning.
