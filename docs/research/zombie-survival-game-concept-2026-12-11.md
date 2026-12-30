# Zombie survival game — initial concept

Last updated: 2026-12-11. Status: current concept research; not a ready milestone, final game design, or operative engine specification.

## Context and provenance

Owner's Game Simulation planning discussion, 2026-12-10–11: game portfolio, first collected zombie mechanics, individual-survival scope, and real-time playable activities. Related: [game-led pivot](game-led-engine-pivot-2026-12-10.md), [roadmap](project-direction-and-roadmap.md), [historical simulation research](simulation-and-settlement-evolution.md).

The owner identified two desired game directions:
- A combination of Necesse and Stardew Valley, with substantially more pronounced economics and individual people. RimWorld was the planner's interpretation of the ambiguous reference to people, not confirmed by the owner. The later Farm-Punk research records the owner-approved broad economic and character simulation direction; detailed mechanisms remain open.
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

The following arose during discussion as proposals, not accepted features: acoustic disturbances and attraction, environmental deterioration, restoring electricity/water and surveillance, reconnaissance and imperfect recorded knowledge, temporary secured shelters, delayed consequences, hunger/thirst/fatigue/injuries/illness, equipment accessibility and condition, and pedestrian mobility. **Vehicles are explicitly out of initial scope** (owner follow-up); do not introduce vehicle gameplay or vehicle-specific engine requirements on its account. Abandoned vehicles as scenery are a separate environmental-art question. Avoid assuming that a list of common survival status bars is the core gameplay. Long-term progression could involve increasingly reliable shelters, stores, observation points, recovered infrastructure and more ambitious expeditions. Survivors may exist in the world; recruitment, cooperation and autonomous work management are deferred concept questions, not a requirement for the initial individual-survival experience.

## 8. Corpses, crowd presentation, surfaces and clothing — concept extension

Provenance: owner follow-up in the same game-design discussion. These additions extend the concept, not its implementation authority.

### Persistent corpses and decay

**Owner direction:** corpses persist in the world and decay. The exact corpse lifecycle, retention, effects and decay rates remain open.

![Illustrative corpse decay and dense crowd rendering](diagrams/zombie-corpses-and-crowd-rendering.svg)

Planner candidates: retain death location, elapsed simulation time, corpse state and relevant possessions; derive decay on demand instead of ticking every corpse. Recent bodies, decomposed remains and eventual traces are illustrative stages, not selected biological rules or timings. A cleared area should retain visible evidence of past events subject to decay. Corpses with gameplay-relevant possessions may require individual identity; ordinary bodies or enormous accumulations may admit lighter representations. Do not lose meaningful persistent state through streaming or aggregation. Whether corpses affect movement, disease, smell, disposal or loot is a separate decision. The relationship between decay of dead bodies and the years-long persistence of mobile zombies needs a consistent fictional rule. No corpse-related disease mechanic is adopted.

### Horde rendering and visual density

**Owner direction:** in densely packed top-down hordes, mainly heads and intermittent clothing patches may be visible. Investigate shader-based crowd rendering as a candidate. This is a visual opportunity as well as a performance problem.

Candidate visual representations: full animated sprites for recognizable individuals; simplified/batched sprites where populations are large; a procedural or shader-driven collective surface using heads, clothing variation and motion for very dense masses. These are alternatives/combinations to evaluate, not a required three-tier renderer. A shader could consume occupied area, approximate density, collective motion and stable visual variation rather than all individual transforms. Nearby bodies, openings, horde edges and overlaps must remain visually coherent if such an approach is chosen. Compare against conventional sprite batching; shader complexity is not automatically cheaper or more convincing. Do not equate render aggregation with simulation aggregation. Multiple viewports may observe the same population at different scales. Transitions should avoid obvious discontinuities, invented visual changes or implied population changes. Actual crowd counts, density ranges, shader design, performance and fidelity thresholds are unselected.

Include a representative top-down crowd scene in later renderer research: isolated walkers, crowded approaches and a dense moving mass, with zoom transitions and clothing variety. This is a proposed research workload, not a new validation gate.

### Ground materials and locomotion

**Owner direction:** no vehicles for now; use a ground-material system for movement sounds and speed.

A semantic ground material may be independent of the visible terrain texture and of navigability: different art can represent the same material, while distinct material patches can occur within one visual tile or floor. Candidate examples are pavement, gravel, grass, mud, wood, tile and loose debris. Surface-dependent movement costs and footstep sound are the two initial use cases; concrete values and rules are open.

Planner hypothesis: determine the effective ground material at the moving actor's location; combine it with gait, footwear and optionally environmental condition to determine movement modifiers and emitted sound. Audible player feedback and noise that attracts zombies are different consumers of the same event, not necessarily equal in range/intensity. A louder surface should create a meaningful trade-off rather than a blanket penalty. The material model should not imply a detailed physics system, weather simulation, vehicle traction, or per-pixel physical queries. Whether zombie movement uses the same modifiers, how coarse navigation costs are derived and whether surface states such as wetness are needed remain open.

