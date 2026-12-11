# Zombie survival game — initial concept

Last updated: 2026-12-11. Status: current concept research; not a ready milestone, final game design, or operative engine specification.

## Context and provenance

Owner's Game Simulation planning discussion, 2026-12-10–11: game portfolio, first collected zombie mechanics, individual-survival scope, and real-time playable activities. Related: [game-led pivot](game-led-engine-pivot-2026-12-10.md), [roadmap](project-direction-and-roadmap.md), [historical simulation research](simulation-and-settlement-evolution.md).

The owner identified two desired game directions:
- A combination of Necesse and Stardew Valley, with substantially more pronounced economics and individual people. RimWorld was the planner's interpretation of the ambiguous reference to people, not confirmed by the owner. The detailed economic game design remains to be discussed.
- A slow-paced zombie game inspired by classic Romero films: an individual zombie is unintelligent and manageable, but masses are dangerous. Project Zomboid is a comparison point, not the desired visual/control model.

This document records owner decisions and initial ideas separately from planner proposals. No prototype, source audit, performance measurement or external comparison was performed. No decision about which game to implement first, technology selection, milestone scope, or replacement of existing product contracts is made here.

## 1. Product and pacing

**Owner direction:** Initial game scope is individual survival, not a colony or community management game. Keep gameplay in real time, except sleep. Make activities playable rather than routinely accelerating time or waiting for long progress bars. Break longer activities into short, meaningful phases.

The duration of the environmental day/night cycle, sleep implementation, passive-process timing and their relation to real-time activity durations remain open. Real-time interaction does not settle whether a game day is literally 24 hours.

**Planner hypothesis:** The central tension could come from observation, preparation, exposure during an activity, interruption and recovery. Relatively slow zombies become dangerous through accumulation and changes in the environment rather than artificial encounter escalation. Progression could come from knowledge of the world, equipment, preparation, reliable shelter and infrastructure rather than primarily character levels or combat power. No progression system is selected. Community recruitment and delegated management are possible future extensions, not initial requirements.

## 2. World and environmental narrative

### Owner direction

- Environmental storytelling is central.
- Initial world is a fixed, handcrafted, very large bounded region; a fenced-off region was the first idea. The scale implies investigation of streaming or procedural level loading.
- No overarching quest about the origin of the infection, in the spirit of Romero and Project Zomboid. Local lore about the process of the spread is welcome.
- Candidate setting: a real island, using geography to provide natural borders.
- Candidate opening: the player wakes years into the apocalypse. They were partially immune, kept in a coma and used as a source of blood and antibodies. Zombie bites can make the player ill but do not cause zombification under this premise. These setting details are initial owner ideas, not a finalized medical or narrative model.

### Exploratory extensions

A fixed playable geography can be procedurally assisted during authoring (terrain, vegetation, ordinary buildings, furnishing) and curated, rather than generated afresh during play. A real island could provide a recognizable geographic starting point while allowing fictionalized facilities and interiors.

Environmental layers could express normal pre-outbreak life, improvised initial evacuation, organized quarantine and medical response, failed later survivor attempts, and current deterioration. Local records and altered physical surroundings can communicate these histories without explaining the infection's origin. The medical facility could provide a personal story without a save-the-world plot.

Open: island/location selection, actual region size and authoring workflow; years of elapsed time; why zombies remain mobile; what happened to the player's caretakers; surviving infrastructure, resources and decay. The boundary mechanism is not settled.

## 3. Top-down camera and attention

**Owner direction:** True top-down visual and camera style like GTA 1/2, not an isometric camera. Avoid artificial directional vision cones such as those in Project Zomboid. People have environmental awareness, including behind them; maintain tension by changing the camera's coverage based on what the character is doing.

- In open terrain: zoom out and provide broad all-around awareness.
- When concentrating on a local task (e.g. searching a cupboard): zoom in closely, reducing the surroundings the player can monitor.
- Inside buildings: zoom in, with no view outside the walls.
- At a window: looking out reveals a distant exterior area, depending on floor height. A zoom transition is an option, but the owner tentatively prefers a secondary viewport.
- Zooming out far enough to see a horde implies visual level of detail.

![Conceptual attention and secondary viewport](diagrams/zombie-attention-viewports.svg)

The secondary-attention overlay is a central owner idea: maintain a view of the immediate surroundings while displaying the focus of attention. A character at a surveillance monitor sees a remote live camera area; a scoped weapon displays its aimed-at area. The window case may use the same presentation mechanism. These are examples of one interaction idea, not a final UI implementation.

