# Farm-Punk — initial game concept

**Current economy direction (2026-12-24):** [Farm-Punk economy and resource control](farm-punk-economy-and-resource-control-2026-12-24.md) supersedes earlier open ownership, employment and pricing proposals. No permanent ownership model or dedicated economy subsystem; temporal claims and access control. Player-placed stocked trade machines with player-configured fixed ratios; no direct clone-to-clone trading initially. Clones autonomously participate; input provenance is unrestricted by initial trade rules. Subjective valuation, replenishment and balancing remain game-design work. Earlier economy examples are historical where inconsistent.


Last updated: 2026-12-16. Current owner concept research, not a final game design, operative specification or ready implementation milestone.

## Context and provenance

Owner discussions in Game Simulation, 2026-12-10–16: initial Necesse/Stardew Valley-inspired farming/economics concept, subsequent Farm-Punk setting and time mechanic, clarification of committed cryogenic sleep and livestock redistribution, discussion of possible next directions, and subsequent owner clarifications on involuntary VR, spatial distortion, encounter clearance and reset, fear, rescue, item modifiers, fitness and daily energy, followed by goal-oriented mining, virtual resource applications, natural versus synthesized materials, appearance composition, agricultural depth, the equatorial setting without a required seasonal cycle, and owner-approved recruitment-driven population growth, needs-driven specialization and hybrid colony ownership/autonomy. Earlier economic examples were deferred while establishing the tale; the later owner-approved direction supersedes that deferral at the conceptual level. The 2026-12-16 owner follow-up further establishes voluntary work, needs/skills/friendships, local stock-based exchange without external trade, recruitment through discovery and quests, and clone replacement with memory loss and late-game cryogenic beds. Two independent decision-making dimensions are proposed for investigation; detailed property, decision, compensation and price rules remain open.

Related: [game-led engine pivot](game-led-engine-pivot-2026-12-10.md), [zombie survival game](zombie-survival-game-concept-2026-12-11.md), [roadmap](project-direction-and-roadmap.md). No playtest, simulation benchmark, architecture audit or technology decision supports the concept yet. Distinguish owner directions below from exploratory extensions.

## 1. Identity and setting

**Owner direction:** A Farm-Punk tale suitable for children and adults, set far in the future. The physical world is peaceful and nonviolent; virtual combat is allowed and provides perceived fear rather than physical injury. This refines the original nonviolent direction. Peaceful gameplay coexists with darker societal lore. It combines individual farming and adventure with gradual, player-influenced colony development; the player is a founder and economic participant rather than necessarily a permanent administrator of every inhabitant. **Owner setting clarification (2026-12-12):** the island is near the equator; a conventional seasonal gameplay cycle is unnecessary. The island is large; inhabitants can discover the settlement by chance or be found during quests. Exact geography and weather model are not selected.

The initial fictional setting includes:

- Nanotechnology, personal drones, nearly synthetic meat and microreactors providing effectively unlimited energy generation; energy is abundant but not free to the player. The reason for the cost remains undecided.
- Global communications hosted by self-repairing satellites.
- Virtual reality eye implants, or augmented reality (the precise distinction is open).
- Human cloning.
- A global Bitcoin-like economy with proof of work involving mining in virtual reality.
- Animals die of old age and are processed into a basis for synthetic meat. Food is prohibitively expensive for all but the wealthy; people need to grow food and raise animals to obtain food or meat allowances.
- Islands of cloned people used to supply the wealthy with food. The player is a clone who initially has no memories and somehow retains memories over decades and through cleaning procedures.

The means by which clone colonies supply food, nature of the cleaning procedures, societal governance, and mechanisms of economic scarcity are not established beyond the stated premise. Do not infer that the clones themselves are used as meat; this was an unconfirmed planner interpretation. Preserve the peaceful physical world and age-appropriate direction, including virtual encounters.

**Exploratory:** A rural visual identity juxtaposing gardens, wooden structures and animals with advanced machinery. The tension between technological abundance and economic scarcity could be discoverable through lore, without choosing an explanation now. Ownership, access to biological resources, legacy institutions and constraints on authenticated virtual work and energy access are possible questions, not established world rules. Avoid introducing actual cryptocurrency transactions, mandatory economic realism, or physical violent conflict as requirements.

## 2. Time as the central mechanic

**Owner direction:** Activities have approximately realistic world-time durations relative to each other: building a house takes weeks; crops develop over their own realistic relative growth durations; animal care takes ongoing time. The player can enter cryogenic sleep, potentially being initially required to do so. To make progress the player must wait, but the rest of the world also changes: weeds may overgrow a farm without care, structures deteriorate without maintenance, and the economy can deteriorate.

**Owner clarification:** No automatic wake-up, at least until playtesting warrants reconsideration. The player must anticipate an appropriate sleep interval and live with the consequences of the chosen duration. The anticipation itself is part of the core loop. Do not introduce automatic early awakening on crop maturity, resource shortages, construction completion, animal-care needs, maintenance events or messages.

