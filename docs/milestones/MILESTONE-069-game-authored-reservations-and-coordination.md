# Milestone — Actor coordination and dynamic navigation

**ID:** M069
**State:** Planned — technical investigation pending, not ready

## Consolidation decision — 2026-12-30

M069 absorbs M072. The shared settlement composition is an engine validation fixture, not Farm-Punk product development. Jointly author test extensions while keeping logical coordination and physical navigation independent. M071 remains separate. Neither reservation admission nor physical occupancy implies the other. Preserve unreserved competition and collision-enabled navigation without reservations.

## Agreed architectural direction — dynamic navigation conditions (2026-12-30)

Generalize the navigation architecture around execution in a dynamically changing world, not the congestion incident that motivated M072. Congestion remains a concrete implementation and validation requirement, not a dedicated architectural subsystem.

- Distinguish structural reachability from dynamic spatial and traversal conditions. Classification follows navigation semantics, not expected obstacle lifetime.
- Extend traversal evaluation and journey estimation to account for dynamic availability, expected duration, additional costs and qualified uncertainty. Unknown delay is not known zero. Route selection and gameplay planning can consume these evaluations.
- Support engine-derived physical observations and game-authored traversal condition providers without embedding gameplay reasons in navigation. Keep this scoped to traversal, not general world prediction.
- Provide adaptive movement execution when assumptions change: immediate avoidance, partial progress, waiting, destination reselection, local detours, route replacement and qualified outcomes. Navigation adapts execution of an intention; gameplay decision-making owns changes to that intention. Preserve movement receipt, activity run and plan revision during internal adaptation.
- Treat movement arbitration and authored preferences independently of logical reservations. Crowd movement, collision avoidance, fairness and congestion remain concrete requirements and validation cases.
- Generalize capability contracts without expanding implementation scope to every illustrative dynamic condition. Moving objects, intermittent connections, environmental cost changes and temporary access restrictions illustrate the abstraction; their full implementation is not newly authorized.

Revised open architecture discussion headings: A02 physical occupancy and dynamic spatial conditions; A03 adaptive movement execution; A04 execution adaptation and semantic escalation; A05 dynamic traversal evaluation and journey estimation; A10 movement arbitration and authored preferences; A11 structural and dynamic navigation conditions; A12 dynamic-world navigation and coordination validation. Other architectural proposals remain open. Technical algorithm and API choices remain pending.

## Planning work remaining

- Reproduce M070 collision failure; jointly design physically feasible interaction geometry and controlled comparisons with reservations and collision independently enabled/disabled.
- Investigate native region-aware multi-goal hierarchical search, reachable terminal positions and occupancy changes.
- Compare sampled velocities and ORCA/RVO against actual movement contracts; investigate partial progress, bounded local detours, time-parameterized collision resolution, fairness and deadlock recovery. Preserve authoritative collision checks.
- Investigate sparse aged congestion observations, route costs and qualified delay estimates.
- Inspect completed M070 commitment and activity lifecycle; evaluate reusable exclusive/quantity/compound admission and token-checked release, and obligation ownership/transfer across immediate/deferred activation, replacement, cancellation and terminal completion. No dedicated reservation subsystem assumed.
- Preserve receipt, activity run and plan revision during internal recovery; game policy owns commitment retention and reconsideration.
- Joint fixtures: alternative facility approaches, limited machine capacity, shared stocks, narrow passages, alternative facilities, spoilage/destruction and temporary obstruction. Retain independent survivor and zombie validation.
- Complete source review, algorithm evidence, discriminating validation design, allocation/retained-capacity characterization and guide readiness review before implementation authorization.

The following original scope and technical proposals are retained in full; proposals are not final algorithm or API decisions. Prior readiness statements are historical; this consolidated milestone is not ready.

## Retained M069 coordination planning


**ID:** M069
**State:** Planned — technical proposal for discussion, not ready

## Owner-agreed direction — 2026-12-29

Reservations coordinate cooperating decision-makers; they do not constrain authoritative domain mutations or guarantee feasibility. Game-authored acquisition, release, invalidation, suspension and expiration policies reuse existing typed relationships, atomic operations, activity Holding and semantic scheduling. Current scope: exclusive subjects and currently available quantities/capacity; no future capacity booking or interpersonal participation reservations. Competitive races remain valid. Demonstrate and characterize game-authored coordination, including atomic multi-claim acquisition, lifecycle, ordinary world changes and allocation/storage costs. No dedicated reservation subsystem; justify any missing primitive by concrete evidence.

**Sequence:** M070 first establishes the decision-making baseline, including unreserved competition; M069 extends those same game-authored scenarios. M068 inventory and M070 decision correctness do not depend on M069. IDs remain unchanged.

## Technical proposal (planner recommendation, not settled API)

### 1. Model coordination, not resource authority

Represent reservations in the game as ordinary typed state. A reservation is an agreement within a coordinating population about intended use, not ownership, a gameplay lock, a transfer, a prediction or a guarantee. A noncooperating character may pick up the item; a zombie may die; food may spoil; a facility may break or lose capacity. The underlying operations remain unchanged and may not be rejected merely because of a reservation. The cooperating policy may decline a competing commitment; ordinary gameplay authorization and inventory conservation remain independent.

