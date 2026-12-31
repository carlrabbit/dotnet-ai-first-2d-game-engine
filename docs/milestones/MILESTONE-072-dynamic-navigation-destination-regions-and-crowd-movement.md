# Milestone — Dynamic navigation, destination regions and crowd movement

**ID:** M072
**State:** Superseded by M069 — historical planning record

Canonical planning: [M069 — Actor coordination and dynamic navigation](MILESTONE-069-game-authored-reservations-and-coordination.md). Original scope below is retained for traceability; it does not authorize separate implementation. The technical investigation and subsequent owner-agreed design are now consolidated in the canonical M069 draft; the investigation/readiness headings below are historical, not outstanding separate M072 obligations.

## Motivation and observed baseline — 2026-12-30

M064 supplies hierarchical structural navigation and authoritative movement. M070's settlement reference profile disabled actor collision because clones sharing a destination obstructed each other (execution ledger). This is an isolation condition, not evidence of adequate autonomous movement with collision enabled. Exact incident reproduction remains outstanding.

Source findings: MovementTypes/MovementOperations/ActivityMovement accept exact NavPoint goals; MovementStep snaps arrival to the goal, tests complete proposed sweeps against committed actor positions and earlier accepted sweeps, rejects obstructed steps wholesale, processes fixed entity-index order and terminates after configured blocked retries. Actor occupancy does not invalidate structural corridors. Journey coarse and route estimates exclude actor congestion and waiting. Preserve structural mesh independence from moving actors.

## Owner-agreed scope

- Native point, radius, region and alternative interaction-area destinations, with reachable free position selection using actor profile, geometry, occupancy and authored preferences; not center-point conversion. Preserve exact-point semantics. Define region arrival and changing occupancy.
- Local collision avoidance, partial progress, bounded temporary detours, dynamic obstacle handling, deterministic fairness/yielding and deadlock recovery. Preserve authoritative swept collision guarantees and structural navigation separation.
- Recovery hierarchy: local wait/avoidance, alternate destination within area, local detour, route replacement, then qualified terminal movement outcome. Preserve movement receipt, activity run and gameplay plan revision during internal recovery. Authored urgency/tolerance; no automatic gameplay plan replacement by navigation. Distinguish temporary blockage, congestion, occupied destination, exhausted recovery and structural unreachability.
- Congestion-aware route selection and journey estimates with separately qualified travel and expected delay; derived aggregate observations rather than predicting every actor trajectory. Unknown delay is not zero. Preserve existing structural and connection-duration semantics.
- Physical occupancy is independent of M069 logical coordination/reservations; unreserved competition remains valid. No mandatory M069 dependency. Integrate M070 planning estimates and activity outcomes without duplicating recovery logic in game scenarios.

## Technical investigation required

Evaluate sampled candidate velocities, reciprocal avoidance (ORCA/RVO), bounded local occupancy search and their combination against actual mesh, spatial index, collision sweep and transactional batch contracts. Investigate region-aware hierarchical goal search, dynamic cost sampling and aging, safe simultaneous movement, progress/fairness policies, bounded work and retained scratch. Compare alternatives with concrete reproductions; no algorithm or API signature selected yet. Address temporary structural versus dynamic obstacles and transition exit occupancy. Determine meaningful diagnostics and failure semantics.

## Verification direction

Reproduce original M070 settlement obstruction; revisit the same scenario with collision enabled and physically feasible interaction geometry. Exercise occupied point/region, alternative approaches, opposing flows, narrow passages, temporary and persistent obstacles, yielding/retreat, connection exits and zombie crowds. Include genuinely infeasible configurations without promising universal deadlock freedom. Verify collision invariants, arrival, progress/starvation, recovery without unnecessary gameplay replanning, deterministic results and estimate quality. Characterize route work, allocation and retained capacity at representative population sizes; shared-host timings diagnostic. Separate durable behavior tests from delivery-only experiments.

## Readiness

Roadmap scope only. Complete source-level investigation, technical contracts, critical review and guide-required readiness before implementation authorization. M070 corrections remain independent; no crowd-navigation implementation required for M070 acceptance. No execution ledger or implementation prompt yet.
