# Engine implementation transition — 2026-12-24

Owner authorized continuing planning on PR #29 after conceptual research. Proceed toward real engine implementation, not a default standalone prototype phase. Pinned guide 1.3.0 plan-milestone and META-GUIDE distinguish reversible implementation uncertainty from material product/technical decisions; use bounded experiments inside real milestones when appropriate. Renderer and workbench may warrant focused comparative evidence, not automatic prototype milestones.

## Owner decision — new core, 2026-12-24

Develop a completely new core. The previous implementation is not a migration baseline and prior investment is not a reason to reuse it. Selectively pick or improve small independently useful core functionality only when it fits the new design. Retain relevant knowledge and evidence, not legacy architectural constraints. Existing testing infrastructure and prior adaptation of the agentic project guide are not presumed suitable; design validation and project-local guide application afresh. Do not impose legacy API, save, scenario or consumer compatibility as a default requirement. The preliminary dispositions below identify possible reference material, not migration obligations. Repository layout, legacy retirement mechanics, new validation design and exact milestone scope remain to be planned. This research decision does not itself delete code or supersede operative contracts; promote the decision into project authority before implementation.

## Initial repository assessment

Inspected branch solution, README, architecture/spec/milestone indexes, Engine, Simulation, Gameplay, GameHost, Rendering and Persistence project references and SimulationFoundation public surface; incorporated prior targeted source findings linked in the research index. No build/test/benchmark, exhaustive dependency or source audit.

| Surface | Observed | Preliminary planning disposition |
|---|---|---|
| Engine and Simulation | Engine references Gameplay, Contracts, Metrics; Simulation references Engine. SimulationWorld wraps runtime entity storage but separately manages activities, reservations, regions, clock and observations. Public region-owned entity model and JSON boundary projections coexist with typed component operations. | Adapt or replace authority boundaries; investigate typed storage, mutation paths, scoped exact observations and non-entity stores. Preserve useful identity/atomicity semantics, not necessarily APIs. |
| Activities and gameplay | Existing typed atomic component operations, reservations, transitions; prior source review found fixture-specific M032/M040 workflows and permissive transition policies. | Retain useful primitives if independently sound; replace scenario-specific execution as general gameplay architecture. Establish capability and activity contracts from actual game examples. |
| Time and DES | Existing microsecond time types and M033 scheduler with cancellation, ordering and capture/restore; prior evidence gaps in generalized mixed execution. | Strong reuse candidates subject to focused code review; adapt fidelity orchestration to subject/process rather than mandatory region ownership. |
| Persistence | References Gameplay and Simulation; existing save envelope and canonical continuation contracts. | Adapt to new authoritative state and meaningful continuation; compatibility decision not yet made. |
| Rendering and host | Rendering references Validation, ScenarioRunner, Engine and Simulation; GameHost references Raylib debug client, UI, persistence and linked Tools source. | Reassess dependency direction and actual runtime presentation boundary; do not assume current projection/host architecture survives. |
| Asset and workbench | Existing discovery/curation/promotion and native preview contracts target older asset workflow. | Reassess against bench model consumption and Blazor workbench; retire obsolete workflow only after explicit scope/authority reconciliation. |
| Engineering and validation | Existing suite/receipt infrastructure and historical obligations; project guidance approves incremental replacement. | Retain useful checks and tooling until affected redesign; no standalone validation migration prerequisite. |

These are historical preliminary dispositions, superseded as a migration strategy by the owner decision above; they remain reference candidates, not a code deletion list. README solution/maturity summary is stale relative to actual solution and spec index; synchronize when operative architecture changes. Existing contracts remain effective until explicitly superseded.

## Candidate first delivery

A real headless authoritative runtime foundation: identity and typed state, heterogeneous store participation, semantic commands and controlled system mutations, atomic changes and scoped attributable observation, read/query boundaries and representative gameplay integration. Candidate contrasting fixtures: stocked resource exchange (success/rejection/conservation) and movement or needs update (ordinary system mutation, not forced command). Demonstrate actual field changes, rejected operations without factual events, and observation of non-entity state. Performance evidence on representative workloads, no arbitrary budget before workload definition. These examples are planning proposals, not accepted scope.

Before ready: inspect concrete entity storage/transaction implementation and consumers, design the new core and identify its own invariants, select technical recommendations and verification route, resolve repository transition and legacy retirement mechanics without imposing compatibility, promote relevant research into operative authority, prepare coherent milestone and ledger. Do not prescribe a universal planner, hypothetical-world overlay, generic event sourcing or full simulation/gameplay stack in this first delivery. Exact scope/order requires owner discussion.

Parallel planning may evaluate renderer and workbench integration; no decision or dependency selected. Statistical fidelity, complete world production and full game systems are not prerequisites for starting core development.

Research only; no implementation authority, milestone readiness or merge implied.


## Agreed planning approach — greenfield technical architecture, 2026-12-24

The owner agrees to proceed from settled conceptual research to concrete technical architecture and real implementation planning. Do not reopen settled product semantics or require a separate prototype phase by default. Existing research supplies planning constraints and rationale; promote applicable conclusions to operative project authority before implementation.

Conceptual responsibility areas: games (rules, needs, knowledge, decisions, content); reusable gameplay capabilities; simulation systems; presentation systems; technical core; authoring and production; engineering and validation. These are responsibility boundaries, not a prescribed assembly layout or strict dependency hierarchy.

Plan state authority and execution together first, then refine capability composition, temporal execution, agentic authoring and validation as relevant to coherent deliveries. Distinguish the already-agreed semantics from concrete engineering choices: heterogeneous authoritative stores versus storage/access mechanisms; controlled observable mutations versus commit, atomicity and concurrency design; semantic commands versus dispatch and failure handling; capability orientation versus typed C# authoring/composition/discovery; fidelity and semantic time versus scheduling and execution coordination; domain-restricted projections and game-authored knowledge versus subsystem interfaces. Do not repeat conceptual research merely because technical implementation remains open.

Prefer direct, understandable C# APIs for source-integrated agentic gameplay authoring and verification: construct relevant world state, execute operations or advance time, observe authoritative changes, assert invariants and diagnose failures. Separate scenario languages, CLI surfaces, evidence artifacts and workbench tooling are not default prerequisites; introduce them when their demonstrated purpose warrants them.

Design the engineering foundation afresh: minimal current guide adaptation, integration-first testing with useful focused unit tests, maintained behavioral regression tests rather than milestone receipt dependencies, representative performance workloads and BenchmarkDotNet where appropriate, durable architecture decisions and authoring examples. No legacy compatibility or historical project layout obligation. Grow engineering infrastructure with actual engine delivery rather than requiring an elaborate standalone infrastructure milestone.

Resolve consequential architectural choices and verification feasibility during planning; permit reversible technical experiments and adaptation during real implementation. Start with state authority and execution architecture using concrete requirements from both games. Exact storage technology, concurrency strategy, assembly layout, milestone boundaries, test APIs and implementation recommendations remain open. No new operative contracts or ready milestone are established by this research entry.

## Current transition status — 2026-12-25

Earlier preliminary planning alternatives are historical. Guide adoption PR #30 is merged to main; M054 PR #31 is merged to the pivot branch. [Greenfield engineering](../greenfield/engineering.md) and [multimedia](../greenfield/multimedia.md) are operative there. [Technical discussion tracker](technical-architecture-discussions.md) records settled directions and open engineering choices. Core is new, not migration; statistical fidelity is out of current implementation scope. No separate validation-first or prototype phase. Plan next real core delivery against existing engine/ baseline.
