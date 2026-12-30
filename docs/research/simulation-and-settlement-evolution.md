# Simulation and Settlement Evolution — Reconstructed Planning Context

> **Planning reset — 2026-12-10:** Preserve settlement-specific lessons, but re-evaluate the boundary between shared simulation mechanisms and game-specific semantics as part of the new core. The original reset reopened scheduling, fidelity, persistence and determinism; see the later fidelity follow-up for the current conceptual direction. See [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md). This notice changes planning interpretation only, not operative authority.

> **Activity follow-up — 2026-12-20:** See [activities, interactions and semantic commands](activities-and-semantic-commands-2026-12-20.md) for the targeted source/specification inspection. Prior design and infrastructure remain valuable, but the inspected detailed/abstract workflows retain scenario-specific orchestration and differences in mutation paths. The current planning reset explicitly leaves complete replacement, improvement or selective reuse open; the historical progression below does not establish implementation completeness or decide the strategy. Existing operative authority is unchanged.

> **Fidelity follow-up — 2026-12-20:** [Simulation time, fidelity and projection](simulation-time-and-fidelity-2026-12-20.md) records the owner-agreed distinct full and DES abstract execution models, possible future statistical fidelity, game-specific projections, WET over forced DRY, and validity/continuity rather than mandatory cross-fidelity behavioral equivalence. Targeted source evidence identifies gaps in M042 orchestration and comparison. Historical design/proof claims below are context, not independently verified implementation completeness or forward planning authority.

## Status

Current reconstructed planning knowledge; non-authoritative.

## Question

What simulation/gameplay capability is already established, which historical assumptions have been superseded, and what future planning should build on rather than recreate?

## Reconstructed capability progression

### Foundation

The engine moved from a deterministic runtime and semantic command/event model into a persistent simulation world with explicit activities, reservations, region ownership, semantic time, inspection, persistence, and deterministic evidence.

That foundation is now project authority. Future planning should account for prior design and evidence on simulation persistence, activity identity and runtime mutation ownership regardless of whether code is retained.

### Autonomous detailed-region simulation

M032 established the first coherent autonomous detailed-region loop:

```text
player designation/policy
→ derived work opportunities
→ deterministic worker evaluation
→ atomic assignment/reservation
→ detailed path/travel/activity execution
→ logistics
→ needs interruption
→ explanation/evidence
```

Important planning conclusion:

Potential work is derived inspectable state. Accepted work becomes authoritative activity/reservation state. Detailed path/progress is an execution strategy, not shared domain truth.

Direct per-worker player assignment was deliberately rejected as the normal game-control model.

### Multi-fidelity simulation

M033 introduced the defining multi-region thesis:

```text
one persistent semantic world
├── detailed fixed-step executor for the active region
└── standalone-capable discrete-event executor for inactive regions
```

Region fidelity and executor ownership are explicit authoritative state.

Shared rules are intended to be executor-neutral. Fidelity switching is not a second game simulation; it is a change in execution strategy over one semantic world.

Later corrective work M040–M042 materially strengthened this claim by:

- moving shared rules out of detailed-only behavior;
- making the abstract executor real rather than a shortcut façade;
- making fidelity ownership/reconciliation transactional;
- defining exact and bounded equivalence classes;
- requiring observer-neutrality and fresh-process continuation proof.

Historical assumption superseded:

"Detailed execution is the real game and abstract execution is an approximation layer around it" is too weak. The historical direction was one semantic model with multiple execution strategies and explicit equivalence policy; the current follow-up allows intentionally different process rules and representations while retaining shared authority and meaningful invariants.

### Settlement infrastructure and indirect control

M034 built the first coherent settlement game loop:

```text
plans/designations/policies
→ construction + resource production
→ water/food/storage/shelter
→ wear/maintenance/failure
→ autonomous work and needs
→ alerts/operations projections
→ player prioritization and repair
```

This established:

- multi-region settlement persistence;
- construction lifecycle;
- environmental resource production and conservation;
- farming/growth;
- finite comfort/shelter capacity;
- infrastructure condition/wear/repair;
- roads affecting detailed and abstract travel;
- an operations surface based on projections + commands;
- indirect player control rather than direct worker micromanagement.