Use independent game-owned coordination domains wherever agreements differ. Example: two clone groups may coordinate internally but compete with each other; independent survivors need no claims at all. Publishing intended work in shared knowledge alone is also valid when exclusivity is unnecessary. Do not automatically expose agreements to every character.

### 2. Candidate representations

| Case | Recommended prototype | Admission and lifetime |
|---|---|---|
| Exclusive identifiable subject | Typed RelationshipStore or component keyed by subject, with claimant and generation/token | At most one active claimant in the coordinating domain; local lookup of subject and claimant; subject may cease to exist |
| Currently available fungible quantity or slots | Sparse directed claimant-to-target relationship with amount, token and optional expiry; target identifies a domain-specific resource/slot pool | At acquisition, positive claim amount plus other current claims must fit current known/authoritative available amount under the game policy; subsequent domain reduction may leave overcommitment |
| Compound commitment | Typed game-specific request with fixed fields for several targets/amounts, or bounded scratch for variable inputs | Revalidate all claims and acquire in one atomic scope; refuse all if any cannot be acquired. No resource transfer occurs |

M066 permits one value per directed pair. With one current commitment per claimant/pool this suffices; if a scenario legitimately has simultaneous independent commitments against one pair, use explicit commitment identity or aggregate with game-owned accounting. Avoid entity per unit/slot or permanent record per historical attempt. Endpoint policies are deliberate: live entity endpoints can remove edges on destruction, domain keys (e.g. stock pool holder/resource type, location) cannot rely on automatic entity cleanup. Composite endpoints must fit M066 key restrictions; choose appropriate authored key or separate stores rather than enlarging the engine key contract speculatively. Use target-degree scans for sums first, claimant-degree enumeration for cleanup; consider incremental aggregate only if observed fan-in cost warrants it, including destruction/expiry effects. No whole-world reservation scan on ordinary admission.

Exclusive uniqueness is across claimants to a target, not just directed pair uniqueness. Quantity sums use checked arithmetic or a safe equivalent, positive quantities, no stale/expired claims counted as active according to the policy. Define explicitly whether replacing/reducing one's own claim is allowed. Handle grouped admission against the entire proposed net change, including duplicate entries for a target. Do not enforce the quantity inequality as a persistent invariant on the underlying inventory or capacity: it is an admission rule at the time of reservation, not a requirement on later world mutations. Example: 8 reserved from 10 units, spoilage leaves 3; both facts may coexist. No new positive claims until policy reconciles or enough supply exists; do not invent a universal shrink/priority policy.

### 3. Integrate with M070 commitments and activities

Recommended comparison: same opportunity discovery and game strategy policy as M070, with an additional optional coordination filter during evaluation and an authoritative coordination check during commitment. A candidate may be stale; commit rechecks live subject, current amount and other active agreements inside one atomic operation. If policy elects to acquire now, acquire claim(s), persist game commitment and invoke activity Start together, using the composed access union. An unsuccessful start rolls everything back. Ordinary resource commands never consult this registry implicitly. A lost commitment is handled locally through the authored decision policy; no plan-wide rollback or forced reallocation.

Two distinct lifetimes:
- **Activity-scoped**: use M061 Holding to acquire and record release arguments in the same step. This works when acquisition at activity execution (before travel/use, as authored) is sufficient. Release idempotently using exact token; cancellation/failure releases, suspension retains by default unless game policy explicitly releases or reacquires. Holding does not make the subject immune to changes.
- **Commitment-scoped**: reservations made before the first activity step belong to a game-authored commitment record, with explicit release and reconciliation paths. Current Holding has no adoption API: it records a new obligation only when its acquire step succeeds. Starting an activity after acquiring a claim is therefore NOT evidence that the activity will release it. Cover cancel before first wake, start rejection, replacement, failure before acquisition, terminal completion, suspension, expiry and actor loss. Prefer game-owned release in the relevant lifecycle/decision operations and explicit reconciliation of terminal outcomes, using root group/actor/run and a non-reused claim token. If cancellation stays Ending, choose whether the game retains claim until cleanup or relinquishes it when cancellation requested; do not infer terminal from Cancel return. If a commitment-to-Holding transfer is chosen, transfer responsibility atomically with token verification and handle pre-transfer cancellation; it is not an implicit runtime facility.

Both paths must have one clear cleanup owner at each instant. Expiry optional per game policy, using semantic scheduled requests with handle or token correlation; superseded requests are cancelled where useful or ignored when dispatched. No generic TTL service, wall-clock timers or automatic reservation of future capacity. Explicit game-authored reconciliation may run at relevant semantic events or intentionally bounded periodic checks; avoid scanning all actors every tick. Invalidated or expired old releases must no-op rather than delete a newer claim. Live endpoint auto-removal is useful but raw DestroyEntity does not invoke activity cleanup, and non-live pool keys do not disappear automatically. Integrate authored removal or stale cleanup for these paths; if expiry and cleanup overlap, only the matching claim may be removed. Decide how cooperating actors discover invalidation, without granting omniscience or adding arbitrary world mutation callbacks.