![Committed time progression](diagrams/farm-punk-committed-sleep.svg)

The depicted processes and their order are illustrative, not fixed durations, thresholds, or a scheduler design. Time advances for all relevant ongoing processes. VR is awake-time gameplay only, never a way to play during cryogenic sleep. A day spent in VR counts as an ordinary world day. Distinguish daily rest within an awake period from long-duration cryogenic sleep. The exact active-play time scale, sleep bounds, initial forced sleep, passive progression, and how information is exposed are open.

**Exploratory:** Automation could make longer absences sustainable through weeding, feeding, maintenance or resource transport; it should not remove the need to choose a wake-up time. Knowledge of plant development, resource use and construction duration could make choices understandable. Forecasting is an optional UI/gameplay candidate, not an accepted requirement. Consider whether information is learned through experience, explicit estimates or both. Avoid arbitrary punishment and excessive repetitive maintenance; playtest whether preparation and competing deadlines create satisfying choices.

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

## 7. Goal-oriented mining, virtual resources and manufacturing

### Mining is a means, not an end

**Owner direction (2026-12-12 follow-up):** Mining is undertaken to reach a goal. In addition to extracting virtual resources, the player mines to clear areas, reach points of interest (POIs) and defeat foes. Mining is part of the involuntary VR encounter and exploration loop, not a separate self-purpose or a passive income minigame. The global Bitcoin-like proof-of-work premise remains in place.

![Goal-oriented mining](diagrams/farm-punk-goal-oriented-mining.svg)

Mining, combat and exploration can complement one another. The owner examples establish the purposes, not a mandatory sequence or a requirement that every encounter include all three.

**Exploratory:** Mining could open blocked routes, reveal concealed locations, create space around an opponent or provide access to an encounter objective. Alternate routes could trade time, excavation effort, fear exposure and resource opportunities. Some obstacles may need to be non-excavatable to preserve meaningful encounter design. Mining virtual obstacles should not automatically destroy corresponding physical objects or deplete real-world deposits; this is a planner proposal consistent with the distinction between physical geography and virtual distortion. The exact mapping between virtual changes and persistent clearance remains open.

Everyday physical tools could also have virtual mining capabilities, with randomized modifiers or later upgrades affecting excavation speed, material effectiveness or resource yield. The same item might serve both combat and excavation. A spade as excavation tool, screwdriver as precision tool and maul as a way to remove brittle obstacles are illustrative mappings, not selected classes. Do not prescribe a tile-based map, hardness/durability system, separate mining stamina, mining quotas, or universal destructibility. Ordinary world time is already a cost, and fear constrains encounters; additional mining costs are playtest questions.

### Virtual resources are useful resources, not just currency

**Owner direction:** Extracted resources are virtual but fulfill purposes analogous to ordinary resources. They have several applications:

- Powering equipment initially: energy is abundant but not free. The reason for the cost remains to be decided.
- Upgrading virtual weapons.
- Exchanging virtual resources into the fictional Bitcoin-like currency.
- Paying for synthesis of materials (refined below into the current natural/synthesized distinction).

![Natural, biological and virtual resource flows](diagrams/farm-punk-resource-domains.svg)

**Exploratory:** The player may have meaningful choices between immediate use, upgrading equipment, manufacturing and exchange. Resource types may have overlapping applications rather than behaving as interchangeable colored currencies. Energy, structural, computational, enhancement and rare resources are illustrative categories, not an adopted catalogue. Whether expenditure uses specific resources, generic units, multiple inputs or recipes, and how availability and scarcity are balanced, remains open. Do not assume currency-to-resource conversion, fixed or floating exchange rates, direct clearance payments, automatic reward extraction, a global market simulation or any actual cryptocurrency integration. The owner's confirmed direction is that resources can be exchanged **into** currency; other directions of exchange need discussion.

Upgrading existing virtual weapons is established. Keeping innate randomized item properties and subsequent enhancements separately identifiable is a candidate model. Upgrade scope, costs, caps, stat changes, specialization, mining effects, rarity and whether upgrades can add or reroll modifiers are open. Illustrative upgraded cooking spoons do not establish an item progression tree.

### Abundant energy is not free

**Owner direction:** Energy generation is effectively unlimited in the setting, but usable energy costs the player, particularly initially. The fictional explanation remains undecided.

Candidate explanations discussed: authenticated consumption allowances; reactor or infrastructure access licensing; conversion, distribution and maintenance costs; historical economic policy; or a virtual-resource-based allocation system. These are alternatives, not selected world rules. A later quest arc or technology may enable the player to reduce/circumvent energy costs, but independent reactors, bypasses, and exact progression are not yet established. Do not confuse physical player energy/fitness with equipment power.

### Natural materials and nanotechnological synthesis