**Planner extensions:** Other candidates include binoculars, reading documents, maps and equipment controls. Some overlays render world geometry; others display ordinary data. A remote view should be tied to the observation source rather than be a free camera. Consider interruption to regain broader awareness, audio beyond the current camera coverage, and predictable transitions. Exact coverage, occlusion, secondary viewport geometry, controls, sound cues, and the balance between tension and usability remain open.

The conceptual distinction between player position, primary camera and attention target is important for renderer evaluation. Multi-floor buildings and elevation-dependent visibility merit exploration; discrete 2D layers versus a spatially 3D world rendered vertically is not decided.

## 4. Zombie populations and pressure

**Owner direction:** Slow, individually unintelligent zombies become threatening in masses. Collective movement toward barriers can crush obstacles or break doors when enough zombies accumulate. A zombie can join a horde/bulk and no longer require full individual accounting. This bulk mechanism is both gameplay and a simulation opportunity.

Ordinary zombies outside the vicinity, unless part of a horde, remain relatively static: no need to simulate each individual continuously. On re-entry, randomized placement may create a sense of movement. Horde/bulk migration is distinct from this dormant behavior. Do not equate dormant zombies with fully simulated independent distant agents.

![Population representations and pressure](diagrams/zombie-population-fidelity.svg)

**Planner proposals, not accepted implementation requirements:**

| Representation | Candidate state |
|---|---|
| Individual | Position, movement, attraction, collisions, local state |
| Horde/bulk | Population count, spatial extent/density, collective movement and attraction |
| Dormant ordinary population | Regional remaining count and enough persistent distribution/constraint state for plausible reactivation |

Formation could emerge from individuals converging on a common stimulus; groups might merge, split, disperse or partially materialize where required. Horde size alone need not determine barrier damage: candidate pressure factors include local density, sustained contact, movement direction, obstacle geometry and durability. No pressure formula, individual damage model, thresholds, or required simulation algorithm is chosen.

Randomized placement on re-entry should be investigated against persistence: a cleared, locked warehouse should not arbitrarily repopulate merely because the player left the area. A candidate is constrained rematerialization using remaining counts, secure/accessible spaces, damaged barriers and significant persistent changes. These are proposed continuity rules, not a final respawn policy.

### Separate fidelity concerns

| Concern | Question |
|---|---|
| World streaming | Which terrain, buildings, interiors and assets are loaded? |
| Simulation fidelity | Which entities are individual, aggregate or dormant? |
| Rendering fidelity | How much visual detail is displayed at a given zoom or in a secondary view? |

These boundaries need not coincide. A distant horde may move without rendering; a surveillance viewport may observe a region away from the player; a wide view may display many zombies without detailed individual behavior. Observation at a distance need not imply activation of all intervening areas. The actual transitions, conservation/identity requirements, representation of casualties, aggregation criteria, and multiple observation origins require design and performance investigation. The diagram is conceptual, not a chosen spatial partition or set of activation radii.

## 5. Inventory and searching

**Owner direction:** Text-based inventory, in the spirit of Fallout or Project Zomboid, rather than needing a custom icon for every item. Searching a cupboard with a text-based interaction and attention-driven zoom may already provide sufficient gameplay.

**Planner proposals:** A readable list could expose quantities, item condition and weight where relevant; progressively discovering contents during the search may strengthen the attention mechanic. Nested physical containers, accessibility and carried equipment are candidates. No inventory schema, stack rules, progressive-discovery requirement or encumbrance model is selected.

Illustrative cupboard list (not a UI specification):

| Item | Condition | Quantity |
|---|---|---:|
| Canned beans | Intact | 2 |
| Kitchen knife | Worn | 1 |
| Handwritten note | — | 1 |

The interaction should leave the player aware of their immediate surroundings, not replace the game world with a disconnected menu.

## 6. Playable, spatial activities

**Owner direction:** Except sleep, avoid routine time acceleration. Long activities can be decomposed into individually short playable steps. Example: designate a wall as a placeholder with an associated area for materials, physically bring planks, place them and fasten them with nails using the correct tool. A general crafting/building system could support this; cooking is another example. The exact level of abstraction and operations is open.

![Conceptual phased wall construction and cooking](diagrams/zombie-playable-activities.svg)

A candidate common activity model, inferred from the owner's examples:

