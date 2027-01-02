# Research

## Owner decision — 2026-12-27: planar geography and model elevation

Geography is a flat X/Z plane. Geographic elevation, slope and seam constraints are authoring inputs only; resolved terrain is registered model placements plus authored material regions, binary navigation restrictions and explicit connections. Model Y remains meaningful for placement and rendering, including floors, bridges and tunnels. Navigation is planar within an applicable context; distinct contexts may share X/Z, and connections express traversal without geometric slope inference. Context identity and traversal implementation belong to the navigation milestone. No runtime terrain heightfield, elevation/slope lookup, support-surface reconstruction or elevation-banded obstruction maps. Earlier conflicting terrain elevation/support proposals below are superseded; general model placement elevation remains unchanged.


## Authority

This document is the compact retrieval index for non-authoritative planning research.

Research preserves evidence, reconstructed planning context, uncertainty, and revalidation triggers. It is not implementation authority. Ordinary implementation must use ready milestones and normal project authority.

## Current research map

The owner-directed game-led pivot supersedes previous forward-roadmap recommendations. Research remains non-authoritative; existing implementation contracts are not changed by this update. Guide v1.3.0 and the owner-approved incremental validation strategy are established in PR #30; see `docs/PROJECT-GUIDANCE.md`.

| Subject | Status / freshness | Revalidate when | Related authority | Research path |
|---|---|---|---|---|
| Greenfield technical architecture discussions | M073 persistence rework acceptance reconciled — 2027-01-02 | implementation planning and material decision changes | research only; agreed directions and open engineering choices | `docs/research/technical-architecture-discussions.md` |
| Engine implementation transition | Transition assessment with M054 reconciliation — 2026-12-25 | greenfield core milestone planning | research only; no implementation authority | `docs/research/engine-implementation-transition-2026-12-24.md` |
| Game-led engine pivot | Current owner direction — updated 2026-12-24 | game selection or material core/UI/workbench/renderer/validation decision | planning direction only; existing project thesis unchanged | `docs/research/game-led-engine-pivot-2026-12-10.md` |
| Zombie survival game concept | Current owner concept and proposals — 2026-12-11 | new mechanics, scope decisions or prototypes | planning only; no implementation contract | `docs/research/zombie-survival-game-concept-2026-12-11.md` |
| Farm-Punk game concept | Current owner concept and proposals — 2026-12-16 | new mechanics, scope decisions or playtests | planning only; no implementation contract | `docs/research/farm-punk-game-concept-2026-12-11.md` |
| Asset bench integration, game-led granularity, shared gameplay and prefab boundary | Current owner direction and proposals — 2026-12-24 | production contract, model library, renderer/workbench or prefab/world decision changes | planning only; existing asset/runtime authority unchanged | `docs/research/asset-bench-integration-2026-12-19.md` |
| Extended 2D rendering and appearance composition | Current owner direction — 2026-12-19 | production compatibility, renderer/depth, game appearance or effects requirements change | planning only; existing runtime/render authority unchanged | `docs/research/extended-2d-appearance-2026-12-19.md` |
| Sprite animation and synchronization | Current owner direction — 2026-12-20 | bench compatibility, motion production, activity/presentation or renderer decisions | planning only; existing animation/runtime authority unchanged | `docs/research/sprite-animation-and-synchronization-2026-12-20.md` |
| Capability-oriented gameplay composition | Current owner direction — 2026-12-20 | capability authoring/discovery, core storage, semantic operations or gameplay-library boundary decisions | planning only; existing runtime authority unchanged | `docs/research/capability-oriented-gameplay-composition-2026-12-20.md` |
| Core state authority, mutations and observability | Current owner direction and targeted source findings — 2026-12-20 | ECS/storage, system mutation authority, event subscription, source generation or testing strategy changes | planning only; existing runtime/test authority unchanged | `docs/research/core-state-mutation-and-observability-2026-12-20.md` |
| Gameplay projectability, domain projections, knowledge capabilities and needs | Revised owner direction — 2026-12-24 | capability authoring/validation, state/effects, needs/planning or isolation decisions | planning only; existing runtime/test authority unchanged | `docs/research/gameplay-projectability-and-needs-2026-12-20.md` |
| Autonomous decision-making and opportunity discovery | Current owner direction — 2026-12-20 | needs, goal/decision policies, capability metadata, planning or fidelity decisions | planning only; existing runtime/AI authority unchanged | `docs/research/autonomous-decision-making-2026-12-20.md` |
| Activities, interactions and semantic commands | Current owner direction and targeted internal/external source findings — 2026-12-20 | core/activity design, command semantics, fidelity or implementation strategy changes | planning only; M014, M031–M042 authority unchanged | `docs/research/activities-and-semantic-commands-2026-12-20.md` |
| Items and AI-first gameplay vocabulary; practical implementation references | Current owner direction and selected source findings — 2026-12-20 | item/inventory/resource, command metadata or core/library boundary decisions | planning only; existing runtime/item authority unchanged | `docs/research/items-and-gameplay-vocabulary-2026-12-20.md` |
| Reconstructive adoption baseline | Historical baseline — 2026-12-10 | adoption scope expands or contradictory evidence appears | M051; project research boundary | `docs/research/reconstructive-adoption-baseline-2026-10.md` |
| Project direction and track map | Updated — 2026-12-24 | game concept or scope change or major pivot decision; unfinished work reconciled | current thesis; existing operative contracts unchanged | `docs/research/project-direction-and-roadmap.md` |
| Simulation time, fidelity, world residency and persistence | Current owner direction — updated 2026-12-24; targeted source findings — 2026-12-20 | fidelity selection, projection, scheduling, persistence or statistical calibration changes | planning only; existing M031–M042 contracts unchanged | `docs/research/simulation-time-and-fidelity-2026-12-20.md` |
| M073-SP1 atomic dirty capture | Owner accepted 2027-01-02; isolated research at `5ac6130c` | persistence capture locality, dirty accumulation, tracking contention or memory changes | M073 rework (research only) | [SP1 findings](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/blob/5ac6130ce7badfbfd3e5616dc5ce41446fe7a3d6/engine/scratchpads/m073-dirty-capture/SP1-FINDINGS.md) |
| Simulation and settlement evolution | Historical evidence; activity and fidelity source follow-ups — 2026-12-20 | indirect-control, fidelity, population or core settlement semantics change | simulation/runtime/persistence authority; M032–M046 | `docs/research/simulation-and-settlement-evolution.md` |
| Asset authoring/workbench evolution | Historical evidence; workflow redesign — 2026-12-10 | M049, substantial M053 workbench migration, new media kinds, or promotion semantics change | M047–M050 asset authority | `docs/research/asset-authoring-and-workbench-evolution.md` |
| Feature-roadmap reconstruction | Historical roadmap; ordering superseded — 2026-12-10 | M049 or M053/M054 completes; next product objective selected | M037 product shell; current project thesis and capability | `docs/research/feature-roadmap-reconstruction.md` |
| Architectural correction lessons | Current — 2026-10-12 | new subsystem intentionally changes authority/equivalence/publication patterns | runtime, persistence, fidelity, asset and UI authority | `docs/research/architectural-correction-lessons.md` |
| Validation and human-review lessons | Historical evidence; incremental validation replacement — 2026-12-10 | review framework, validation host, or guide execution model materially changes | AGENTS; validation tiers; human-review contracts | `docs/research/validation-and-human-review-lessons.md` |
| Platform and development context | Current — 2026-10-12 | platform epoch, renderer, remote-access, graphics or audio topology changes | platform verification; UI direction | `docs/research/platform-and-development-context.md` |
| Agentic engine design evolution | Historical reconstructed rationale; current core follow-up — 2026-12-20 | project thesis, runtime/renderer authority, or provider role materially changes | project thesis; runtime/render/CLI authority | `docs/research/agentic-engine-design-evolution.md` |
| Human review/workbench evolution | Historical evidence; tooling reconsidered — 2026-12-10 | review authority/workbench architecture materially changes | HUMAN-REVIEW; simple review workbench; M048/M050 | `docs/research/human-review-and-workbench-evolution.md` |
| Agent-oriented UI research context | Historical evidence; GUI direction reopened — 2026-12-10 | M053 becomes current authority or M054 evaluation changes the hypothesis | agent-oriented UI direction | `docs/research/agent-oriented-ui-research-context.md` |
| Planning and bounded-dogfood lessons | Current project-specific methodology context — 2026-10-14 | repository role or external guide planning boundaries materially change | AGENTS; pinned guide 1.3.0; historical 0.9 lessons | `docs/research/planning-and-dogfood-lessons.md` |
| Game product vision and scope | Historical candidate; game portfolio reopened — 2026-12-10 | core product/control model changes | M032–M037 settlement/product authority | `docs/research/game-product-vision-and-scope.md` |
| Physical scene instances, interactions and binary spatial maps | Current owner direction; scene and navigation/perception input boundary settled; reference examples clarified — 2026-12-24 | ECS/storage, scene identity, placement, obstruction masks, surface connectivity, projection or import decision | planning only; existing spatial/runtime authority unchanged | `docs/research/physical-scene-instances-2026-12-19.md` |
| Navigation, spatial fields, perception, subjective knowledge and world queries | Current owner direction — 2026-12-24; domain projection boundary settled | navigation, sensory, knowledge, query or projection design changes | planning only; existing runtime authority unchanged | `docs/research/navigation-perception-and-knowledge-2026-12-24.md` |
| Metric scene, authored terrain patches and vegetation boundary | Current owner direction revised — 2026-12-20; reference examples clarified 2026-12-24; implementation choices open | coordinate, terrain/material, vegetation, scene import or rendering decision/evidence | planning only; existing spatial/render authority unchanged | `docs/research/metric-scene-and-terrain-2026-12-19.md` |
| Large-world authoring and production | Current owner direction — 2026-12-24 | map, chunk, materialization, production or authoring-tool design | planning only; existing runtime authority unchanged | `docs/research/world-authoring-and-production-2026-12-24.md` |
| Audio architecture | Current owner direction — 2026-12-24 | multimedia backend, audio assets or playback integration | planning only; simulation noise independent of playback | `docs/research/audio-architecture-2026-12-24.md` |
| Lānaʻi reference atlas acquisition (M063 P01) | Investigation results and targeted follow-up — 2026-12-27; planner review pending | M063 planning, source editions change, or acquisition gaps are filled | planning only; M063 draft, no implementation authority | `docs/research/m063-p01/FINDINGS.md` |
| Farm-Punk economy and resource control | Current owner direction — 2026-12-24 | trade, resource coordination, needs or settlement gameplay design | planning only; no dedicated economy subsystem | `docs/research/farm-punk-economy-and-resource-control-2026-12-24.md` |
| World/map/terrain/procedural authoring | Historical context; terrain direction superseded — 2026-12-19 | terrain/world-generation planning begins or map semantics change | spatial/region/render/asset authority | `docs/research/world-map-terrain-and-procedural-authoring.md` |
| Extensibility/gameplay authoring evolution | Historical evidence; core redesign — 2026-12-10 | scripting/plugin/SDK/ECS redesign is planned | runtime/subsystem/provider-consumer authority | `docs/research/extensibility-and-gameplay-authoring-evolution.md` |
| Runtime/rendering/distribution evolution | Historical evidence; renderer choice reopened — 2026-12-10 | renderer migration or production distribution is planned | render/platform/export authority | `docs/research/runtime-rendering-and-distribution-evolution.md` |
| Early project summary | Historical / substantially superseded in detail | only when investigating early design intent | current project authority supersedes operative conclusions | `docs/research/agentic-2d-game-engine-project-summary.md` |

