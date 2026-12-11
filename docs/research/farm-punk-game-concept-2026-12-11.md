# Farm-Punk — initial game concept

Last updated: 2026-12-11. Current owner concept research, not a final game design, operative specification or ready implementation milestone.

## Context and provenance

Owner discussion in Game Simulation, 2026-12-10–11: initial Necesse/Stardew Valley-inspired farming/economics concept, subsequent Farm-Punk setting and time mechanic, clarification of committed cryogenic sleep and livestock redistribution, and discussion of possible next directions. The earlier proposals for autonomous markets, employment, player-owned enterprises and settlement management are exploratory; the owner explicitly set that discussion aside to establish the Farm-Punk tale first. Do not treat those proposals as accepted mechanics.

Related: [game-led engine pivot](game-led-engine-pivot-2026-12-10.md), [zombie survival game](zombie-survival-game-concept-2026-12-11.md), [roadmap](project-direction-and-roadmap.md). No playtest, simulation benchmark, architecture audit or technology decision supports the concept yet. Distinguish owner directions below from exploratory extensions.

## 1. Identity and setting

**Owner direction:** A nonviolent Farm-Punk tale suitable for children and adults, set far in the future. Peaceful gameplay coexists with darker societal lore. It is not necessarily a conventional settlement-management game.

The initial fictional setting includes:

- Nanotechnology, personal drones, nearly synthetic meat and microreactors providing effectively unlimited energy.
- Global communications hosted by self-repairing satellites.
- Virtual reality eye implants, or augmented reality (the precise distinction is open).
- Human cloning.
- A global Bitcoin-like economy with proof of work involving mining in virtual reality.
- Animals die of old age and are processed into a basis for synthetic meat. Food is prohibitively expensive for all but the wealthy; people need to grow food and raise animals to obtain food or meat allowances.
- Islands of cloned people used to supply the wealthy with food. The player is a clone who initially has no memories and somehow retains memories over decades and through cleaning procedures.

The means by which clone colonies supply food, nature of the cleaning procedures, societal governance, and mechanisms of economic scarcity are not established beyond the stated premise. Do not infer that the clones themselves are used as meat; this was an unconfirmed planner interpretation. Preserve the nonviolent, age-appropriate direction.

**Exploratory:** A rural visual identity juxtaposing gardens, wooden structures and animals with advanced machinery. The tension between technological abundance and economic scarcity could be discoverable through lore, without choosing an explanation now. Ownership, access to biological resources, legacy institutions and constraints on authenticated virtual work are possible questions, not established world rules. Avoid introducing actual cryptocurrency transactions, mandatory economic realism, or violent conflict as requirements.

## 2. Time as the central mechanic

**Owner direction:** Activities have approximately realistic world-time durations relative to each other: building a house takes weeks; crops grow over seasons; animal care takes ongoing time. The player can enter cryogenic sleep, potentially being initially required to do so. To make progress the player must wait, but the rest of the world also changes: weeds may overgrow a farm without care, structures deteriorate without maintenance, and the economy can deteriorate.

**Owner clarification:** No automatic wake-up, at least until playtesting warrants reconsideration. The player must anticipate an appropriate sleep interval and live with the consequences of the chosen duration. The anticipation itself is part of the core loop. Do not introduce automatic early awakening on crop maturity, resource shortages, construction completion, animal-care needs, maintenance events or messages.

![Committed time progression](diagrams/farm-punk-committed-sleep.svg)

The depicted processes and their order are illustrative, not fixed durations, thresholds, or a scheduler design. Time advances for all relevant ongoing processes. The exact relationship between active play time and world time, sleep bounds, initial forced sleep, passive progression, and how information is exposed are open.

**Exploratory:** Automation could make longer absences sustainable through weeding, feeding, maintenance or resource transport; it should not remove the need to choose a wake-up time. Knowledge of seasons, resource use and construction duration could make choices understandable. Forecasting is an optional UI/gameplay candidate, not an accepted requirement. Consider whether information is learned through experience, explicit estimates or both. Avoid arbitrary punishment and excessive repetitive maintenance; playtest whether preparation and competing deadlines create satisfying choices.

## 3. Livestock redistribution and animal care

**Owner direction:** When the player fails to care for animals, they initially appear to have disappeared. During a quest line the player learns that neglected animals are automatically transported away, ultimately to other clone colonies. This also explains why livestock can arrive on the player's farm in the first place.

![Livestock redistribution as discoverable world behavior](diagrams/farm-punk-livestock.svg)

The system gives animal care meaningful consequences in a nonviolent game. The player's initial knowledge differs from the underlying cause. Do not treat disappearance as arbitrary respawning or neglect-induced death; the stated mechanism is collection and redistribution. Natural death from old age and its role in meat production are a separate part of the setting.

**Exploratory:** Care thresholds, warnings, allocation rules, conditions for receiving animals, animal ownership, allowances, and who operates the redistribution infrastructure remain open. A scheduled collection or arrival could be sufficient in a first simulation; a full transportation network or persistent cross-colony identities need not be assumed. The operator's motives may be benevolent, economic, controlling or mixed, and should be discussed. A later encounter with the same animal elsewhere is a possibility, not a requirement.