**Current owner preference, not an exhaustive material taxonomy:** Use natural resources for walls and other non-electrical, non-metal objects where appropriate. Metal and circuitry are synthesized and constructed by nanomachines against virtual resources. Biological production remains rooted in growing food and caring for animals under the existing setting premise. The split supports the coexistence of traditional material gathering, farming and advanced technology rather than replacing every physical resource with VR mining.

| Domain | Current purpose |
|---|---|
| Natural materials | Physical gathering and conventional construction, e.g. timber for walls and non-metal/non-electrical items. |
| Biological resources | Farming, animal care and food/allowances. This is a gameplay distinction within physical resources, not a mandatory disjoint inventory taxonomy. |
| Virtual resources | Power access, virtual weapon upgrades, conversion into currency, synthesis/manufacture of metal and circuitry. |

A hybrid object may combine conventional materials and synthesized technological parts. Examples: a timber wall uses natural materials; a greenhouse could combine conventional structure with synthesized controls; an automated irrigation system could combine conventional infrastructure and manufactured pumps/sensors. A drone may be synthesized/constructed from technological components. These are illustrations of the boundary, not accepted recipes. Glass, clay, fibres, composites and other borderline materials have not been individually classified.

**Planner hypothesis:** Nanomachines could manufacture complete technological objects, not just individual ingredients, with a meaningful manufacturing duration consistent with the existing time mechanic. Drones could perform macroscopic work such as carrying, construction and maintenance, while nanomachines manufacture metal/electrical components or devices. No fixed division of labor or dedicated workstation/site nanomachinery is approved. The owner specified synthesis and construction against virtual resources, not an implementation of molecular physics or a mandatory supply chain.

**Open:** The actual physical feedstock/energy mechanism (local matter, supplied infrastructure, authorization or other), whether the player must handle feedstock or recycling, the boundary between components and finished products, on-site versus dedicated manufacturing, fabrication duration and cost, natural-resource processing, material recipes, and the role of drones. Avoid adding ore mining, elemental inventories or mandatory feedstock logistics merely to justify synthesis. The planner favors tangible natural gathering and time-dependent advanced manufacturing without unnecessary additional production chains; this remains a proposal.

### Integrated progression

A candidate example illustrates the relationship between the loops: mine virtual obstacles to reach a forest encounter objective; acquire virtual resources; clear the manifestation; gain normal access to physical timber; combine natural construction materials with synthesized technological parts. This does not mandate that every cleared region provides all resource types, that every encounter awards currency, or that physical materials are automatically collected on clearance.

A possible consequence of the resource split is that VR remains useful even if energy restrictions become less important, because equipment upgrades and manufactured technology can still consume resources. The actual repeatable resource supply, sinks, balancing and long-term necessity of VR are open. Permanent regional clearance and repeatable security manifestations retain their established distinction.

### Economy — unresolved design surfaces

Mining's goals, the four uses of virtual resources, and the natural-versus-synthesized material direction are now established or preferred as indicated above. The exact relationship to proof of work and the fictional monetary supply, yields, exchange, resource types, upgrade/synthesis rules and energy pricing remain unresolved. Detailed monetary and market mechanisms remain open within the owner-selected local stock-and-exchange model: requested compensation, purchasing power, transaction semantics and meat allowances. No external trade is planned. The established fictional currency, virtual-resource conversion, energy access, synthesis and livestock redistribution are distinct setting/game systems; their compatibility with the local economy and boundary conditions need discussion, not an external merchant or trade network. The accepted local economic direction is now described in section 11: needs-driven specialization, paid work, spending and a hybrid of player-managed and independently acting inhabitants. Earlier bakery and household examples remain illustrations, not specific feature obligations. Do not infer that global economic simulation or every possible enterprise is required for the first playable game.

## 8. Identity and long-term continuity

The player starts without memories yet retains later experiences over decades and cleaning procedures, as established in the premise. This invites exploration of chronology versus biological age, memory retention, relationships across absences and changes in the world over long periods.

**Owner clarification (2026-12-16):** Settlers age, accumulate memories (including friendship status), die, and are replaced by young clones who lose the accumulated memories. Late-game purchasable cryogenic beds for settlers allow preservation of memory. See the lifecycle discussion in section 11. The player's unusual memory retention remains distinct from ordinary settlers. Open: the mechanism and timing of cleaning/replacement, whether skills persist, how beds preserve memory and affect aging or availability, and the player's own biological continuity. Avoid prematurely selecting body transfer, immortality, compulsory procedures or a world-saving narrative.

## 9. Appearance, life stages and condition

**Owner discussion and accepted research basis (2026-12-12):** Consider clothing, colors and development stages for characters, animals and plants as gameplay-facing systems. The owner accepted the proposed general basis after limiting biological complexity. The concrete composition/rendering techniques, visual style, asset format, state granularity and gameplay effects below are candidates, not selected implementation contracts.

### Common appearance dimensions

