# Game Product Vision and Scope — Conversation-Led Reconstruction

> **Planning reset — 2026-12-10:** The settlement/indirect-control design below is one historical game direction, not the entire engine's product scope. The owner has reopened game selection to simulation-heavy 2D genres including extended farming/life simulation. The subsequent owner discussion identified two desired concepts: [Farm-Punk](farm-punk-game-concept-2026-12-11.md) (nonviolent, long-duration farming and technological progression; economics still open) and a [zombie survival game](zombie-survival-game-concept-2026-12-11.md). The historical settlement concept below remains evidence, not the chosen design for either; no implementation order is selected. See [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md). This notice changes planning interpretation only, not operative authority.

## Status

Current reconstructed product-planning context; non-authoritative.

## Question

What game are the engine and settlement dogfood ultimately trying to support, and which constraints should future feature planning preserve unless the product direction is explicitly changed?

## Core product direction

The recurring game direction is a RimWorld-style settlement simulation centered on indirect control.

The player does not normally micromanage individual workers.

Instead, the primary control vocabulary is:

```text
designate areas
define priorities
plan infrastructure
set reserve/capacity policies
inspect bottlenecks
respond to shortages/failures
switch regions
```

Workers remain autonomous and derive work from current world state, designations, priorities, needs and reservations.

## Early-access scope philosophy

The intended early-access game deliberately starts simpler than a full colony simulator.

The initial focus is:

- work coordination;
- hauling/logistics;
- storage;
- environmental infrastructure;
- construction;
- basic settlement operation;
- understandable bottlenecks and recovery.

Initially deferred or intentionally simplified:

- personalities;
- traits;
- relationships;
- skill trees;
- mood simulation;
- health/disease;
- combat;
- complex schedules;
- rich social systems;
- player-controlled individual need settings.

The rationale was to make the macro coordination/simulation loop coherent before adding individual-character depth.

## Basic needs

The early design used a small fixed need model:

- food;
- water;
- comfort/rest;
- work/availability pressure.

These needs are primarily system constraints that interrupt or redirect autonomous work.

They were not intended initially as deep individually configurable character simulation.

Later M032–M034 authority implemented food/water/comfort-style needs and infrastructure-backed satisfaction consistent with this direction.

## Two execution loops

A defining product requirement was that the world should continue beyond the currently visible area.

The conceptual split became:

```text
active / observed region
    detailed real-time or fixed-step execution

inactive regions
    faster abstract / discrete-event execution
```

The important product property is not merely performance.

It allows:

- persistent settlements outside the camera;
- long-horizon simulation;
- accelerated offline/background-style progression;
- large-world continuity without simulating every movement step everywhere.

Current authority strengthened this into explicit multi-fidelity execution over one semantic world.

## Region model

The product direction assumes multiple persistent regions/areas, not one monolithic always-detailed map.

One region may be detailed while others continue abstractly.

Future world/map planning should preserve the semantic distinction between:

- persistent region identity;
- detailed spatial realization;
- abstract connectivity/travel;
- current fidelity/executor ownership.

Do not equate "region" automatically with a rendered screen, tile chunk or scene.

## Player interaction model

Preferred interaction is world-oriented rather than character-oriented.

Examples:

- designate a forest/resource area;
- designate storage;
- define farmland;
- place planned infrastructure;
- change reserve targets;
- raise/lower priorities;
- inspect why work is blocked;
- inspect why a worker chose an activity.

This is consistent with the broader project principle that agents and humans should reason over explicit semantic operations rather than opaque direct manipulation.

## Explainability as product UX

Because workers act autonomously, explainability is part of the game design.

A usable settlement game should be able to answer:

- Why is this worker idle?
- Why is this task not being done?
- Why was this opportunity rejected?
- What is blocking construction?
- Why is food/water low?
- Why did a region fail to recover?
- Why did a worker interrupt current work?

This is not only engineering diagnostics.

It is a player-facing requirement for indirect-control gameplay.

## Pressure without individual micromanagement

The product pressure loop is expected to emerge from:

- finite resources;
- constrained labor;
- travel/logistics cost;
- infrastructure capacity;
- reserves;
- wear/failure;
- shortages;
- blocked work;
- environmental access.

The game should create meaningful planning trade-offs without requiring direct per-worker commands.

## Population depth later

Richer population consequences were deliberately deferred until the macro system was stable.

A later direction considered:

```text
persistent poor conditions / unmet needs
→ dissatisfaction or inability to sustain population
→ departures
→ possible settlement abandonment
```

This remains planning context only.

It may become the entry point for deeper individuality, but no current research conclusion requires personalities or mood simulation to implement departure.

## Relationship to engine capability

The settlement game is bounded dogfood for reusable engine capabilities:

- deterministic autonomous work;
- multi-fidelity simulation;
- persistence;
- world inspection;
- semantic UI/operations surfaces;
- asset/presentation systems.

The game should expose missing engine capability, but game-specific mechanics should not automatically become generic engine architecture.

## Superseded assumptions

Do not reconstruct the product from early prototype framing that implied:

- only one active map matters;
- the detailed loop is the real simulation and abstract is a secondary approximation;
- direct task assignment is normal gameplay;
- deep character personality is required before logistics/infrastructure is interesting.

Current planning direction is stronger and more explicit than those assumptions.

## Open product questions

Still unresolved and suitable for future planning:

- how large/world-like the region topology becomes;
- authored versus procedural world structure;
- richer settlement specialization;
- population growth/replacement/departure;
- economy/trade/research;
- social depth;
- difficulty/progression structure;
- narrative/tutorial framing;
- explicit win/loss versus endless sandbox;
- how much of the final game remains reusable engine dogfood versus a distinct game product.

## Related current authority

- M032 autonomous work/logistics
- M033 multi-fidelity simulation
- M034 environmental infrastructure/operations
- M035 internal-testing readiness
- M037 product shell
- current simulation/runtime/persistence contracts

## Freshness

Reconstructed through 2026-12-10.

Revalidate when the product stops being an indirect-control settlement simulation, direct worker control becomes primary, or richer individuality becomes a first-class product requirement.
