# Reconstructive Planning-Research Adoption Baseline — 2026-10

> **Planning reset — 2026-12-10:** The reconstruction is a historical baseline. The forward project direction and old UI/asset track recommendations have since been reopened; M053's tracked ledger records BLOCKED with partial proof and pending human reviews; no new execution was performed. Guide v1.3.0 is now pinned via PR #30. See [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md). This notice changes planning interpretation only, not operative authority.

## Status

Current reconstructed planning baseline.

This document is non-authoritative planning knowledge. It records the scope, source classes, classifications, and remaining gaps of the October 2026 reconstructive adoption pass. Operative project requirements remain in normal specs, architecture, decisions, engineering documents, and ready milestones.

## Question

What historical planning knowledge is worth retaining so future planners can understand the engine's current direction, recurring architectural lessons, and unresolved planning surfaces without replaying months of conversations and milestone history?

## Context

The engine was largely designed before the project had a formal durable-research model. Valuable planning context therefore accumulated across planning conversations, milestone audits, corrective milestones, repository history, implementation evidence, and current authority.

M051 moved the repository to guide-system 0.9.1 and explicitly deferred historical reconstruction. This pass performs that reconstruction separately.

A concurrent UI track is recorded under `docs/architecture/agentic-ui-direction.md`. M052 has since been implemented and accepted on `main`; M053 remains an open unmerged PR and M054 remains future evaluation. This research pass records that evolution but does not redesign or implement it.

## Adoption mode

`reconstructive`.

The goal is a useful baseline across the small number of decision surfaces likely to matter repeatedly. It is not exhaustive historical recovery.

## Historical source classes used

Observed source classes available during this pass:

- current repository authority and source/test structure;
- milestone and completion records;
- current execution ledgers where they clarify unfinished work;
- Git/PR history visible in the repository;
- surviving project planning context available to the planning session;
- retained project-specific historical summary material.

Unavailable or unverified historical material is not reconstructed.

## Classification of pre-existing research

| Path | Classification | Treatment |
|---|---|---|
| `docs/research/agentic-2d-game-engine-project-summary.md` | historical project-specific planning input | Retain as historical source material; several technical and roadmap conclusions are superseded by later authority. Do not use as current project truth. |
| `docs/research/engineering-guide-v6.md` | legacy-guide | Remove from project research; external guide repository owns reusable methodology. |
| `docs/research/project-setup-guide-v7.md` | legacy-guide | Remove from project research; external guide repository owns reusable methodology. |

## Curated research surfaces created

- `project-direction-and-roadmap.md`
- `architectural-correction-lessons.md`
- `validation-and-human-review-lessons.md`
- `platform-and-development-context.md`
- `simulation-and-settlement-evolution.md`
- `asset-authoring-and-workbench-evolution.md`
- `feature-roadmap-reconstruction.md`
- `agentic-engine-design-evolution.md`
- `human-review-and-workbench-evolution.md`
- `agent-oriented-ui-research-context.md`
- `planning-and-dogfood-lessons.md`
- `game-product-vision-and-scope.md`
- `world-map-terrain-and-procedural-authoring.md`
- `extensibility-and-gameplay-authoring-evolution.md`
- `runtime-rendering-and-distribution-evolution.md`

These artifacts summarize reusable findings rather than milestone chronology. The second branch pass also reconstructed conversation-led rationale that repository history alone could not preserve reliably: the original agentic-engine thesis, review/workbench evolution, the active UI research hypothesis, and project-specific provider/dogfood/planning lessons.

## Authority promotion review

Current repository authority already captures the major implementation-affecting conclusions reconstructed in this pass, including:

- project thesis and headless/artifact-first direction;
- authoritative runtime snapshot/mutation boundaries;
- multi-fidelity simulation equivalence;
- canonical save/persistence semantics;
- canonical asset candidate/decision/promotion authority;
- actual-candidate preview and modality-specific review surfaces;
- subjective-only human-review boundary;
- active Windows platform epoch and deferred Linux verification;
- typed compositional C# UI direction.

No new operative project rule is promoted solely from historical conversation in this initial pass.

If later reconstruction identifies a current requirement that exists only in research/history, planning must promote it into normal authority before implementation depends on it.

## Known gaps

This baseline intentionally does not attempt exhaustive reconstruction of:

- every early feature-by-feature planning turn;
- every abandoned renderer/runtime option;
- every asset-workbench experiment or UI iteration;
- every simulation tuning discussion;
- every historical validation defect;
- M053/M054's eventual migration/evaluation results, because that work is still underway;
- M049 implementation planning, which should be revisited after planning organization is accepted.

## Freshness

Last reconstructed and reconciled with current `main`: 2026-12-10.

Revisit when:

- a major roadmap direction is added, removed, or completed;
- M049 closes the remaining promoted-content/rebuild gap;
- M053/M054 materially change the UI/agentic-authoring direction;
- a new renderer changes presentation boundaries;
- Linux becomes the active platform epoch;
- contradictory repository evidence appears.

## Planning implication

Future planning should begin with `docs/RESEARCH.md`, then load only the research surfaces relevant to the current decision.

Ordinary implementation should not need these documents to execute a ready milestone.


## Historical reconstruction stopping point

As of 2026-12-10, the reconstructive adoption covers the major planning surfaces that were expensive to rediscover from conversation/history:

- engine thesis and design evolution;
- game/product vision;
- simulation/settlement evolution;
- world/map/terrain/procedural authoring;
- asset/workbench evolution;
- human review/workbench evolution;
- agent-oriented UI rationale;
- extensibility/gameplay authoring;
- runtime/rendering/distribution;
- feature-roadmap history;
- validation/correction lessons;
- platform/development context;
- project-specific planning and bounded-dogfood lessons.

Do not continue broad historical mining by default.

Future reconstruction should be demand-driven: only recover additional historical material when a concrete planning question exposes a meaningful gap in this corpus.