| Dimension | Meaning and candidate examples |
|---|---|
| Composition | Combine body, hair, clothing and equipment or other relevant visual parts. |
| Individual variation | Stable selected colors, patterns, markings and limited differences in proportions. |
| Development | Species-specific age/growth stages and significant anatomical or structural changes. |
| Condition | State-dependent effects such as wear, dirt, wetness, wilting or discoloration, where the corresponding simulation warrants them. |

![Appearance dimensions and simulation state](diagrams/farm-punk-appearance-dimensions.svg)

Avoid coupling every combination of appearance traits, clothing, stage and condition into a separately authored full sprite. Candidate approaches include authored base assets, layered composition, independent color channels with palette substitution or masks, stable constrained randomization, limited size interpolation between authored stages, and condition-specific artwork or effects when needed. Preserve authored shading and plausible color combinations rather than unrestricted random RGB tinting. Which elements and effects are visible depends on the selected game perspective, art style, animation and resolution. A candidate separation is appearance definitions plus persistent instance traits, simulation state and visual resolution/rendering; rendering should not itself advance biological or gameplay state. No shared appearance framework, shader or asset schema is selected.

### Characters and clothing

Compositional bodies, hair, facial features, garments, footwear, headwear and accessories are candidate visual parts. Independent color regions (e.g. main fabric, secondary fabric, trim) could support variation without duplicating sprites for every color combination. Clothing may be an actual equipped item with physical identity distinct from its appearance, rather than only a cosmetic selection. The clothing slots, customization interface, dyeing, pattern inventory, body types, character aging and whether appearance is player-selected or generated remain open.

Possible Farm-Punk uses include personalization, identity, comfort and visual condition; the zombie game may additionally use protection, storage, footwear-related sound or movement. Those specific gameplay effects are proposals. The two games need not share clothing gameplay rules, even if they can share some composition capabilities. Zombie crowd presentation and clothing already have their own concept research; this follow-up does not change those decisions.

### Animals and plants

**Owner scope boundary:** Genetics and deep biological simulation were initially considered but would add too much complexity relative to their role among many mechanics. Do not plan genetic crossbreeding, inheritance simulation, chromosomes or phenotype generation as part of this design basis. Farming should still have meaningful depth, particularly soil and nutrition, without becoming a comprehensive biological simulation.

Candidate animal representation: species and optionally authored breeds/varieties; constrained individual colors and stable markings; species-specific life stages (juvenile, adult, etc. as appropriate); size and proportions that reflect development; visible condition where care or age matters. Individual animals should ideally remain recognizable as they mature through sleep intervals. Authored varieties are not a genetics system. Whether breeding, reproduction, detailed animal nutrition, sex-specific appearances or distinct old-age artwork matter is open.

Candidate plant representation: species and optionally authored cultivars; development stages tied to meaningful growth or production (germination, vegetative growth, flowering, immature/ripe fruit, maturity, senescence or dormancy where relevant). Single-harvest, repeat-harvest and perennial lifecycle models are useful illustrative distinctions, not a required universal state machine. Age/structural development and reproductive production may be separate, particularly for trees. Growth values could be continuous in simulation while artwork uses a manageable number of authored stages, optionally interpolating size where visually appropriate. No universal stage count, crop catalogue or reproduction mechanics are selected.

Appearance should ideally help the player understand simulation state through observation, e.g. distinguishing ripe from immature fruit or recognizing wilt/discoloration as a potential condition cue. Do not imply that every biological problem is visually diagnostic or that visual effects must substitute for all explicit inspection information. Visible aging and maturation across decades could make the passage of time tangible. The extent of human aging, structural weathering and clothing wear remains subject to their own gameplay decisions.

## 10. Equatorial climate and bounded agricultural depth

**Owner direction:** The island is near the equator; seasons are not needed as a gameplay mechanic. This replaces earlier seasonal crop/planning examples. Use plant-specific growth and production durations rather than a compulsory spring/summer/autumn/winter planting or appearance schedule. Equatorial setting does not imply constant weather or identical environmental conditions everywhere. Rainfall, moisture variation, weather and any wetter/drier periods are possible design inputs, not an accepted seasonal cycle. No forced seasonal sprite matrix, winter dormancy or calendar-gated crop rules are implied. Species-specific dormancy or other lifecycle behavior can be discussed separately if useful.

**Owner direction:** Give farming depth through soil and nutrition but keep the biological model bounded. The following candidate relationships describe the agreed general basis; the owner has not selected exact variables, formulas, granularity or management mechanics.

| Candidate input | Potential consequence |
|---|---|
| Soil type/composition | Suitability for particular crops |
| Nutrient availability | Growth, productivity, quality |
| Moisture/water | Growth and water requirements |
| Organic matter | Longer-term fertility |
| Weeds | Competition for resources |

![Candidate soil and crop relationships](diagrams/farm-punk-soil-and-growth.svg)

