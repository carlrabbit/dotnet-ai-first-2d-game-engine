# Navigation, spatial fields, perception and knowledge — 2026-12-24

## Owner decision — 2026-12-27: planar geography and model elevation

Geography is a flat X/Z plane. Geographic elevation, slope and seam constraints are authoring inputs only; resolved terrain is registered model placements plus authored material regions, binary navigation restrictions and explicit connections. Model Y remains meaningful for placement and rendering, including floors, bridges and tunnels. Navigation is planar within an applicable context; distinct contexts may share X/Z, and connections express traversal without geometric slope inference. Context identity and traversal implementation belong to the navigation milestone. No runtime terrain heightfield, elevation/slope lookup, support-surface reconstruction or elevation-banded obstruction maps. Earlier conflicting terrain elevation/support proposals below are superseded; general model placement elevation remains unchanged.


## Owner decision — 2026-12-27: horde capability boundary

Horde simulation is a dedicated game-authored capability system, not an engine navigation mode. It owns collective behavior, population accounting, spatial distribution and transfer between aggregate and individual representations. Different portions may use different simulation fidelities simultaneously; presentation fidelity is independent. Count and representative position, polygonal density and procedural crowd presentation are candidate representations, not mandated algorithms. Navigation queries are independent of actor entity representation. No horde-specific routing, flow fields, crowd rendering or statistical fidelity implementation is required by M064. Individual movement remains reusable.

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

## Agreed: knowledge capabilities

Near-game knowledge systems encapsulate both domain understanding and domain-specific reasoning, independently of operational ability. Game authors determine acquisition, development, interpretation and prediction accuracy; shared gameplay libraries may reuse useful models. Engine knowledge infrastructure supports these systems without prescribing their semantics. Cross-domain planning and decisions remain separate and game-authored. See the revised projectability direction for the domain projection boundary.

## Agreed: world query architecture

Structural queries provide efficient access to authoritative entities, attributes, relationships and specialized stores. Subsystems and capabilities own semantic and computed queries, their representations, algorithms, derived indices, caches and context-specific evaluation. Game authors compose typed C# queries and filters, including batched evaluations where appropriate. Recurring compositions may be encapsulated. No mandatory central semantic query layer, universal query language, IQueryable provider or universal query context interface.

Authoritative, subjective and hypothetical information boundaries must remain explicit. Reuse state access, algorithms or semantic contracts where appropriate, without forcing identical query implementations or result completeness. Unknown subjective information is not absence and must not silently resolve against authoritative state. Knowledge retains selected facts; owning subsystems interpret them where needed. Navigation owns connectivity and mechanisms for evaluating remembered or prospective changes rather than exposing internal graph representation for generic reconstruction. Domain-restricted projections are owned by subsystems. A generalized hypothetical-world facility is deferred; shared utilities may emerge from concrete reasoning needs. See [revised projectability direction](gameplay-projectability-and-needs-2026-12-20.md).

Source integration is the engine-wide premise: extend the owning subsystem when a game requires a missing query rather than anticipate every consumer or bypass invariants. Optimize discoverability, coherent typed contracts, economical extension and isolated validation rather than public API completeness, binary compatibility or speculative extension frameworks.

Concrete query contracts, information-context representations and projection mechanisms remain open.

Last assessed: 2026-12-24.