## Retrieval rule

Planning should load only research relevant to the current decision surface.

Suggested starting points:

- current technical architecture discussion tracker: `technical-architecture-discussions.md`;

- start with the current owner direction: `game-led-engine-pivot-2026-12-10.md`;
- initial zombie survival concept: `zombie-survival-game-concept-2026-12-11.md`;
- initial Farm-Punk concept: `farm-punk-game-concept-2026-12-11.md`;
- overall roadmap: `project-direction-and-roadmap.md`;
- core engine rationale: `agentic-engine-design-evolution.md`;
- current state authority, mutation observability and system authoring/testing: `core-state-mutation-and-observability-2026-12-20.md`;
- game/product intent: `game-product-vision-and-scope.md`;
- physical scene instances, placement, visibility, picking, rotation and binary obstruction maps: `physical-scene-instances-2026-12-19.md`;
- current navigation, spatial fields, perception, knowledge and world query direction: `navigation-perception-and-knowledge-2026-12-24.md`;
- current metric scene/authored terrain patch direction: `metric-scene-and-terrain-2026-12-19.md`;
- current large-world authoring and production: `world-authoring-and-production-2026-12-24.md`;
- current audio architecture: `audio-architecture-2026-12-24.md`;
- current Farm-Punk economy and resource control: `farm-punk-economy-and-resource-control-2026-12-24.md`;
- historical world/map/terrain planning: `world-map-terrain-and-procedural-authoring.md`;
- extensibility/gameplay authoring: `extensibility-and-gameplay-authoring-evolution.md`;
- runtime/rendering/distribution: `runtime-rendering-and-distribution-evolution.md`;
- current capability-oriented authoring and ECS boundary: `capability-oriented-gameplay-composition-2026-12-20.md`;
- current item and gameplay-library boundary: `items-and-gameplay-vocabulary-2026-12-20.md`;
- current capability projectability, domain projections, knowledge capabilities and needs: `gameplay-projectability-and-needs-2026-12-20.md`;
- current autonomous decisions and opportunity discovery: `autonomous-decision-making-2026-12-20.md`;
- current activity and semantic-command direction: `activities-and-semantic-commands-2026-12-20.md`;
- current simulation time, execution fidelity, projection, world residency and persistence: `simulation-time-and-fidelity-2026-12-20.md`;
- gameplay/simulation: `simulation-and-settlement-evolution.md`;
- current asset integration, game-led model/production granularity and shared gameplay research: `asset-bench-integration-2026-12-19.md`;
- current animation and synchronization direction: `sprite-animation-and-synchronization-2026-12-20.md`;
- current extended 2D appearance direction: `extended-2d-appearance-2026-12-19.md`;
- historical assets/workbench: `asset-authoring-and-workbench-evolution.md`;
- future product work: `feature-roadmap-reconstruction.md`;
- human review/workbenches: `human-review-and-workbench-evolution.md`;
- previous UI hypothesis/rationale (under reassessment): `agent-oriented-ui-research-context.md`;
- project-specific planning/dogfood methodology: `planning-and-dogfood-lessons.md`;
- why prior corrective work mattered: `architectural-correction-lessons.md` and `validation-and-human-review-lessons.md`;
- platform-sensitive planning: `platform-and-development-context.md`.

Do not load the whole corpus merely because it exists.

**Planning-document presentation preference (2026-12-11):** use concise SVG diagrams when they materially clarify game mechanics, workflows or architecture. Markdown may link to adjacent SVG assets for a rendered GitHub view or include fenced SVG source where useful. Diagrams illustrate the accompanying text and do not silently introduce extra requirements.

If research contains a conclusion that implementation must obey, promote that conclusion into the appropriate spec, architecture, decision, engineering document, or ready milestone before implementation depends on it.

## Historical classification

The old copied `engineering-guide-v6.md` and `project-setup-guide-v7.md` were classified as legacy guide leakage during reconstructive adoption and removed. Reusable methodology remains owned by the external guide repository:

`carlrabbit/agentic-project-guides`