The aim is meaningful interacting conditions rather than unrelated bonuses or a detailed molecular/ecological model. Candidate practices include fertilization, composting, irrigation, crop rotation and weed management. A small number of nutrient categories may suffice (nitrogen/phosphorus/potassium are illustrative only). Different crops may have different needs and effects on soil. Do not assume nutrient replenishment by particular crops, a specific fertility formula, pest/pollination system, soil chemistry or a mandatory resource list. Crop yield, quality and growth consequences remain to be designed.

Soil granularity is unresolved: per location/tile, per managed plot, or a hybrid with spatially variable natural soil and aggregated managed-plot properties. The planner favors investigating the hybrid to make player and drone management practical, but no plot system, tile geometry or aggregation rules are selected.

Long-duration sleep should advance relevant agricultural processes without rendering each intermediate stage. Mature perennial plants could produce repeatedly during absences if their conditions permit; collection, spoilage, plant mortality, regrowth, resource consumption and automation behavior remain open. Do not infer automatic harvesting or new wake-up conditions. Exact crop timing and offline/accelerated simulation strategy require further design.

## 11. Population, character simulation and the emerging economy

**Owner-approved direction (2026-12-12):** Population growth is governed by the player's recruitment decisions, with no human reproduction mechanic. The island should support exploration of a substantial population of hundreds or more people. Inhabitants initially attend to their own homes and may help the player; a needs system subsequently allows paid work and spending to replace some self-provisioning, supporting occupational specialization and a functioning small economy. The owner accepted the hybrid colony/autonomy direction and the preceding conceptual discussion as the research basis. This is a locked game-design direction, not a fixed feature list, performance acceptance target or implementation contract.

### Recruitment and population

- Recruitment resembles the player deciding whether someone joins a Necesse colony. The player influences population growth through those decisions, not through births.
- People are present on the island in the setting, potentially scattered around or not yet cloned. The large island provides two established recruitment routes: inhabitants discover the settlement by chance, or the player finds inhabitants during quests. The player retains the joining decision. Exact arrival and quest mechanisms remain open. Clone infertility is a possible lore explanation, not a confirmed biological fact.
- The desired scale is **hundreds or more individual inhabitants on the island**. Thousands are a possible stretch workload, not an accepted minimum, maximum or guaranteed V1.0 capacity.
- Human reproduction is excluded; this does not resolve animal reproduction or plant lifecycle mechanics.
- Initial population, finite/unlimited recruitment pool, joining prerequisites, departures, age/death timing, multiple settlements and exact geographic distribution remain open. Ordinary death and young-clone replacement are established; replacement is distinct from recruitment-driven growth. Recruitment should not silently imply arbitrary spawning or an unlimited cloning facility.

Candidate narrative progression includes encountering scattered clones or discovering cloning infrastructure; no specific origin story or recruitment quest is selected. Recruiting a new person may affect housing, consumption, available work and infrastructure, rather than merely incrementing a workforce counter.

### Hybrid ownership and autonomy

**Accepted direction, clarified 2026-12-16:** The player can establish infrastructure and organize opportunities, but the entire settlement organizes on the basis of free will. The hybrid describes the player's role as founder and economic participant alongside independent inhabitants, not an authority to compel work. No forced employment contracts. Characters decide whether to work for others or pursue self-provisioning/independent production and sale. Ownership was undecided at that time; the 2026-12-24 direction excludes permanent ownership modeling.

| Aspect | Agreed direction / remaining detail |
|---|---|
| Player role | Founder and economic participant; exact governance and administrative permissions open. |
| Homes | Inhabitants initially attend their own homes; player-provided/assigned accommodation and independently obtained/owned homes are compatible with the hybrid. Exact property rights open. |
| Work | Initial self-provisioning and possible help for the player; investigate emergent voluntary paid work and specialization. No forced assignment or employment contracts. Negotiation, compensation and opportunity selection open. |
| Production | Player and independently acting inhabitants can contribute to the economy. The mix of ownership, shared facilities, inventory access and business organization remains open. |
| Money | Can be earned and spent to satisfy needs and free time; not the mandatory intermediary for all exchange. Stock-based local trading can use requested goods/resources and potentially currency. Detailed valuation and monetary semantics open. |
| Enterprises | Both player-led and inhabitant-led economic activity fit the hybrid. Whether and how NPCs establish businesses, employ others or acquire property is not yet a selected mechanic. |

Do not treat the hybrid as a mandate for a comprehensive legal, political, corporate or household simulation, or assume mandatory direct control over each person. Possession, access, residence, legal ownership, entitlement to production output and authority to offer stock for exchange are distinct candidate semantics; their actual rules are not selected.

### Needs, time and specialization

**Accepted direction:** Needs drive activity and economic behavior. The need system should be simple but substantial enough to enable emergent behavior. Skills develop through practice. Interpersonal relationships are limited to a friendship system that factors into needs; no romance, family relationship or comprehensive psychological simulation is planned. Initially, people devote much of their effort to personal/home provisioning and may help the player. As other sources of goods/services become available, paid work and spending can allow them to focus on particular activities. Specialization should emerge from these relationships rather than be solely a scripted progression tier.

