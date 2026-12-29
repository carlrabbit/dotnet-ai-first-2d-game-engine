# Project planning guidance

Last updated: 2026-12-26. Owner-approved planning direction from the guide migration and validation timing discussion. This is planning context; transfer implementation-affecting decisions into the ready milestone or ordinary operative authority.

## Validation timing: incremental replacement alongside architecture

Do not make a comprehensive engineering/validation redesign a prerequisite for the game-led project pivot. Adopt guide 1.3.0's risk-proportionate methodology now. Retain the existing engineering infrastructure and tests until the corresponding architecture is redesigned or a concrete obstruction justifies a focused change. Preserve relevant product guarantees, not historical proof machinery for its own sake.

Reasons: early simplification can reduce repetitive execution and agent context, but the ECS/simulation core, GUI, renderer, workbench and games are all under reassessment. Redesigning their validation before requirements are known risks wasted test migration and another premature generic abstraction. Incremental replacement accepts temporary inconsistency in exchange for alignment with actual needs and reversibility. Existing suite execution costs are unmeasured; the choice is qualitative.

Plan subsystem-specific checks with each architectural change. Separate product capabilities (headless scenarios, state inspection, simulation diagnostics) from repository test orchestration. Use focused feedback, credible real integration where consequential, distinct investigative runs and appropriate final-game release checks. Preserve explicit active acceptance obligations until owner/planner reconciliation. A previous milestone's receipts are historical evidence, not automatically a new milestone gate. Existing canonical infrastructure remains available; no suite, receipt system, product validation, platform policy or human review gate is removed by this update.

If existing infrastructure materially obstructs current delivery, address that specific issue without waiting for a future consolidation. Consolidate common engineering patterns and retire obsolete infrastructure when the new architecture and actual workloads establish value; no standalone milestone, deadline or universal replacement abstraction is approved.

## Planning workflow

Use the pinned guide's agent-scale milestone, executor-oriented context, lightweight obligation accounting and autonomous implementation. Distinguish requirements from recommendations and bring consequential product decisions to the owner. Internal documentation supports actual games and agents; external documentation/distribution requirements and profile scope remain subject to separate discussion. No new profiles, planning extensions or tooling are adopted by this update.

## Greenfield profile reconciliation — 2026-12-25

Retain guide v1.3.0 and capability-provider role. Base remains repository-wide; artifact-first-runtime narrowed to legacy artifact runtime and greenfield artifact tooling; dotnet-library includes source-integrated reusable engine components; cli-tool remains the existing supported product CLI. No local profile or planning extension. Direct greenfield engineering, ordinary review artifacts and release separation are operative in docs/greenfield/engineering.md and indexed by docs/ENGINEERING.md. Legacy obligations remain intact. Revisit role and profile scopes when actual game products or supported distribution surfaces warrant it. No further historical research adoption needed for this bounded reconciliation; existing research retained. Retire obsolete legacy authority with coordinated legacy retirement, not a standalone infrastructure milestone.

## Greenfield performance planning — 2026-12-26

Apply [performance engineering](greenfield/performance.md) to new milestone planning. Identify recurring hot paths, representative scaling workloads, allocation budgets or justified exceptions, and risk-proportionate allocation, resource and runtime evidence before readiness. Parallel shared-machine development is intentional: do not impose hard timing thresholds on ordinary milestone runs. Plan controlled timing/GC-pause qualification separately when product risk requires it, including a credible coordinated execution locus. Keep concrete acceptance criteria in the milestone or operative subsystem contract; implementers choose techniques. Reconcile already-ready affected work explicitly; do not reopen completed milestones or impose a universal performance infrastructure migration.

## Greenfield test lifecycle — 2026-12-26

Apply [validation policy](greenfield/validation.md) when planning and reviewing milestones. Identify durable guarantees and select discriminating checks by change impact. Distinguish retained regression coverage from delivery-only verification and specialized qualification; do not carry historical smoke commands forward as default gates. Review new tests for lasting value and reconcile affected ready milestones explicitly. No test registry or universal runner is required.

## Additive item authoring — 2026-12-28

Owner-approved direction: static typed C# authoring is sufficient for an ever-growing item catalog. Adding an item composed entirely of existing capabilities should require only its definition, assets and deliberately authored gameplay relationships, not changes to existing reusable algorithms, unrelated definitions or engine infrastructure. Mechanical compatibility follows composition; intentional gameplay integration remains authored. Investigate change propagation, runtime scaling, agent context and validation costs. Catalog growth should not increase unrelated simulation work; queries scale with relevant contents/opportunities. Prefer existing typed catalogs and capability composition; no external DSL, runtime definition loading, plugin or reflection registration requirement. Stable authored identities must support additive content across saves; persistence implementation remains separate. Concrete storage, registration and validation contracts remain open pending investigation.

### Item authoring investigation — owner agreement 2026-12-29

Retain M060 typed frozen definition catalogs and stable authored names; runtime IDs are not persistence identities. Provide reusable instantiation of authored compositions rather than per-item spawn plumbing. Retain dedicated reservoirs for single-resource storage; general inventories must be sparse and heterogeneous, not a component store per resource or entity per fungible unit. Reuse M056 atomic authority and investigate M066 relationship storage for interchangeable stock and individual containment; pair-keyed stock is only suitable where the game defines equivalence, not a universal representation. Avoid another foundational framework. Validate each definition's references/configuration/composition, retain regression tests per reusable mechanic and representative integration tests per behavior rather than duplicating mechanic tests per ordinary item. Concrete storage keys, instantiation API, granularity, containment, discovery and validation implementation remain open; no milestone or implementation authorized by this decision.

### Item granularity and identity — owner agreement 2026-12-29

Support individual entities, stateful quantity collections with entity identity, and abstract interchangeable stock without mandatory item classifications or permanent representation choices. Game-authored equivalence, state partitioning and combination govern split/merge; never blindly clone state or duplicate containers, energy or contents. Transfers preserve meaningful identity and quantity where promised. Support explicit game-authorized materialization and aggregation between representations where meaningful, atomically conserving quantity and relevant state; no automatic conversion. Concrete storage and operations remain subject to milestone planning.

### Containment and location — owner agreement 2026-12-29

One authoritative immediate location per located individual item: independent spatial placement, containment or attachment. Equipment is a semantic attachment role, not another location authority. Support nested acyclic containment, immediate parent/contents and ancestor/descendant queries; no arbitrary engine nesting depth limit. Moving a container does not rewrite descendants; derive effective position where meaningful. Rendering, perception and physical participation remain independently composed; no mandatory transform hierarchy or spatial body per contained item. Transfer and relevant spatial/state changes are atomic semantic operations shared by manual and autonomous activities. Game-authored destruction explicitly resolves surviving contents (drop, transfer, destroy or refuse); relationship lifecycle cleanup alone is insufficient. Investigate M066 and spatial integration before choosing implementation.

### Resource competition and reservations — owner clarification 2026-12-29

Reservations are a game design choice, not mandatory inventory semantics. Distinguish atomic resource conservation, shared knowledge of intentions, and enforceable temporary claims. Games may deliberately allow characters to race for resources; first successful authorized atomic collection wins. Shared clone knowledge may coordinate intentions without exclusive claims. Inventory must function correctly without reservations; game-authored reservation policies may be composed into feasibility and authorization when required. Do not impose automatic reservations or require reservation infrastructure for ordinary inventory implementation.
