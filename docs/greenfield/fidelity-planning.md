# Fidelity transitions — planning record

Status: discussion; no implementation authorization. Baseline: `247fb47098c7328d86efaa0c2da0eccd14eb7b93` (M073 accepted and merged). Greenfield only. Planning context, not operative implementation authority.

## Owner-agreed direction — 2027-01-02

- Full fidelity and DES share one semantic clock and authoritative world. DES is event-driven semantic progression, not another world or a universal duplicate of every capability. Statistical fidelity is outside implementation scope; speed and fidelity are independent.
- Assign fidelity at meaningful subject/responsibility granularity. Independent capabilities may continue using their existing execution mechanism across a transition; capabilities need not support both models. Decision-making is an important consumer of DES-enabled capabilities, not the sole driver: autonomous and reactive processes also progress.
- Preserve meaningful identity, committed effects, resources, obligations and activity continuation; different execution models may use different algorithms and activity decompositions. Transfer execution ownership atomically at an appropriate boundary, prevent duplicate progression and stale work, and retain valid source authority on failed conversion.
- DES movement excludes continuous local navigation patching. Presentation interpolation is separate from authoritative spatial projection. Persistence preserves meaningful ownership and continuation.
- Distinguish scheduled work, low-level mutation observations, and semantic gameplay events. Meaningful occurrences should be expressible regardless of fidelity, with potential consumers including decision-making, knowledge, quests, notifications and history. Investigate typed commit-associated delivery and selective retention, not universal event sourcing or mandatory history of every mutation.
- Distinguish semantic interaction from interactions requiring particular physical representations. No blanket prohibition of cross-fidelity claims or interactions, and no blanket permission for detailed physical interaction without the relevant representation. Existing voluntary coordination and game-authored rules remain meaningful across modes.
- Game-authored fidelity policy expresses preferences; capabilities/activities may express execution requirements and request necessary transitions. Investigate reusable coordination, ownership transfer, unmet requirement reporting and recovery; the author should not have to orchestrate every handoff manually. Distinguish desired from required fidelity, including temporary requirements. A blocked gameplay obligation is not automatically a technical deadlock.
- Use Farm-Punk individual settlers, production, starvation/departure and mixed claims, plus Zombie Survival aggregate horde and detailed interactions as grounding cases.

## Discussion order (open detailed decisions)

A1. Semantic progression and actual scope of DES.
A2. Gameplay events, consumption and history.
A3. Mixed-fidelity interactions and dependencies.
A4. Fidelity policy, requests and execution requirements.
A5. Execution ownership and transition composition.
A6. Semantic activity and movement continuation.
A7. Spatial materialization and aggregate subjects.
A8. Persistence and accelerated execution.

Consult operative greenfield simulation, temporal execution, capability composition, activity execution, needs, navigation, decision-making, coordination and persistence contracts plus actual affected sources/tests. Historical research is planning evidence. Do not prepare a ready milestone until material decisions and technical uncertainties are resolved or bounded. No separate event sourcing, geographic region ownership or universal capability interface is implied by these decisions.

## Accepted A1–A4 — 2027-01-02

- A1: Share time-derived, scheduled and periodic mechanisms across fidelities; only introduce distinct execution where representation or behavior warrants it. Reuse activity and decision infrastructure; provide reusable threshold wakeup lifecycle and event-driven progression support. Planning estimates are not authoritative execution.
- A2: Typed authored semantic events, atomic publication with authoritative changes, explicit consumers and scheduled delivery under existing admission/wave semantics; coalesce reconsideration where appropriate. Selective optional history, separate knowledge disclosure, and persistence or reconstruction of consequential pending deliveries. No universal event sourcing.
- A3: Shared semantic interactions and voluntary claims across fidelities; spatial and detailed interactions require suitable representations. Claims are not occupancy or guaranteed feasibility. Support coordinated transitions for genuinely coupled responsibilities, not every relationship.
- A4: Separate current ownership, desired policy and scoped execution requirements. Engine coordinates valid transitions with authored policy; requirements have meaningful lifetimes and observable outcomes. Unmet requirements do not block semantic clock advancement; authored responses govern waiting, retry, alternatives and claim release. No mandatory expiry/revocation or universal dependency solver. Preserve ownership and avoid coordination-induced hidden deadlocks.

