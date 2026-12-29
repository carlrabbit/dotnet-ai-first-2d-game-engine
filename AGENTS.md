# Agent Instructions

## Routing

For a ready implementation milestone, start with the milestone under `docs/milestones/`, its planner-seeded `.execution/<milestone-id>.md` when applicable, the referenced project authority, and relevant source and tests. For other tasks, follow the assigned task and relevant project authority.

For planning, review/corrections, guide migration, research curation, documentation synchronization and release-readiness planning, start at `.guide/system/README.md`. The pinned snapshot is shared methodology, not ordinary implementation authority. Do not edit the snapshot for project customization.

## Greenfield scope

For assigned new engine work under `engine/`, [greenfield engineering authority](docs/greenfield/engineering.md) supersedes conflicting legacy engineering, architecture, receipt and review routing below. Ready milestone and seeded ledger remain required for milestone execution. Legacy work retains existing authority. Draft milestones do not authorize implementation.

## Project authority

- `README.md`, `docs/ARCHITECTURE.md`, `docs/SPECS.md` and `docs/DECISIONS.md` navigate the operative architecture and contracts.
- `docs/ENGINEERING.md` and `docs/engineering/command-contract.md` describe canonical engineering commands; `docs/engineering/validation-tiers.md` describes validation selection. Existing suite procedures are in `docs/engineering/constrained-validation-execution.md`.
- For platform-sensitive work consult `eng/platform-verification.json` and `docs/engineering/platform-verification.md`. Use the native launcher for the active host and do not misrepresent deferred inactive-platform evidence.
- `docs/SCENARIOS.md`, `docs/CONTENT.md`, and `docs/ARTIFACTS.md` route scenario, authored data and generated-output work.
- `docs/HUMAN-REVIEW.md` and its linked workflow govern explicitly required subjective review.
- `docs/PROJECT-GUIDANCE.md`, `.guide-profile.json`, `.guide-sync/` and `docs/research/` are planning context, not routine implementation authority. Research is non-authoritative. Consult them when assigned work calls for it.

## Execution

Own the assigned delivery. Preserve genuine requirements, reason independently about technical choices and explain consequential deviations. Clarify actual product-intent or authorization issues; continue independent work where possible. Do not require the planning conversation or shared guide to reconstruct implementation obligations.

Use documented engineering commands and the milestone's validation contract; focused feedback first. Do not substitute structural evidence for required native graphics behavior or claim aggregate success from partial execution. Existing accepted milestone gates remain effective until expressly revised.

Preserve unrelated work. Do not add non-root README files, TBPs, issue templates, public documentation, publishing or workflows by default. Keep generated outputs under `artifacts/` or `game/assets/generated/` unless explicitly declared committed baselines. Do not treat engineering wrappers as product APIs or fabricate successful validation. Persistent host provisioning and shared infrastructure changes need separate authority.

Greenfield generated outputs follow [shared artifact policy](docs/greenfield/shared-artifacts.md), superseding local output defaults where applicable.
