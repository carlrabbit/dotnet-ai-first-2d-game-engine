# Project Direction and Roadmap — Game-led pivot

## Status

Current non-authoritative planning context as of 2026-12-10. Start with [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md) for the owner's seven directions, their implications and open decision surfaces.

The prior roadmap's ordering and active-track recommendations are superseded as forward planning guidance, not as operative milestone/specification authority. Prior version: main at `861e9116ac6c53187ecdea4e29269091ab2f2420`; retained in Git history.

## Current planning landscape

| Subject | Direction | Still to decide |
|---|---|---|
| Product and engine scope | Internal engine developed alongside our own simulation-heavy 2D games | Select games and engine-driving workloads; determine internal boundaries and useful documentation |
| Core | Coherent ECS-like, simulation and CQRS-like foundation | Audit current runtime and decide concrete core architecture, shared vs game-specific behavior |
| Game GUI | Major overhaul | Design and implementation approach; reuse of typed UI |
| Asset workbench | Reconsider restrictive existing approach | Local Blazor/native vs WASM preview, workflow scope, existing asset semantics |
| Renderer | Thorough evaluation, including possible replacement | Candidate evidence, representative probes, migration cost, final choice |
| Validation | Complete overhaul | Inventory, cost/defect effectiveness, desired fast feedback, risk-based coverage, human review |

The game portfolio is not limited to indirect-control settlement games. The previous colony-simulation design remains useful as a possible game and workload. An extended farming/life-sim style game is another genre in scope, not a selected product.

## Relationship to existing work

- M049 was reserved for promoted asset consumption and affected rebuild. Reassess against new game/workbench needs; do not silently absorb or execute its scope.
- M052 typed UI is historical/current implemented foundation per prior research; M053 workbench migration and M054 evaluation were follow-on plans. Reconcile actual branch/milestone state and decide what to reuse, rework or abandon. Prior research's assertion that M053 is an open PR was not corroborated by the current open-PR listing; its final disposition has not been verified.
- Historical terrain/world-generation, entity presentation, audiovisual, tutorial/story/statistics/export, population and distribution roadmap is candidate material only. Rebase on chosen games rather than resume its sequence verbatim.
- Guide migration, platform catch-up and engineering synchronization remain separate decision surfaces. Current guide profile/operative platform commitments are not changed here.

## Suggested dependency logic (not an approved sequence)

Identify game needs and workloads; use them to evaluate the core and renderer, and the actual asset workflows needed. Workbench and renderer feasibility should inform each other. Inventory validation early so that architecture experiments can use meaningful, low-overhead evidence. Select next milestones only after material decisions have been discussed.

No ready milestone, implementation work, cancellation, merge, or changes to normative architecture/validation are authorized by this roadmap.

## Retrieval

- [Pivot and decision surfaces](game-led-engine-pivot-2026-12-10.md)
- [Historical game vision](game-product-vision-and-scope.md) and [simulation](simulation-and-settlement-evolution.md)
- [Historical feature roadmap](feature-roadmap-reconstruction.md)
- [UI research](agent-oriented-ui-research-context.md), [asset workbench](asset-authoring-and-workbench-evolution.md)
- [Renderer](runtime-rendering-and-distribution-evolution.md) and [validation](validation-and-human-review-lessons.md)

## Freshness

Last updated: 2026-12-10. Owner-directed reset recorded; implementation status and technical choices require separate verification. Revalidate when games or core/renderer/UI/workbench/validation directions are decided.