| Concept | Meaning |
|---|---|
| Work site | Planned or existing spatial target, e.g. wall footprint, counter, stove, equipment |
| Staged materials | Materials delivered to a designated area or other appropriate source |
| Tools | Physical equipment available to the actor and appropriate for an operation |
| Operations | Meaningful steps with prerequisites and concrete outcomes |
| Intermediate state | Work already performed, materials still available, and remaining work |
| Completion | Actual finished object or process outcome in the world |

Example, not a prescribed state machine:

1. Designate a wall and associated staging area.
2. Deliver a batch of materials.
3. Place and fasten sections using the required tool.
4. The completed wall becomes functional; intermediate construction is visible and meaningful.

A proposed property is that completed phases persist if work is interrupted. A player might carry materials with broad awareness, concentrate while fastening a section, hear something, stop working to investigate and later resume. This combines physical work and environmental exposure rather than introducing a scripted combat encounter.

Cooking may use a counter to prepare ingredients, then a stove to process them. The work-site/material-source abstraction need not create a dedicated staging-zone object for every activity. Repairs, gardening and sewing were further illustrative candidates, not approved initial scope.

### Active and passive phases

Planner distinction: some operations require actor attention (preparing ingredients, fastening material, installing a part), whereas others could run independently (heating food, charging a battery, drying paint, growing plants). The player can do other work while passive processes continue. No universal passive-process scheduler or timing model is approved.

### Interaction granularity

The aim is playable activities, not simulating every physical gesture. Carrying batches rather than individual nails, selecting a suitable tool rather than clicking every hammer stroke, and meaningful phase transitions rather than repeated confirmation are candidate simplifications. Conventional crafting minigames are not a prerequisite. Real-time gameplay should be tested for repetition, especially for frequently repeated construction/cooking tasks. Exact operation durations and player input remain design questions.

## 7. Other candidate mechanics and progression

The following arose during discussion as proposals, not accepted features: acoustic disturbances and attraction, environmental deterioration, restoring electricity/water and surveillance, reconnaissance and imperfect recorded knowledge, temporary secured shelters, delayed consequences, hunger/thirst/fatigue/injuries/illness, equipment accessibility and condition, mobility, and potentially vehicles. Avoid assuming that a list of common survival status bars is the core gameplay. Long-term progression could involve increasingly reliable shelters, stores, observation points, recovered infrastructure and more ambitious expeditions. Survivors may exist in the world; recruitment, cooperation and autonomous work management are deferred concept questions, not a requirement for the initial individual-survival experience.

## 8. Potential shared engine capabilities

The economic settlement/life-sim game remains a second desired concept, not yet designed. The strongest common hypothesis from the discussion is that spatial activities can be performed by a directly controlled player or autonomous people with the same underlying operation semantics.

| Zombie survival workload | Possible economic-game counterpart |
|---|---|
| Player designates a wall and supplies materials | Worker logistics and designated construction |
| Player performs short tool-dependent operations | Autonomous workers perform equivalent operations |
| Player interrupts work for danger | Workers interrupt for needs, priority or unavailable resources |
| Work persists between phases | Construction/production persists between worker assignments |
| Horde aggregation and inactive populations | Potential other multi-fidelity simulation workloads, not assumed equivalent |
| Long-lived world, multiple view origins, streaming | Large maps and persistent remote settlements |

Potential common capabilities to investigate: entity identity and components, spatial world/loading, activity execution, material availability/reservations, semantic commands and read projections, scheduling, persistence, inspectable intermediate state, rendering and multiple viewports. High numbers of simple zombies and fewer complex economic agents are contrasting candidate performance workloads. Existing engine activities, reservations and regional simulation are relevant prior work; their suitability has not been audited. Do not assume a universal activity framework, fixed-step schedule, event sourcing, storage design, ECS library, simulation granularity or renderer has been selected.

## 9. Remaining questions for later concept discussion

- Core long-term survival objectives, resource/health pressure, mobility, exploration and progression.
- Setting and map size, island selection, authoring, narrative consistency.
- Attention controls, camera transitions, occlusion and observation range across elevation.
- Horde formation, pressure behavior, migration, population continuity and LOD transitions.
- Appropriate operation granularity, work interruption, material delivery, passive processes, sleep and environmental day length.
- Second game's actual mechanics and the real shared scope.
- Candidate engine capabilities to prototype after game intent is sufficiently clear.

Revalidate upon further owner game decisions, empirical gameplay or engine experiments, or changes in project direction. No operative authority has been changed. Promote actual requirements into a self-contained game/architecture specification or ready milestone when implementation is planned.