The operations UI is a read-only projection/command surface over domain state, not a second simulation authority.

### Scale and internal-testing readiness

M035 treated M031–M034 as feature-complete for bounded internal play and focused on:

- declared supported scale envelopes;
- performance/capacity measurements;
- continuous invariant monitoring;
- deadlock/livelock/starvation diagnostics;
- long-horizon soak/stress/fidelity-switch campaigns;
- save compatibility/recovery;
- reproduction bundles and tester workflows.

Planning implication:

Historical planning assumed continuation of the settlement simulation. The game-led reset reopens architectural suitability; the 2026-12-20 source review provides specific evidence to consider. Existing contracts remain effective until revised.

### Player-facing application shell

M037 wrapped the simulation in a coherent player application:

- main menu and pause flow;
- New/Continue/Load/Tutorial entry;
- save catalog/manual saves/autosaves;
- settings/display rollback/safe mode;
- remappable semantic input;
- player/diagnostics client separation;
- a retained UI foundation that is now itself being reconsidered by the M052–M054 agent-oriented UI track.

The target state after M037 was explicitly "player-shell-capable and ready for terrain/map presentation work."

## What remains intentionally simple

The current simulation direction deliberately avoided or bounded:

- personalities/traits/relationships;
- skills and individualized schedules;
- health/disease/combat as settlement systems;
- research/economy/trade;
- cross-region hauling/trade;
- complex environmental networks;
- seasons/weather/temperature;
- direct worker control;
- multiple simultaneously detailed regions;
- arbitrary simulation plug-ins.

These exclusions are historical design boundaries, not permanent prohibitions. Reopening one requires a concrete gameplay/product reason.

## Durable planning lessons

### Indirect control is part of the game identity

The settlement loop is built around plans, designations, priorities, reserves, infrastructure and explanation rather than direct assignment.

A future feature that relies primarily on selecting individual workers and issuing direct tasks would materially change the game-control thesis and should be treated as an explicit design decision.

### Explainability is not just diagnostics

Worker choice, blocked work, shortages, maintenance and fidelity transitions were designed to be inspectable because an autonomous settlement is otherwise difficult for both humans and agents to reason about.

Future gameplay systems should expose semantic causes, not only visible symptoms.

### Detailed versus abstract should remain a strategy distinction

Historical preference was to define domain rules once across execution strategies. The 2026-12-20 owner direction supersedes this as forward guidance: share genuinely equivalent semantic operations and invariants, not forced DRY of distinct fidelity rules or schedulers. Detailed-only and abstract-only process logic can be appropriate; use game-specific projections for continuity.

### Presentation is downstream of committed simulation state

Animation, sound, UI and rendering should explain or present authoritative state/events. They should not become hidden repair mechanisms for simulation.

## Open planning surfaces

The historical roadmap prioritized the following product/game design questions. The game-led reset also reopens foundational implementation suitability and fidelity integration:

- what terrain/world structure should the settlement inhabit;
- whether procedural generation materially improves the intended game;
- how richer population dynamics should work;
- whether departure/abandonment becomes a meaningful consequence model;
- how richer individuality, economy, research, social systems or trade fit the indirect-control thesis;
- which of these are useful engine-provider capabilities versus bounded game dogfood.

## Related authority

- `docs/architecture/simulation-foundation-architecture.md`
- `docs/architecture/autonomous-detailed-region-execution-architecture.md`
- `docs/architecture/multi-fidelity-simulation-architecture.md`
- `docs/specs/multi-fidelity-equivalence-contract.md`
- `docs/specs/runtime-snapshot-and-mutation-authority-contract.md`
- `docs/specs/canonical-runtime-persistence-contract.md`
- M032–M035 and corrective M039–M046 authority

## Freshness

Last reconstructed: 2026-10-12.

Revalidate when a future gameplay milestone changes indirect control, fidelity count/ownership, population semantics, or the settlement's core game loop.