### Clothing for both zombies and the player

**Owner direction:** clothing system for zombies and player.

Candidate separation: shared clothing definitions and visual composition, with game-specific state and effects only when relevant. The player may select/equip garments; ordinary zombies may receive plausible varied outfits from authored or deterministic generation. Separate garment identity from palette/texture/animation data. A true top-down character may need only headwear, shoulders/upper torso, arms and visible footwear/lower body as appropriate to the sprite style. Render layering or compositing, tint variation and sprite/atlas authoring should be investigated rather than requiring bespoke art for every outfit combination.

Potential player effects (not accepted): protection, warmth, condition, carried storage, movement and footwear-dependent sound. Zombie clothing need not run the same gameplay simulation as player clothing. It may be primarily appearance, while important possessions and any clothing the player can recover must remain consistent between individual, horde, dormant and corpse representations. Whether exact outfits persist for ordinary unobserved zombies, clothing is lootable, garments wear or decay, and which equipment slots matter are open. Visual variety must not by itself require retaining a fully simulated inventory per distant zombie.

The two systems can interact: ground material supplies the surface context, footwear and gait may modify footstep behavior. Clothing supplies individual variation for close sprites and potentially palette/texture distribution for crowd rendering. These are candidate connections, not an accepted common implementation architecture.

## 9. Potential shared engine capabilities

The second concept is now [Farm-Punk](farm-punk-game-concept-2026-12-11.md), a futuristic game with peaceful physical gameplay and virtual encounters, centered on committed cryogenic sleep, long-running processes, and thematic quests. Its appearance research now explores compositional clothing, color channels, stable individual variation and species-specific development/condition; see the linked Farm-Punk concept. Shared appearance capabilities are a hypothesis, not a renderer or asset-format decision. Shared persistent activities and material handling remain hypotheses. Farm-Punk now has an owner-approved direction for hundreds or more recruited individual inhabitants, self-provisioning, needs-driven paid work/spending and specialization in a hybrid player-led/independent community. The later Farm-Punk clarification specifies free-will work choice, local stock-based trading, simple needs with friendship and practice-based skills, and ordinary clone replacement with memory loss; it proposes strategic/immediate and loaded/background decision contexts. Detailed autonomous-worker, enterprise, economy and activity mechanisms remain open; the illustrative table below does not prescribe them.

| Zombie survival workload | Possible economic-game counterpart |
|---|---|
| Player designates a wall and supplies materials | Worker logistics and designated construction |
| Player performs short tool-dependent operations | Autonomous workers perform equivalent operations |
| Player interrupts work for danger | Workers interrupt for needs, priority or unavailable resources |
| Work persists between phases | Construction/production persists between worker assignments |
| Horde aggregation and inactive populations | Potential other multi-fidelity simulation workloads, not assumed equivalent |
| Long-lived world, multiple view origins, streaming | Large maps and persistent remote settlements |

Potential common capabilities to investigate: entity identity and components, spatial world/loading, activity execution, material availability/reservations, semantic commands and read projections, scheduling, persistence, inspectable intermediate state, rendering and multiple viewports, semantic ground materials, lightweight persistent environmental state and composable character appearance. High numbers of simple zombies and long-duration Farm-Punk process advancement with individual inhabitants and economic activity are contrasting candidate performance workloads. Existing engine activities, reservations and regional simulation are relevant prior work; their suitability has not been audited. Do not assume a universal activity framework, fixed-step schedule, event sourcing, storage design, ECS library, simulation granularity or renderer has been selected.

## 10. Remaining questions for later concept discussion

- Core long-term survival objectives, resource/health pressure, mobility, exploration and progression.
- Setting and map size, island selection, authoring, narrative consistency.
- Attention controls, camera transitions, occlusion and observation range across elevation.
- Horde formation, pressure behavior, migration, population continuity and LOD transitions; dense crowd rendering and shader feasibility.
- Corpse persistence, decay, corpse possessions and representation of large accumulations.
- Ground-material semantics, movement speed and sound, clothing representation and gameplay effects. Vehicles excluded initially.
- Appropriate operation granularity, work interruption, material delivery, passive processes, sleep and environmental day length.
- Farm-Punk's detailed awake-time activities, automation, individual economic behavior and the real shared scope.
- Candidate engine capabilities to prototype after game intent is sufficiently clear.

Revalidate upon further owner game decisions, empirical gameplay or engine experiments, or changes in project direction. No operative authority has been changed. Promote actual requirements into a self-contained game/architecture specification or ready milestone when implementation is planned.
