# Simulation time, fidelity and projection — 2026-12-20

## Status and scope

Owner-agreed conceptual research for Zombie survival and Farm-Punk, extending [core state authority](core-state-mutation-and-observability-2026-12-20.md), [activities and semantic commands](activities-and-semantic-commands-2026-12-20.md) and [historical simulation evolution](simulation-and-settlement-evolution.md). Source: 2026-12-20 Game Simulation discussion and targeted inspection of main `92e014d20f37e62bb365a0e876f779fd092c84bf`. Research only; no change to operative contracts, milestone acceptance or implementation authority.

## Existing foundation and evidence limits

The M031–M042 architecture already establishes one persistent semantic world and clock, activity/reservation state, detailed fixed-step and abstract discrete-event execution, guarded trigger delivery, explicit executor ownership, transactional reconciliation and intended equivalence/continuation verification. Do not treat this as greenfield, but do not assume the documented guarantees are all implemented.

Targeted source findings at the inspected revision:

| Source | Observed implementation / limitation |
|---|---|
| `src/Agentic2D.Simulation/SimulationFoundation.cs` | `SimulationInstant` and `SimulationDuration` use integer microseconds; the persistent world owns a semantic clock. `Advance` changes the clock, not the simulation itself. |
| `src/Agentic2D.Simulation/M033MultiFidelitySimulation.cs` | Actual DES scheduler: schedule, inspect, advance-to/by, run-next, cancellation/invalidation, deterministic due/priority/sequence ordering, delivery limits and capture/restore. Scheduled triggers are execution requests, distinct from factual domain events. Review implementation efficiency, not assumed production scale. |
| `src/Agentic2D.Simulation/M040SharedSimulation.cs` | Real event-driven travel, harvest, deposit and needs workflow, but hardcoded actor/source/storage/region and graph/duration assumptions; not a general abstract gameplay executor. |
| `src/Agentic2D.Simulation/M041FidelityReconciliation.cs` | Existing staged ownership/epoch/continuation conversion and rollback mechanisms; historical contract restricts participating mixed worlds to one detailed region and paired switches. |
| `src/Agentic2D.Simulation/M032AutonomousDetailedRegion.cs`, `src/Agentic2D.Simulation/M042MultiFidelityEquivalence.cs` | `ExecuteSharedDetailedInterval` derives an opportunity and representative route, advances time and calculates a step count rather than executing those steps. The mixed harness branches on `region.alpha`, not general per-region execution; the long campaign separately advances a clock through switches and combines its summary with another run. Some comparison predicates test nonnegative exposure/conservation rather than the specified timing bounds; observer deltas are reported without enforcing the advertised envelope. |

These are direct source observations, not a fresh execution or a comprehensive milestone audit. The claimed generalized multi-fidelity orchestration and equivalence must not be presumed proven by historical completion or a green suite. Retain the useful concepts as candidates for reuse. Decide replacement, improvement or selective reuse later.

## Agreed: one timeline, distinct simulation models

One logical authoritative world, semantic clock, stable meaningful identities and controlled observable committed mutations. The fidelity models intentionally differ in their execution and, where needed, their domain representation. The clock is not rendering time; elapsed real-time gameplay and accelerated advancement are execution contexts, not different timelines.

| Fidelity | Model | Representative work |
|---|---|---|
| Full | Detailed real-time simulation with its own suitable scheduling and timers | Physical movement, actor interaction, playable activity phases, detailed equipment state |
| Abstract | Discrete-event simulation (DES), durations and appropriate abstract continuation | Travel along a route, abstract work/production and background character behavior |
| Statistical (future research, not required for initial implementation) | Statistical rates, distributions and aggregate or individual state advancement | Long-term economy, population development, aging and other processes where intermediate history is immaterial |

DES and abstract fidelity belong together in this design. Do not require the full-fidelity simulation to use the abstract DES scheduler for ordinary timers or introduce one universal execution/scheduling framework. A full-fidelity timer can have simpler semantics suited to its own execution model. Exact timer/clock/queue implementation, time-step and advancement policy remain open.

**WET over forced DRY:** shared semantic operations and invariants when genuinely equivalent; independent process rules, scheduling and execution when they are not. For example, consuming ingredients or depositing finished products may use common commands, while deciding cooking completion may differ in full and abstract fidelity. Do not invent shared code solely to remove duplication. Ordinary system-owned updates remain controlled/observable as in core research; not every change must be a semantic command. This is not a mandate for duplicate implementations of identical rules.