### 4. Source inspection findings

At PR #29 baseline 0ff8d10c25dd7a66f7241bbe8c9e596eba2af6a7:
- Engine.Simulation/Relationships.cs provides pair lookup, From/To and structural access, live endpoint cleanup; relationship enumeration is invalidated by structural mutation, so gather keys before mutating if necessary. Access.Structure is whole-store. Do not promise parallel write admission for unrelated targets.
- Engine.Gameplay/Activities/Group.cs Start and Runtime.cs lifecycle use Composed.Atomic; Steps.cs Holding compiles an acquire node and its release obligation, not ownership of externally acquired state. The activity contract includes same-instant but budgeted cleanup with retryable Ending and retains obligations on suspension. Inspect with TryReadRoot rather than allocating Inspect snapshots on hot paths.
- Engine.Simulation/Requests.cs uses world/queue/generation handles, not just a reusable slot. M058 requests do not vanish just because the actor is destroyed. M056 nested atomic rejection poisons the enclosing transaction, no savepoints. Keep unrelated claimant attempts in separate atomic scopes.
- Engine.Gameplay/Items/Inventory.cs keeps actual containment and capacity/access rules separate. M068 quantity/conservation and placement commands remain untouched semantically. Ordinary spoilage, destruction, theft or capacity change can invalidate agreements regardless of claimant. Any added coordination indexes must not introduce dependency from domain authority to game reservations.

These are source/contract findings, not executed tests or proven absence of missing primitives.

### 5. Scenarios extending M070 and verification proposal

Use paired experiments with comparable seeds, opportunities, actor mix and decision cadence; retain successful independent competition as a first-class behavior. Report changed actor choices/outcomes, not just reservation throughput.
- Settlement (~500 clones): extend actual work/food production opportunities with exclusive crop/work-target agreements, present resource and/or machine-slot quantity claims, at least one compound commitment. Compare uncoordinated baseline and coordinated case: wasted journeys, conflicts at real pickup/start, completed work, idle time, utilization, eventual reconsideration. Include external spoilage and a disappearing target during travel; the world mutation succeeds and remaining claims can be infeasible.
- Independent survivors (~100): keep no-reservation baseline and contrast with a cooperating subgroup if meaningful; a nonparticipant can win the actual pickup despite an agreement. A deliberately contested run must remain valid, not become an artificial lock.
- Lightweight reactive zombies: no mandatory reservation overhead; demonstrate an exclusive target can be destroyed without veto, and stale references cannot claim or release a replacement incarnation. No reservation of interpersonal participation.

Unit test game admission/coordination policies (exclusive conflicts, amounts, net multi-claim, expired claims, overcommitted supply, authored tie decision); integration test actual atomic claim/start rollback, multi-claim rejection leaving no partial claim, domain mutation despite active claims, mixed cooperative/noncooperative pickup, quantity shortfall without conservation regression, stale generation and duplicate release, cancel before first step and during Holding, suspend/resume, refusal/Ending/recovery, actor/target destruction with live and domain keys, expiration/replacement and queued stale work, deterministic same-instant conflict resolution. Validate both lifetimes where delivered. Report actual resource/slot use separately from reserved amount. Retain durable behavioral regressions; comparisons and emergence observations are exploratory evidence, not mandatory simulation outcome formulas.

### 6. Performance, deliverable and boundary

Characterize paired baseline/coordination with warmed policy/admission/release paths: target zero recurring managed allocations within capacity where feasible; separate cold claim creation, growth and lifecycle costs, quantify and justify necessary recurring exceptions. Measure actor/target count, fan-in, compound claim size, churn, active/expired edges, slot and queue retained capacity, admission/refusal attempts, inspected edges, activity attempts/failed journeys and managed allocations across workers. Include skewed high-demand target and churn after expiration/destruction; memory should follow supported concurrency/high-water capacity rather than cumulative attempts. No mandatory new index or partition design without evidence. Timing diagnostic under shared-machine policy. Reuse M070 scenario and benchmark facilities where meaningful.

Deliver game-authored C# coordination examples, verified lifecycle and admission patterns, paired evidence and authoring guidance. Prefer already available capabilities; a narrowly scoped missing engine primitive is justifiable only with a demonstrated gap and clear integration benefit. No dedicated universal reservation service, universal lifecycle callbacks, domain veto/automatic inventory lock, mandatory reservation behavior, future capacity booking, interpersonal participation, priority framework, persistence implementation or full games.

## Readiness

Technical proposal only. Review with owner, then refine against delivered M070 patterns and actual test/benchmark fixtures. Establish concrete acceptance, budgets, verification route and ledger before ready. No product implementation or evidence claims yet.


## Retained M072 navigation planning


**ID:** M072
**State:** Planned — owner-agreed scope, technical investigation pending, not ready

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