![Needs-driven economic development](diagrams/farm-punk-needs-and-specialization.svg)

Illustrative development: self-sufficient inhabitants -> cooperative exchange and paid assistance -> specialized production, services and monetary transactions. These are conceptual patterns, not mandatory distinct eras or automatic unlock thresholds. The same underlying needs may be met by different means.

| Candidate need | Self-provisioning example | Economic alternative |
|---|---|---|
| Nutrition | Grow/prepare food | Buy food or meals |
| Accommodation and maintenance | Work on one's home | Obtain accommodation or pay for work |
| Equipment power | Obtain required resources | Purchase access/services where available |
| Clothing | Acquire or make clothing | Buy garments |
| Rest | Allocate time for rest | Still requires time |
| Social/leisure | Personal activities and interactions | May include purchased goods/services |

The exact need set, urgency, thresholds and satisfaction rules remain undecided. Friendship contributes to the needs system; its exact representation and social effects are open. Social/leisure in the table is illustrative, not a selected additional need. Possible need categories include nutrition, rest, accommodation, comfort, social interaction and economic security; avoid treating the examples as a required catalogue. Skills gained by practice may improve work effectiveness and thereby encourage specialization; the progression curve and effects remain open. Money is a means of obtaining goods/services rather than itself a physiological need. The distinction between self-provisioning and buying should have consequences for time, work opportunities and personal resources; no fixed daily schedule or balancing formula is selected.

Candidate example: an inhabitant who grows food and maintains their home can devote more time to technical maintenance if compensation and available goods/services make it possible to meet those needs without doing all work personally. Payment alone does not guarantee goods exist. Availability, affordability, work choice and actual transactions need later design. No assumption of universal cash wages, a particular job market, price formation mechanism, currency issuer or market-clearing algorithm. Local goods-for-goods/mixed-resource exchange is now established at the conceptual level (see trading below).

### Activities, jobs and occupations

A useful conceptual separation is activity (water plants), job (maintain a specific plot) and occupation (farmer). Inhabitants may initially do a variety of activities before specializing. Occupations should relate to actual supported gameplay, not just labels.

Candidate occupations include farming/animal care, construction/carpentry, cooking/food production, drone operation/maintenance, trade, transport/logistics and nanotechnology operation. These are examples rather than an approved profession catalogue. Skills develop through practice; skill categories, progression, job priorities, working hours, output ownership and whether/how NPCs become employers remain open. Work choices must be voluntary. Do not prescribe compulsory assignments, forced employment contracts or a fixed occupation.

### Emergent employment and compensation

**Owner research objective (2026-12-16):** Explore whether employment and compensation emerge from characters evaluating alternative ways of satisfying needs. A character can work for another person if that is more beneficial than working independently and selling their output. Employment should be a consequence of voluntary decisions, not a centrally imposed allocation or forced contract.

A candidate comparison is self-provisioning versus independent production and sale versus compensated work for another inhabitant. The comparison may account for time, skill, resource availability and whether compensation can actually be exchanged for needed goods. This does not select utility scoring, GOAP, numerical desirability functions, contractual wages or a job-market algorithm. A recurring mutually beneficial arrangement may appear as employment without a formal contract; willingness to continue or leave must remain under the character's control. Stability against frequent marginally beneficial job changes, possible arrangements, willingness to help friends, and methods of discovering work opportunities remain open.

### Local stock-based trading

**Owner direction:** No external trade. The settlement economy uses the same trading mechanic for player and NPCs. A trader has stock; the buyer chooses goods from that stock and provides what the trader requests in exchange. The owner's example is a requested combination of five virtual ores and ten pieces of bread. A trade may thus include multiple resource types, not only money. No actual recipe, item valuation or fixed exchange rate is implied by that example.

![Shared stock-based trade](diagrams/farm-punk-local-trade.svg)

A shared semantic transaction for player and NPC participants is a candidate design implication; presentation and physical execution can differ without changing the economic rules. Stock, selected quantities, requested consideration and transfers must be considered when designing the mechanism. Historically, whether requests were fixed, negotiated or derived dynamically was open; fixed player-configured ratios are now selected for initial gameplay. The latter is a promising emergence hypothesis, not an agreed pricing algorithm. Also open: currency's role, exchange ratios, partial fulfillment, reservation/competition, atomicity, market discovery, service compensation, and ownership/access/authority to trade. No NPC-only market shortcuts, mandatory universal cash purchases, or external import/export/merchant system should be assumed.

No external trade excludes external commercial counterparties, not the previously established fictional global currency, conversion of virtual resources, technological infrastructure or narrative livestock redistribution. How these interfaces affect local resource and money flows must be resolved separately; no new external economic supply mechanism is authorized.

### Friendship, skills and clone lifecycle

**Owner direction:** Characters age, gain experience through practice, accumulate personal memories including friendship status, die and are replaced by young clones without their accumulated memories. This is population continuity through replacement, not human reproduction or an independent population growth mechanism. The player can buy cryogenic beds for settlers in the late game so that they do not lose their memories.

