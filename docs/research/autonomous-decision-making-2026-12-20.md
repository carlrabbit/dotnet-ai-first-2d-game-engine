# Autonomous decision-making and opportunity discovery — 2026-12-20

## Status and scope

Owner-agreed conceptual research for both games after [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md), [activities and semantic commands](activities-and-semantic-commands-2026-12-20.md) and [simulation time and fidelity](simulation-time-and-fidelity-2026-12-20.md). Source: 2026-12-20 Game Simulation discussion, building on Farm-Punk's 2026-12-16 needs, practice-based skills, friendships, voluntary work and local exchange direction. Prior code inspection resides in those notes; no new tests or benchmarks. This is not implementation authority.

## Agreed: independent decision horizons

Strategic and immediate decision-making are independent mechanisms, potentially communicating through persistent intentions. Strategic decisions concern long-term circumstances (livelihood, living conditions, skill investment); immediate decisions select appropriate actions or activities in current circumstances. A strategic intention informs rather than dictates immediate decisions. Eating, rest, friendship and unexpected circumstances remain possible without repeatedly reconsidering a livelihood. Strategic intentions can survive multiple unrelated activities and be reconsidered when justified. Exact horizons, persistence, commitment, priority and interruption policies remain open.

Activity execution is distinct from either horizon: activity graphs compose semantic commands/queries and control flow, rather than themselves necessarily choosing goals. Reactive behavior, utility-based selection, goal-directed planning and strategic evaluation are candidate mechanisms, not required stages or algorithms for every actor. Ordinary zombies may need principally reactive behavior; Farm-Punk inhabitants may warrant richer strategic and immediate evaluation. Simple routine choices should not require unnecessary planning.

Decision horizon and simulation fidelity remain independent dimensions. Full fidelity can use context-sensitive decisions and detailed activities; abstract fidelity can use abstract choices and DES; future statistical fidelity can advance distributions or meaningful individual state where appropriate. This is not six mandatory systems or a requirement to share identical decision algorithms; apply the agreed WET-over-forced-DRY principle and preserve meaningful intentions/state through game-defined projections where warranted.

## Agreed: discover opportunities using existing gameplay semantics

Avoid independently authoring an AI opportunity for every actor/object/recipe/activity/need combination. Reuse semantic capabilities and inspectable activity definitions where useful for runtime decision-making, as well as for development-agent discovery, authoring and tests. Existing metadata may expose applicability, typed bindings, prerequisites, blockers, estimated duration, inputs, outputs and conditional effects. A discovered opportunity is a contextual candidate, not permission to execute, arbitrary access to all knowledge, or a duplicate source of world state. Distinguish discoverability, actor-specific knowledge/access, feasibility and desirability. Not every command is suitable as an autonomous action.

Author reusable **evaluation policies for classes of opportunities**, not custom AI behavior for each content item. Adding a recipe, furniture item, tool or activity ought to enrich the range of possible choices without generally changing the decision policy. New kinds of mechanics may require new semantic information and evaluation logic; no claim that arbitrary C# code can automatically reveal motivations, costs or expected effects. Game-specific evaluation of benefits, time, availability, demand, skills and competing needs is necessary where meaningful. Do not select a fixed metadata schema, universally omniscient search or mandatory runtime capability introspection implementation.

## Illustrative examples (not approved mechanics or formulas)

| Opportunity class | Reusable evaluation | Illustrative consequence |
|---|---|---|
| Productive activity | Expected inputs, outputs, time, skills, availability and game-defined value/demand | Compare baking, carpentry or harvesting without per-recipe AI policies |
| Investment | Acquisition cost, expected future use, productivity/quality improvement and relevant condition | Consider a better axe, oven or drone without dedicated purchase behavior per item |
| Living conditions | Expected improvement of needs or circumstances, effort and resources | Compare a bed, roof repair, stove or furniture |
| Voluntary work and exchange | Available labor/work, requested consideration and expected benefit for each party | Work for another inhabitant when both voluntarily benefit; no preassigned profession or forced contract implied |
| Social activity | Relevant social benefits, friendship, other concurrent benefits and availability | Prefer working, eating or spending time with a friend if the authored game rules support it |
| Production bottleneck | Missing prerequisites, potentially available ways to satisfy them or alternative productive activities | A baker lacking flour may seek exchange, grain processing or an alternative activity, where these are supported |
| Reactive behavior | Perceived stimuli, reachable actions and actor capabilities | Ordinary zombie pursues a stimulus or switches attention without requiring strategic livelihood or needs logic |

For Farm-Punk, repeated successful productive activities and practice-based skill gains may reinforce specialization without hardcoded professions; employment may emerge from reciprocal opportunities. This is a direction to investigate against the agreed voluntary local stock-and-exchange economy, not a selected price, job-market, utility or labor mechanism. All numerical examples in discussion were illustrations, not authored economy rules.

## Engine/game boundary and open questions

The technical core provides controlled observable state, queries/commands, scheduling and headless testing. Optional shared gameplay libraries may provide reusable discovery, feasibility evaluation, utility selection, intention management, interruption/reconsideration, planning and decision inspection machinery where useful. Game authors select the relevant mechanisms and own motivations, needs, valuation, strategic policies, perception/knowledge, access, goals and gameplay consequences. Do not introduce a mandatory universal NPC framework or force every game to support all mechanisms.

Reasoning should not mutate authoritative state through hypothetical effects; actual execution revalidates and uses the existing controlled mutation/semantic command boundary. Inspection should support understanding candidates, selection/rejection reasons and commitments; exact evidence contracts and retention/cost remain open.

The subsequent [gameplay projectability and needs follow-up](gameplay-projectability-and-needs-2026-12-20.md) settles the conceptual relationship: semantic operations project state changes, and independent game-authored need evaluations interpret current/projected state. Goals and intentions remain distinct; choose feasible activities directly where sufficient, use planning to resolve dependencies or complex alternatives. Enforce projectability at reasoning-relevant semantic capability boundaries. The concrete need model, urgency/desirability calculation, goal generation, planning trigger/scope/algorithm (including GOAP/HTN or simpler approaches), opportunity binding/search, cost/performance, and fidelity-specific rules remain undecided. Existing M032/M040 selection/needs and activity implementations remain relevant evidence, not a selected reuse or replacement strategy.

Last assessed: 2026-12-20. Revalidate when character needs, goal/decision policies, planning, activity metadata, economy or fidelity contracts are selected. No product, milestone or operative contract changes.
