# Farm-Punk — initial game concept

Last updated: 2026-12-11. Current owner concept research, not a final game design, operative specification or ready implementation milestone.

## Context and provenance

Owner discussion in Game Simulation, 2026-12-10–11: initial Necesse/Stardew Valley-inspired farming/economics concept, subsequent Farm-Punk setting and time mechanic, clarification of committed cryogenic sleep and livestock redistribution, discussion of possible next directions, and subsequent owner clarifications on involuntary VR, spatial distortion, encounter clearance and reset, fear, rescue, item modifiers, fitness and daily energy. The earlier proposals for autonomous markets, employment, player-owned enterprises and settlement management are exploratory; the owner explicitly set that discussion aside to establish the Farm-Punk tale first. Do not treat those proposals as accepted mechanics.

Related: [game-led engine pivot](game-led-engine-pivot-2026-12-10.md), [zombie survival game](zombie-survival-game-concept-2026-12-11.md), [roadmap](project-direction-and-roadmap.md). No playtest, simulation benchmark, architecture audit or technology decision supports the concept yet. Distinguish owner directions below from exploratory extensions.

## 1. Identity and setting

**Owner direction:** A Farm-Punk tale suitable for children and adults, set far in the future. The physical world is peaceful and nonviolent; virtual combat is allowed and provides perceived fear rather than physical injury. This refines the original nonviolent direction. Peaceful gameplay coexists with darker societal lore. It is not necessarily a conventional settlement-management game.

The initial fictional setting includes:

- Nanotechnology, personal drones, nearly synthetic meat and microreactors providing effectively unlimited energy.
- Global communications hosted by self-repairing satellites.
- Virtual reality eye implants, or augmented reality (the precise distinction is open).
- Human cloning.
- A global Bitcoin-like economy with proof of work involving mining in virtual reality.
- Animals die of old age and are processed into a basis for synthetic meat. Food is prohibitively expensive for all but the wealthy; people need to grow food and raise animals to obtain food or meat allowances.
- Islands of cloned people used to supply the wealthy with food. The player is a clone who initially has no memories and somehow retains memories over decades and through cleaning procedures.

The means by which clone colonies supply food, nature of the cleaning procedures, societal governance, and mechanisms of economic scarcity are not established beyond the stated premise. Do not infer that the clones themselves are used as meat; this was an unconfirmed planner interpretation. Preserve the peaceful physical world and age-appropriate direction, including virtual encounters.

**Exploratory:** A rural visual identity juxtaposing gardens, wooden structures and animals with advanced machinery. The tension between technological abundance and economic scarcity could be discoverable through lore, without choosing an explanation now. Ownership, access to biological resources, legacy institutions and constraints on authenticated virtual work are possible questions, not established world rules. Avoid introducing actual cryptocurrency transactions, mandatory economic realism, or physical violent conflict as requirements.

## 2. Time as the central mechanic

**Owner direction:** Activities have approximately realistic world-time durations relative to each other: building a house takes weeks; crops grow over seasons; animal care takes ongoing time. The player can enter cryogenic sleep, potentially being initially required to do so. To make progress the player must wait, but the rest of the world also changes: weeds may overgrow a farm without care, structures deteriorate without maintenance, and the economy can deteriorate.

**Owner clarification:** No automatic wake-up, at least until playtesting warrants reconsideration. The player must anticipate an appropriate sleep interval and live with the consequences of the chosen duration. The anticipation itself is part of the core loop. Do not introduce automatic early awakening on crop maturity, resource shortages, construction completion, animal-care needs, maintenance events or messages.

![Committed time progression](diagrams/farm-punk-committed-sleep.svg)

The depicted processes and their order are illustrative, not fixed durations, thresholds, or a scheduler design. Time advances for all relevant ongoing processes. VR is awake-time gameplay only, never a way to play during cryogenic sleep. A day spent in VR counts as an ordinary world day. Distinguish daily rest within an awake period from long-duration cryogenic sleep. The exact active-play time scale, sleep bounds, initial forced sleep, passive progression, and how information is exposed are open.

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

## 5. Involuntary VR, exploration and encounter clearance

**Owner direction:** VR is an accident from the player's perspective, not an activity that the player starts or stops at will. Entering a region can involuntarily trigger a virtual manifestation. There is no physical-world enemy threat; the player experiences fear and obstacles in VR. Clearing a forest, for example, unlocks that forest for ordinary physical use. VR is not a separate selectable mining world and is not playable during cryogenic sleep.

The owner selected **spatial distortion** rather than a purely visual reinterpretation or completely unrelated level. Recognizable landmarks connect the physical and virtual regions, but VR introduces obstacles and altered routes that feel real to the player and obstruct access. Encounter geometry may differ from physical geometry. Exactly how the illusion works, and how the player moves through it, are open.

### Persistent and repeatable encounters