![Settler memory and replacement lifecycle](diagrams/farm-punk-clone-lifecycle.svg)

| State | Established / unresolved |
|---|---|
| Biological age | Ages over time; young clone replaces the deceased. Exact ages, death timing and replacement timing open. |
| Personal memories | Lost on ordinary replacement. Representation and which information constitutes memory remain open. |
| Friendships | Friendship status is a remembered relationship; replacement loses the accumulated memory. Whether/how surviving friends retain one-sided memories and rebuild relationships remains open. |
| Skills | Develop through practice; whether learned skills survive replacement is not decided. Do not silently classify skills as lost personal memory or preserved procedural knowledge. |
| Material state | Appearance, possessions, home, occupation, property rights and economic obligations after replacement remain open. |
| Late-game cryogenic beds | Purchasable for settlers and preserve memory; mechanism, effects on aging, sleep schedule and availability for work remain open. |

Potential consequences to investigate: economic turnover if skills reset, emotional asymmetry if the player or surviving friends remember a previous clone, and the value of preserving experience or friendships. These are hypotheses, not required penalties or quest scripts. Distinguish an individual lifetime from replacement continuity; persistence across background simulation must not inadvertently preserve memories through an ordinary clone replacement.

### Economic continuity and regression during sleep

The economy should be able to evolve without the player's continuous presence. The agreed overall direction supports both economic development and potential regression during committed cryogenic sleep, consistent with the earlier premise that economic conditions can deteriorate. Reliable production and access to goods/services can free labor for specialized work and improve productivity; shortages or disrupted exchange can reverse the process. A person might return to self-provisioning if paid work no longer enables them to meet needs. This is a conceptual example, not a guaranteed rule for every disruption.

Avoid forcing the player to micromanage hundreds of daily routines. Character adaptation, persistent identity and meaningful personal/economic consequences during absences are the intended direction; the exact autonomy/decision system, personal history retention, transaction resolution, fallback behavior, welfare, bankruptcy, wealth accumulation and relationship dynamics are open. Settler aging, death, memory-losing clone replacement and late-game memory-preserving cryogenic beds are established; their detailed timing and availability for activities remain open. External trade is excluded. Global monetary policy, food allowances, energy pricing and the interaction of established technological systems with local exchange remain separate design questions; a full global economy is not implied.

### Ordinary clones and optional VR participation

**Owner direction:** Regular clones do not have VR implants. The player's involuntary VR experience remains unusual. VR devices can be found and equipped on other people, potentially enabling them to participate in virtual fights later in the game. This is a deferred optional feature; it may be omitted from V1.0. No initial NPC combat AI, autonomous VR mining, or requirement for all inhabitants to enter manifestations is established.

| Character | Current distinction |
|---|---|
| Ordinary clone | Physical activities; no native VR implant. |
| Player | Involuntary virtual manifestations under the established region rules. |
| Device-equipped clone (later candidate) | Can potentially participate in virtual encounters using an acquired device. |

The device type, activation rules, whether equipped characters can see the same manifestation, voluntary/involuntary participation, fear/retreat/rescue behavior, loot, economic incentives and cooperative combat/mining remain open. Do not infer that ordinary people are physically threatened by manifestations or that the island economy depends on NPC VR earnings.

### Population scale as an engine-driving workload

![Active and accelerated individual simulation](diagrams/farm-punk-character-simulation-fidelity.svg)

The population objective and committed sleep mechanic imply a useful contrast between observable real-time behavior and potentially years of accelerated world advancement. Investigate efficient handling of individual needs, work outcomes, resources, economic state, identities and consequential changes without simulating every animation or footstep throughout sleep. A candidate approach separates movement/visible interactions from semantic activity durations and production/consumption/transaction outcomes where suitable. Preserve meaningful continuity for individuals within their lifetime, and the intended memory loss/preservation at clone transitions; do not assume aggregate population counts alone are sufficient for characters.

**Owner research proposal (2026-12-16):** investigate at least two decision-making fidelity levels (detailed loaded individuals and background individuals) and potentially two decision horizons (strategic long-term needs and immediate needs/actions). These dimensions are independent; the four resulting contexts do not imply four separate software systems. A strategic intention may guide immediate decisions, while fidelity controls how much spatial and execution detail is resolved. The candidate goal is common character/economic semantics with different execution detail, not independent incompatible economies. During long sleep, avoid unnecessary per-step movement while accounting for consequential activities, stock exchanges, needs, skill practice, friendship and lifetime/replacement changes. Exact decision timing, interruptions, fidelity transitions, strategic evaluation, aggregation and accuracy trade-offs remain open.

![Decision horizons and fidelity](diagrams/farm-punk-decision-contexts.svg)