Potential quest progression: observe arrivals and disappearances, investigate the phenomenon, discover the redistribution mechanism and its connection to other colonies, then apply knowledge to improve animal care. This is a proposed sequence, not a required quest script or tutorial design.

## 4. Multi-arc quest structure

**Owner direction:** Cyberpunk-inspired multiple quest arcs, through which elements of the setting can be discovered. Each arc can expose collectible lore and practical feature progression. For example, investigating drone history could unlock increased drone speed or carrying capacity.

**Exploratory:** The livestock example suggests a general pattern: experience a world system, encounter an unexplained consequence, investigate, understand, apply knowledge. The arcs may be independent, intersect, or unlock capabilities through research or technical knowledge. Their ordering, dependencies, trigger mechanisms, and any mandatory versus optional arcs remain open.

| Candidate arc | Possible subject and gameplay progression (not an approved feature list) |
|---|---|
| Drones | History, carrying capacity, speed and possible autonomy |
| Nanotechnology | Manufacturing and repair |
| Agriculture | Biological scarcity, plant knowledge and cultivation |
| Animal husbandry | Redistribution, meat allowances and care |
| Virtual reality and currency | Virtual access, proof-of-work activities, economy |
| Communications | Satellite history and remote information |
| Cloning and memory | Colony origins, cleaning procedures and identity |
| Cryogenics | History of sleep technology and long-term planning, without automatic awakening |

Knowledge as progression could integrate narrative with practical gameplay rather than adding a separate collectible checklist. Specific unlocks beyond the owner's drone example, the nature of the lore, age-appropriate presentation, and inter-arc dependencies are not settled.

## 5. Virtual reality and the economy

**Established premise:** Virtual mining is part of the proof-of-work economy. The distinction between abundant energy and scarce food is intentional setting context; its exact economic logic has not been chosen.

Open possibilities: puzzle-based mining, exploration of a digital environment, construction or optimization of processing systems, or other enjoyable nonviolent gameplay. No choice among them. Whether virtual reality is accessible only while awake is especially important: access during cryogenic sleep could undermine committed time progression and needs explicit discussion.

The detailed economy remains deferred: pricing, income, purchasing power, transactions, meat allowances, private/collective ownership, markets, jobs and player authority. A simulated independent economy may be useful, but the earlier bakery and household examples are not product requirements. Do not infer that global economic simulation, NPC businesses, or settlement-management mechanics are necessary for the first playable game.

## 6. Identity and long-term continuity

The player starts without memories yet retains later experiences over decades and cleaning procedures, as established in the premise. This invites exploration of chronology versus biological age, memory retention, relationships across absences and changes in the world over long periods.

Open: how and when cleaning occurs, whether other clones know about it, whether the same body persists, biological aging during sleep, NPC continuity, and how much of the broader society is represented. Avoid prematurely selecting body transfer, immortality, compulsory procedures or a world-saving narrative.

## 7. Next discussion directions

These are candidate design questions, not new owner-approved features or a milestone sequence. The planner recommends starting with awake-time activities, farming and automation before designing detailed economics or architecture.

| Direction | Question |
|---|---|
| Everyday activities | What does the player enjoy doing while awake? Which physical steps are meaningful rather than repetitive? |
| Farming and ecology | Are soil, seasons, weeds, crop rotation, water, insects and by-products interacting processes or simpler independent models? Could perennial crops support different sleep patterns? |
| Construction and technology | What is built manually, by drones or through long-running processes? Does automation reduce work, extend sustainable absences, increase yield or all three? |
| Virtual reality | What enjoyable activity constitutes mining, and what temporal constraints apply? |
| Economy | Why do people need currency, how do allowances work, and what is simulated versus represented? |
| People and relationships | Who lives alongside the player? How do relationships persist across absences, years and decades? |
| Exploration | What is accessible outside the farm, and how are other colonies discovered? |
| Quest design | How do arcs reveal systems, intersect, and progress during long periods? |
| Identity | What happens through cloning, memory cleaning and aging? |

No decision to implement a comprehensive ecological simulation, an independent virtual game, a forecasting dashboard, or full regional economy has been made.

## 8. Implications for the shared engine (hypotheses)

| Zombie survival | Farm-Punk |
|---|---|
| Real-time gameplay except sleep; attention and exposure | Realistic relative durations and committed time advancement; preparation and neglect |
| Short, spatial, phased activities | Potentially shared activity concepts plus long-running processes |
| Large groups of simple zombies; aggregate and dormant representations | Long-term ecology, maintenance, automation and economic processes; population complexity still open |
| Persistent environmental consequences | Persistent farm and societal change across decades |
| Attention overlays, rendering fidelity and streaming | Potentially distinct physical/virtual presentation and inspection of time progression |

A useful common question is how to represent persistent activities and long-running processes without coupling their state transitions to the renderer or every frame. Efficient advancement through long intervals is a plausible Farm-Punk workload; compare fixed stepping, event-based execution and hybrid approaches only when concrete requirements are available. No universal offline simulation, determinism model, ECS library, event sourcing, or rendering architecture is selected. Actual shared scope requires further game design and examination of existing engine capabilities.

Revalidate when owner decisions, prototypes or playtests materially change the concept. Promote actual requirements to normal project authority before implementation. This record neither authorizes implementation nor chooses which game comes first.