## Agreed: projection and continuity on fidelity changes

Fidelity transitions explicitly project between representations at the current semantic instant. Advance the source appropriately to the transition boundary, then derive a coherent target representation and continuation rather than restart or prematurely complete work. Interpolating a linear 60-minute production of X units at 30 minutes could yield half the quantity, if the authored process actually produces units continuously; a batch process may instead materialize an unfinished batch at 50% progress. Movement may interpolate progress along a route and materialize an appropriate position. Construction may materialize completed sections and remaining work. These are illustrative semantics, not universal linear interpolation or rounding rules.

The game owns meaningful projection rules, including nonlinear or discrete progression, valid spatial positions, material availability and transfer of pending work. The runtime should support the transition without duplicating/loss of already committed work, quantities, obligations or meaningful identities. Ownership guards and transactional handoff from earlier work are valuable principles; exact projection/transition contracts remain open.

Do not restrict the new architecture to two fidelity levels or exactly one detailed region. Region, entity, process or other partition granularity, mixtures of fidelity levels, selection policy and relation to streaming/observation need later investigation. No selected mechanism or requirement to support every possible partition. Rendering/loading and simulation fidelity need not be identical.

## Agreed: validity and plausibility, not forced behavioral equivalence

- Preserve gameplay invariants (e.g. resource conservation when promised, legal ownership/reservations, valid states) and committed facts.
- Ensure transition continuity: no skipped or duplicated meaningful work, and no gain/loss solely due to switching.
- Seek plausible lower-fidelity outcomes; fidelity-specific behavior and timing may differ deliberately.
- Do not require a settlement simulated in one fidelity for a month to have exactly the same state or activity history as one simulated in another. Historical M042 exact/bounded cross-schedule equivalence policy requires reassessment for the new direction, not silent removal of a current testing obligation.
- Same-input reproducibility and save/continuation evidence remain useful engineering concerns; actual determinism, statistical seed and comparison contracts are open.

## Statistical fidelity: future research direction

For very long intervals, use higher-fidelity runs as possible empirical calibration and independent validation evidence. Example: run a representative settlement in abstract fidelity for a month, collect production/consumption, employment, trade, need satisfaction and skill/aging observations; derive conditional rates and distributions for advancing a later interval without reconstructing every intermediate activity. No mandatory ML, training system, fixed duration or statistical algorithm.

Possible representations include retaining named character identities while statistically advancing their meaningful state (e.g. skills/wealth/needs), or tracking aggregate distributions and stocks for populations where individual identities have no gameplay significance (e.g. ordinary distant zombies). Both are candidates; statistical fidelity does not automatically erase existing meaningful identities or manufacture detailed history.

Statistical models cannot be extrapolated blindly across changed circumstances. Resource shortages or changed infrastructure may invalidate rates. Investigate conditioning on relevant state, bounded intervals, recalibration and fallback to abstract or full execution. Enforce constraints/conservation and preserve important facts. Projection into a higher fidelity must yield a valid believable world and coherent pending processes. The exact statistical state, observation/distribution selection, uncertainty policy, calibration and validation are open.

## Remaining implementation questions

- Clock and scheduling implementation, queue performance, persistence and continuation handling.
- Appropriate fidelity selection, transition granularity, loading/streaming relationship and projection authoring/contracts.
- Concrete full/abstract gameplay models and optional shared capabilities.
- Statistical model scope, calibration, fallback and evidence, only when representative workloads warrant it.
- Reuse, improvement or replacement of M031–M042 and proportionate subsystem validation. Reassess the historical proof gaps against actual gameplay, not a new blanket validation mandate.

Conceptual discussion is sufficiently settled for current planning. The subsequent [autonomous decision-making follow-up](autonomous-decision-making-2026-12-20.md) settles independent strategic/immediate horizons and semantic opportunity discovery; these dimensions are independent of fidelity. Needs and planning integration remains open. No milestone selection, dependency choice, code change, execution or new authoritative acceptance criterion follows from this note.

Last assessed: 2026-12-20. Revalidate on representative simulation/gameplay design, fidelity/projection, persistence, performance or implementation decisions.