Rendering fidelity and simulation fidelity are separate concerns. Time advancement, near/far representation, scheduling, event processing, approximation, persistence, reproducibility, decision granularity, spatial navigation and economy algorithms need game-derived requirements and prototypes before selecting architecture. No fixed tick rate, target throughput, benchmark population, deterministic equivalence rule, ECS redesign, universal agent framework or mandatory event-based simulation has been decided.

**Owner follow-up (2026-12-20):** Strategic and immediate decision-making are independent mechanisms; persistent strategic intentions influence rather than dictate immediate choices. Reuse gameplay semantics to discover opportunities and author evaluation policies for classes of opportunities rather than AI-specific descriptions for each recipe/object/actor. Practice-based skills may reinforce emergent specialization and reciprocal opportunities may support voluntary work; no fixed profession, compensation, need/utility or planning model chosen. Decision horizons are independent of full/abstract and future statistical fidelity. See [autonomous decision-making](autonomous-decision-making-2026-12-20.md). Integration of needs and planning is the next discussion.

## 12. Next discussion directions

These are candidate design questions, not new owner-approved features or a milestone sequence. The owner has approved the population, economic and character simulation direction in section 11. Further discussions should refine the open mechanisms rather than reopen the accepted conceptual direction without cause. These are design discussions, not an implementation milestone sequence. Architecture and implementation order remain unselected.

| Direction | Question |
|---|---|
| Everyday activities | What does the player enjoy doing while awake? Which physical steps are meaningful rather than repetitive? |
| Farming and ecology | What manageable soil/nutrition, water, weed and growth model provides meaningful choices without genetics or mandatory seasons? What plot granularity and lifecycle behavior are useful? |
| Construction and technology | How do natural materials, synthesized metal/circuitry, drones and nanomachines combine? What is the appropriate work, material and time granularity? |
| Virtual reality and mining | Which obstacles, tools and objectives support goal-oriented mining? How do resource types, yields, upgrades, retreat and repeatable encounters work? |
| Economy | How do stock-based local exchange, requested consideration, voluntary work/compensation, ownership/access, energy and food allowances interact? How can compensation and specialization emerge without compulsory work or external trade? |
| Character simulation | How do a bounded need set, practice-based skills, friendships, strategic/immediate intentions and loaded/background fidelity work for hundreds or more autonomous inhabitants? How are memory and clone replacement resolved? |
| Exploration | What is accessible outside the farm, and how do inhabitants discover the settlement or get found through quests on the large island? |
| Quest design | How do arcs reveal systems, intersect, and progress during long periods? |
| Identity | How do ordinary clone replacement, memory/friendship loss, possible skill retention and late-game cryogenic beds work? How is the player different? |

No decision to implement a comprehensive ecological simulation, an independent virtual game, a forecasting dashboard, or a full global economy has been made. A developing local economy is now an accepted concept; its detailed rules and release scope remain open.

## 13. Implications for the shared engine (hypotheses)

| Zombie survival | Farm-Punk |
|---|---|
| Real-time gameplay except sleep; attention and exposure | Realistic relative durations and committed time advancement; preparation and neglect |
| Short, spatial, phased activities | Potentially shared activity concepts plus long-running processes |
| Large groups of simple zombies; aggregate and dormant representations | Hundreds or more individual inhabitants; needs, work, economic development and long-duration ecology/maintenance |
| Persistent environmental consequences | Persistent farm and societal change across decades |
| Attention overlays, rendering fidelity and streaming | Spatially anchored virtual distortion, clearance/reset lifecycle, and inspection of time progression |

Additional candidate workload questions include physical versus virtual region state and navigability, stable item instances with game-specific modifiers and knowledge, encounter outcomes versus persistent physical-world changes, virtual resource consumption and exchange, and time-dependent synthesis alongside natural-material construction. Candidate appearance workloads include stable individual traits, compositional clothing/color variation, species-dependent development-stage selection and condition-dependent appearance, including simplified distant crowd representation in the zombie game. Candidate agricultural workloads include advancing soil/plant state and producing observable outcomes over long intervals. Individual character needs, skills, friendship, voluntary work, stock-based local transactions, resource availability, aging/replacement/memory and changing economic state across real-time and prolonged sleep are concrete game-derived research workloads. Investigate decision horizons independently of loaded/background fidelity; the chosen simulation granularity and performance requirements remain open. These are game-derived questions, not a mandate for shared combat, mining, inventory, economic, manufacturing, appearance, biological, procedural generation or quest frameworks. A useful common question is how to represent persistent activities and long-running processes without coupling their state transitions to the renderer or every frame. Efficient advancement through long intervals is a plausible Farm-Punk workload; compare fixed stepping, event-based execution and hybrid approaches only when concrete requirements are available. No universal offline simulation, determinism model, ECS library, event sourcing, or rendering architecture is selected. Actual shared scope requires further game design and examination of existing engine capabilities.

Revalidate when owner decisions, prototypes or playtests materially change the concept. Promote actual requirements to normal project authority before implementation. This record neither authorizes implementation nor chooses which game comes first.
