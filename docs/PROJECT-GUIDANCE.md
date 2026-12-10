# Project planning guidance

Last updated: 2026-12-10. Owner-approved planning direction from the guide migration and validation timing discussion. This is planning context; transfer implementation-affecting decisions into the ready milestone or ordinary operative authority.

## Validation timing: incremental replacement alongside architecture

Do not make a comprehensive engineering/validation redesign a prerequisite for the game-led project pivot. Adopt guide 1.3.0's risk-proportionate methodology now. Retain the existing engineering infrastructure and tests until the corresponding architecture is redesigned or a concrete obstruction justifies a focused change. Preserve relevant product guarantees, not historical proof machinery for its own sake.

Reasons: early simplification can reduce repetitive execution and agent context, but the ECS/simulation core, GUI, renderer, workbench and games are all under reassessment. Redesigning their validation before requirements are known risks wasted test migration and another premature generic abstraction. Incremental replacement accepts temporary inconsistency in exchange for alignment with actual needs and reversibility. Existing suite execution costs are unmeasured; the choice is qualitative.

Plan subsystem-specific checks with each architectural change. Separate product capabilities (headless scenarios, state inspection, simulation diagnostics) from repository test orchestration. Use focused feedback, credible real integration where consequential, distinct investigative runs and appropriate final-game release checks. Preserve explicit active acceptance obligations until owner/planner reconciliation. A previous milestone's receipts are historical evidence, not automatically a new milestone gate. Existing canonical infrastructure remains available; no suite, receipt system, product validation, platform policy or human review gate is removed by this update.

If existing infrastructure materially obstructs current delivery, address that specific issue without waiting for a future consolidation. Consolidate common engineering patterns and retire obsolete infrastructure when the new architecture and actual workloads establish value; no standalone milestone, deadline or universal replacement abstraction is approved.

## Planning workflow

Use the pinned guide's agent-scale milestone, executor-oriented context, lightweight obligation accounting and autonomous implementation. Distinguish requirements from recommendations and bring consequential product decisions to the owner. Internal documentation supports actual games and agents; external documentation/distribution requirements and profile scope remain subject to separate discussion. No new profiles, planning extensions or tooling are adopted by this update.