Concrete authoring surface, APIs and source-level feasibility remain under investigation. A5–A8 remain open. No implementation authorized.

## Accepted authoring model — 2027-01-02

- Authors compose available execution models, define standing fidelity policies, declare scoped execution requirements, author semantic conversion for novel representations, and choose gameplay responses to unavailable execution. Ordinary content using existing capabilities should need no fidelity-specific plumbing.
- Provide standing policies, explicit transition requests and scoped execution requirements. Policies may use spatial relevance, attention, activity or other authored conditions; support efficient selection/change detection and hysteresis without requiring author-written global scans. Explicit requests do not bypass transition feasibility or ownership. Reevaluate current policy and remaining requirements on release rather than restoring previous fidelity.
- Engine owns coordination, requirement lifetimes, standard representation transitions and inspectable reasons/outcomes; authors control preferences, reconciliation policy and gameplay responses. Declarative by default, imperative where useful; no mandatory omniscient central controller.
- Standard movement execution models and transitions should be reusable; specialized aggregate algorithms require authored behavior, membership, meaningful state and conversion semantics. Compose rather than duplicate shared capabilities.
- Priority-based selection is a possible authoring direction; automatic performance-budget control is not approved absent concrete need. Performance preferences must not silently override execution prerequisites.
- Illustrative C# authoring examples are not finalized API contracts. A5–A8 and technical feasibility remain open.

## Accepted A5–A6 — 2027-01-02

- A5: Authored execution subjects compose meaningful exclusive responsibilities, which may transition separately or in coordinated groups. Each exclusive progression responsibility has one authoritative owner; shared capabilities remain independent, and single-mode capabilities are valid. Transition requests do not withdraw source authority. Establish feasibility and continuation, then transfer authority, retire superseded scheduled work and install destination continuation in one existing authoritative atomic scope. Refusal leaves valid source ownership/work. Use subject-specific valid semantic boundaries; requesting and completing may occur at different instants, without requiring global suspension or activity completion.
- A6: Shared activity graphs are the normal case. Use fidelity-specific subactivities when needed and explicit authored semantic continuation conversion where decompositions differ. Preserve the meaningful undertaking, identity, committed effects, consumed resources, plan/claim obligations and remaining work; do not treat fidelity switches as implicit gameplay cancellation. Implementation-specific graph positions, local maneuver and presentation may differ. Maintain meaningful DES journeys as time-derived authoritative progression over structural routes with relevant intermediate events and event-driven reevaluation (e.g. changed geometry, destination, speed, needs, interactions); no continuous local patching or unconditional teleport on arrival. Concrete route/progress representation and lifecycle remain technical investigations.

A7–A8 remain open. No implementation authorized.

## Accepted A7–A8 — 2027-01-02

- A7: Individual DES actors retain meaningful stationary or time-derived journey locations. Distinguish semantic spatial, physical and perceptual queries over one authoritative world. Investigate efficient relevance discovery using nearby candidate evaluation, journey indexing and optional crossing prediction; no mandatory global scans. Materialization/dematerialization preserve meaningful location and continuation, validate applicable authored physical constraints and expose refusal/retry/alternative outcomes. Presentation interpolation is separate.
- Scope correction: aggregate execution is deferred in its entirety, including horde movement ownership, aggregate spatial representations, whole/partial materialization, member extraction and absorption. No placeholder aggregate APIs or representative aggregate implementation. Horde behavior is insufficiently defined and no other concrete current consumer justifies the mechanism. Earlier aggregate examples are future design context, not delivery obligations. Retain coordinated transitions of individual coupled responsibilities under A5; do not conflate these with aggregate simulation.
- A8: Persist actual execution ownership, meaningful continuation, active requirements, consequential requests, obligations, DES journey state and authoritative scheduled work at the existing settled save boundary; no fidelity normalization. Derived indexes/caches/presentation are reconstructible. Preserve route information necessary for meaningful spatial continuity. Restore saved authority before applying current policy through ordinary transitions. Acceleration and fidelity are independent; authored policy may respond to speed/game mode. Investigate inactive periodic invocation costs and optional dormancy without skipping meaningful work, inappropriate catch-up or weakening scheduler guarantees.

Architectural discussion complete, subject to consolidated critical review and technical investigation. Spatial algorithms, scheduler dormancy, concrete APIs and source-level feasibility remain unresolved. No implementation authorized.
