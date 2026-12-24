# Navigation, spatial fields, perception and knowledge — 2026-12-24

## Status

Owner-agreed conceptual direction for Zombie survival and Farm-Punk. Extends [physical scene inputs](physical-scene-instances-2026-12-19.md), [capability composition](capability-oriented-gameplay-composition-2026-12-20.md), [autonomous decisions](autonomous-decision-making-2026-12-20.md) and [projectability](gameplay-projectability-and-needs-2026-12-20.md). Research only; existing implementation authority unchanged.

## Engine boundary

Encapsulate complex reusable mechanisms to reduce repeated agent authoring, particularly where performance, validation and algorithmic complexity matter. Game authors customize semantic policies and behavior. Existing libraries may supply mechanisms; no universal policy framework or dependency choice is implied.

## Navigation

Provide reusable navigation architecture: connectivity providers/domains, search, reachability, suitable caching and invalidation, dynamic obstruction and hierarchical navigation where warranted. Game-authored traversal policies can filter candidate transitions, evaluate costs and adapt traversal algorithms to actor capabilities, equipment and circumstances. A pedestrian, wheelchair user and flying drone need not share connectivity or traversal rules. Filtering a ground graph cannot create flying connectivity. Investigate transitions requiring semantic operations (e.g. opening a door); do not turn navigation into a general activity planner. Existing binary obstruction maps remain physical inputs, not complete traversal policy. Concrete algorithms, domains, contracts and performance choices remain open.

## Spatial fields and perception

Provide reusable spatial field storage, sampling, gradient queries, visualization and configurable propagation/attenuation/accumulation/decay mechanisms as appropriate. Noise, scent, temperature, danger, density and soil moisture are illustrative uses, not mandatory field types or shared update rules. Spatial fields are independent facilities usable by navigation, perception and other simulation systems.

Provide composable perception infrastructure for direct spatial detection, transient stimuli and persistent fields. Engine mechanisms can retrieve candidates, test obstruction and sample fields; game-authored sensory policies determine modalities, thresholds, relevance, actor-specific capabilities and resulting observations. Existing binary obstruction input decisions remain unchanged. No mandatory universal sensory model or field solver. Workbench inspection of fields and observations is a useful candidate.

## Subjective knowledge

Provide reusable knowledge infrastructure so agents can concentrate on decision algorithms: selected observations/facts, temporal metadata, provenance, relevant knowledge queries, expiration/invalidation and information sharing as appropriate. Game authors determine what actors remember, forget, communicate, trust and infer. Knowledge is distinct from perception, authoritative state and hypothetical projections; an actor need not know all feasible opportunities.

Retain selected meaningful observations rather than reconstructing the entire historical world. General historical reconstruction is a separate open facility, not required for memory; no event-sourcing mandate. Decision policies remain game-authored, supported by navigation, perception, knowledge, capability and projection mechanisms.

## Open follow-up

Investigate world query semantics and authoring contracts across authoritative, subjective and hypothetical state, including incomplete information and reuse of decision logic. No common query interface, partial-state representation, projection overlay, historical reconstruction mechanism or query execution strategy has been selected. Exact subsystem boundaries, implementation priorities, APIs and dependencies remain technical research questions.

Last assessed: 2026-12-24.