**Owner direction:** Encounters are typically predictable and clearance is permanent. Ordinary regions should remain accessible after clearance. Some locations may instead be roguelike repeatable encounters. The owner's example is an entrance to a volcano on a Hawaiian island: virtual safety/security prevents entry, and the mechanism reactivates when the player leaves. The player can nevertheless try to overcome it. This is a fictional location example, not a selected real-world map or an invitation to enter actual hazardous sites.

| Encounter type | Clearance and access |
|---|---|
| Ordinary regional manifestation | Involuntary encounter on entry to an uncleared region; successful clearance unlocks ordinary use of the physical region persistently. |
| Repeatable security manifestation | Involuntary encounter at a protected location; successful clearance allows temporary access; leaving reactivates the security mechanism. |

![Conceptual regional encounter lifecycle](diagrams/farm-punk-vr-encounters.svg)

**Exploratory:** Repeatable locations could vary their virtual routes, obstacles, opponents and objectives while retaining physical landmarks. Resetting security need not restore consumed physical resources. Hybrid authored/procedural encounter generation is a candidate, not an approved generation algorithm or required property of every security encounter. Exact activation boundaries, reset scope, defeat/retreat progress retention and rules for encounter objectives remain open. No specific number of encounters or permanent/repeatable ratio is fixed.

The explanation for involuntary VR remains unknown: malfunction, safety/access-control infrastructure, proof of work, or a clone-specific condition are potential narrative questions, not established causes. The volcano example establishes a virtual security mechanism for that location type, not a universal explanation for all manifestations.

### Fear, retreat and rescue

**Owner direction:** Fear plays the role of HP. It is not physical damage. Too much fear causes the player to faint; a mysterious drone picks them up and brings them home. The player can also choose to leave at designated points when an encounter becomes too much. This is distinct from freely switching VR off. The intended tone is that recognizing one's limits is a legitimate action, not something to punish as defeat.

| Outcome | Established consequence |
|---|---|
| Clearance | Physical access according to the encounter type. |
| Voluntary retreat | Leave at an available exit point without requiring clearance. |
| Overwhelming fear | Faint; mysterious drone transports player home. |

No physical combat deaths or injuries are implied. Numerical fear scale, recovery, retreat placement, reward loss, encounter persistence, rescue travel duration, and other costs remain open. The rescue drone has a possible warm personal story arc: perhaps absent parents still care for the player somehow. The owner has not developed that explanation yet. Do not establish the drone's operator, identity, relation to the player or origin as fact. The contrast between unexplained technology and personal care is a candidate narrative direction.

### Dual-use items and randomized modifiers

**Owner direction:** Ordinary physical items gain randomized Diablo-like virtual modifiers. Virtual weapon class is rooted in the physical item type: a cooking spoon becomes a maul, for example. The underlying item remains an everyday object outside VR. This connects physical exploration and equipment collection to the encounter loop.

**Agreed direction, details open:** Separate item type/class from individual modifiers. Favor stable item-instance modifiers rather than rerolling them on every activation; identification reveals existing properties rather than generating them. The owner's tentative identification progression is discovery during usage, an optional analyzing device, and a permanent identification skill late in the game. Exact discovery timing, whether all or some modifiers are revealed per use, and what the device or skill can reveal remain open.

![Dual-use equipment and progressive identification](diagrams/farm-punk-vr-equipment.svg)

The spoon-to-maul mapping is the owner's concrete example; other mappings (rake/polearm, frying pan/shield), attribute categories, rarity tiers, numerical stats and whether clothing/accessories also receive virtual properties are illustrations only. No fixed item taxonomy, combat formula or loot model is selected.

### VR time and cost

**Owner direction:** Time spent in VR is normal world time; a day in VR is still a day spent. Other ongoing world processes continue. No special VR time scale or cryogenic meta-play is implied.

**Tentative first-playtest direction:** Time alone is probably enough pressure, since the player needs ordinary rest and has chores to perform. The owner considered physical energy consumption for virtual endeavors but was concerned it would be too much. Initially test without an additional VR-specific physical-energy drain; revisit on gameplay evidence. This is not a final decision that VR can never consume energy.

The relationship between in-game time and player wall-clock time, behavior at ordinary rest deadlines, and how rescue/retreat interacts with scheduling remain open.

## 6. Fitness, nutrition and daily work capacity

**Owner direction:** Initially the player needs exercise and healthy food to gain the energy to perform chores during a day. Daily energy applies to a day, not the entire period between cryogenic sleeps. Fitness benefits are lost during longer cryogenic sleep. Storyline progress and money enable the player to begin circumventing these restrictions during mid/late game.

![Daily energy and fitness across sleep](diagrams/farm-punk-fitness-and-time.svg)

A candidate model, broadly aligned with the agreed direction, distinguishes longer-term fitness from daily energy. Immediate short-term exhaustion as a separate stamina resource is optional, not an accepted additional requirement. Ordinary daily rest is different from long-term cryogenic sleep. Exercise, nutrition and daily work choices affect the player, while long sleep also changes the farm and its ongoing processes.

**Exploratory:** Physical chores might contribute to fitness, reducing repetitive exercise; dietary quality, variety and sufficient food could matter without detailed nutrient accounting. Later preservation, conditioning, nutritional synthesis or metabolic assistance are possible technologies. Specific decay curves, energy budgets, day lengths, food categories, recovery rates, skill/technology names and unlock conditions are not selected. The effect of virtual activity on energy is the tentative playtest question described above. Fear and physical work capacity have distinct roles; their numerical coupling, if any, remains open.

The broader progression hypothesis is that knowledge and technology gradually remove early-game friction while retaining the world's underlying consequences. This is not a mandate to build a technology tree or automate every constraint.

## 7. Virtual mining and economy — next discussion

**Established premise:** Virtual mining is part of the Bitcoin-like proof-of-work economy. Abundant energy and scarce food remain intentional setting context. Mining should be discussed in the context of involuntary VR and the usual mine-and-fight gameplay, not assumed to be a voluntary separate world or a passive income minigame.

**Unresolved:** The owner is recollecting their intentions about mining. Do not settle how mining generates currency, whether it involves harvesting deposits, clearance rewards, puzzle/computational work, or a combination. These are previous planner alternatives only. No relationship between combat, mining yield, physical extraction, repeatable rewards, item acquisition and the wider currency supply has been selected.

Detailed economics remain deferred: pricing, income, purchasing power, transactions, meat allowances, private/collective ownership, markets, jobs and player authority. A simulated independent economy may be useful, but the earlier bakery and household examples are not product requirements. Do not infer that global economic simulation, NPC businesses, or settlement-management mechanics are necessary for the first playable game.

## 8. Identity and long-term continuity

The player starts without memories yet retains later experiences over decades and cleaning procedures, as established in the premise. This invites exploration of chronology versus biological age, memory retention, relationships across absences and changes in the world over long periods.

Open: how and when cleaning occurs, whether other clones know about it, whether the same body persists, biological aging during sleep, NPC continuity, and how much of the broader society is represented. Avoid prematurely selecting body transfer, immortality, compulsory procedures or a world-saving narrative.

## 9. Next discussion directions

These are candidate design questions, not new owner-approved features or a milestone sequence. The immediate next topic is mining, once the owner has recollected their intentions. Awake-time activities, farming and automation remain subsequent design surfaces; detailed economics and architecture are deferred.

| Direction | Question |
|---|---|
| Everyday activities | What does the player enjoy doing while awake? Which physical steps are meaningful rather than repetitive? |
| Farming and ecology | Are soil, seasons, weeds, crop rotation, water, insects and by-products interacting processes or simpler independent models? Could perennial crops support different sleep patterns? |
| Construction and technology | What is built manually, by drones or through long-running processes? Does automation reduce work, extend sustainable absences, increase yield or all three? |
| Virtual reality and mining | What constitutes mining and proof of work within the established involuntary encounters? How are rewards, fear recovery, retreat and repeatable encounters balanced? |
| Economy | Why do people need currency, how do allowances work, and what is simulated versus represented? |
| People and relationships | Who lives alongside the player? How do relationships persist across absences, years and decades? |
| Exploration | What is accessible outside the farm, and how are other colonies discovered? |
| Quest design | How do arcs reveal systems, intersect, and progress during long periods? |
| Identity | What happens through cloning, memory cleaning and aging? |

No decision to implement a comprehensive ecological simulation, an independent virtual game, a forecasting dashboard, or full regional economy has been made.

## 10. Implications for the shared engine (hypotheses)

| Zombie survival | Farm-Punk |
|---|---|
| Real-time gameplay except sleep; attention and exposure | Realistic relative durations and committed time advancement; preparation and neglect |
| Short, spatial, phased activities | Potentially shared activity concepts plus long-running processes |
| Large groups of simple zombies; aggregate and dormant representations | Long-term ecology, maintenance, automation and economic processes; population complexity still open |
| Persistent environmental consequences | Persistent farm and societal change across decades |
| Attention overlays, rendering fidelity and streaming | Spatially anchored virtual distortion, clearance/reset lifecycle, and inspection of time progression |

Additional candidate workload questions include physical versus virtual region state and navigability, stable item instances with game-specific modifiers and knowledge, and encounter outcomes versus persistent physical-world changes. These are game-derived questions, not a mandate for shared combat, inventory, procedural generation or quest frameworks. A useful common question is how to represent persistent activities and long-running processes without coupling their state transitions to the renderer or every frame. Efficient advancement through long intervals is a plausible Farm-Punk workload; compare fixed stepping, event-based execution and hybrid approaches only when concrete requirements are available. No universal offline simulation, determinism model, ECS library, event sourcing, or rendering architecture is selected. Actual shared scope requires further game design and examination of existing engine capabilities.

Revalidate when owner decisions, prototypes or playtests materially change the concept. Promote actual requirements to normal project authority before implementation. This record neither authorizes implementation nor chooses which game comes first.
